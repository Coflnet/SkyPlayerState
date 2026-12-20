using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Recommendations;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>The evaluations of a profile's minions without a remote call (and without waiting for one) per advisor evaluation.</summary>
public interface IMinionSetupCache
{
    /// <summary>
    /// The last estimates of the queries that have not changed since they were evaluated, immediately; empty entries are missing and
    /// are refreshed in the background. Never waits for the remote call and never throws.
    /// <paramref name="pending"/> captures whether a refresh was in flight when missing or expired estimates were read.
    /// </summary>
    IReadOnlyList<MinionSetupEstimate> Get(Guid profileId, IReadOnlyList<MinionSetupQuery> queries, out bool pending);
}

/// <summary>
/// Per pod stale-while-revalidate cache by (profile, query): an estimate belongs to the exact setup it was computed for, so a changed
/// minion has no estimate until the refresh returns, and an unchanged one keeps its last estimate even when it is older than
/// <see cref="MaxAge"/> (prices drift, that is what the background refresh is for). <see cref="Get"/> only starts a refresh of
/// the missing or expired queries, never awaits it: at most one in flight per profile, at most one per <see cref="MinInterval"/>
/// (a changed setup inside it waits for the window), a failed or empty answer is remembered for <see cref="FailureCache"/> and
/// keeps the old estimates. Each call has <see cref="CallTimeout"/>. Entries expire after <see cref="IdleExpiry"/> and are capped at
/// <see cref="MaxProfiles"/>. Each estimate retains two distinct changes and one replacement.
/// </summary>
public sealed class MinionSetupCache(IMinionSetupEvaluator evaluator, TimeProvider time) : IMinionSetupCache
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan FailureCache = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan IdleExpiry = TimeSpan.FromHours(6);
    /// <summary>Estimates older than this are not served even when the setup is unchanged (the prices they rest on are too old).</summary>
    public static readonly TimeSpan MaxServeAge = TimeSpan.FromHours(6);
    public const int MaxProfiles = 20_000;
    /// <summary>Hours between collections the evaluation assumes, sent with every call.</summary>
    public const double AwayHours = 12;
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<Guid, Entry> entries = new();
    private DateTimeOffset nextSweep = DateTimeOffset.MinValue;

    public int Count => entries.Count;

    /// <summary>The refresh in flight of the profile, for tests to await.</summary>
    internal Task? Refreshing(Guid profileId)
    {
        if (!entries.TryGetValue(profileId, out var entry))
            return null;
        lock (entry)
            return entry.Loading;
    }

    public IReadOnlyList<MinionSetupEstimate> Get(Guid profileId, IReadOnlyList<MinionSetupQuery> queries)
        => Get(profileId, queries, out _);

    public IReadOnlyList<MinionSetupEstimate> Get(Guid profileId, IReadOnlyList<MinionSetupQuery> queries, out bool pending)
    {
        pending = false;
        if (queries.Count == 0)
            return [];
        var now = time.GetUtcNow();
        Sweep(now);
        var entry = entries.GetOrAdd(profileId, _ => new Entry());
        lock (entry)
        {
            entry.LastAccess = now;
            var (served, missing) = Split(entry, queries, now);
            if (missing.Count > 0 && CanRefresh(entry, now))
                StartRefresh(entry, missing, queries.Select(KeyOf).ToHashSet(), now);
            pending = missing.Count > 0 && entry.Loading != null;
            return served;
        }
    }

    private static (List<MinionSetupEstimate> Served, List<MinionSetupQuery> Missing) Split(Entry entry, IReadOnlyList<MinionSetupQuery> queries, DateTimeOffset now)
    {
        var served = new List<MinionSetupEstimate>();
        var missing = new List<MinionSetupQuery>();
        foreach (var query in queries)
        {
            if (!entry.Cached.TryGetValue(KeyOf(query), out var cached) || now - cached.ReadAt >= MaxServeAge)
                missing.Add(query);
            else
            {
                served.Add(cached.Estimate);
                if (now - cached.ReadAt >= MaxAge)
                    missing.Add(query);
            }
        }
        return (served, missing);
    }

    /// <summary>A refresh in flight blocks a new one, unless it hangs for more than twice its timeout (a call that ignores its token).</summary>
    private static bool CanRefresh(Entry entry, DateTimeOffset now)
        => (entry.Loading == null || now - entry.LoadingSince > 2 * CallTimeout) && now >= entry.FailedUntil && now >= entry.AttemptAt + MinInterval;

    /// <summary>The setup of the query; the estimate is only valid for exactly this.</summary>
    internal static string KeyOf(MinionSetupQuery q)
        => $"{q.Id}|{q.GeneratorTag}|{q.Tier}|{q.Fuel}|{q.Shipping}|{string.Join(',', q.Upgrades.Order())}";

    /// <summary>Called under the entry's lock: <see cref="Refresh"/> clears <c>Loading</c> under the same lock, so it cannot run before the assignment.</summary>
    private void StartRefresh(Entry entry, List<MinionSetupQuery> missing, HashSet<string> current, DateTimeOffset now)
    {
        entry.AttemptAt = entry.LoadingSince = now;
        var generation = ++entry.Generation;
        entry.Loading = Task.Run(() => Refresh(entry, missing, current, generation));
    }

    private async Task Refresh(Entry entry, List<MinionSetupQuery> queries, HashSet<string> current, int generation)
    {
        try
        {
            using var timeout = new CancellationTokenSource(CallTimeout);
            var estimates = await evaluator.Evaluate(queries, AwayHours, timeout.Token);
            lock (entry)
            {
                if (estimates == null)
                    entry.FailedUntil = time.GetUtcNow() + FailureCache;
                else
                    Store(entry, queries, estimates, current);
            }
        }
        catch (Exception)
        {
            lock (entry)
                entry.FailedUntil = time.GetUtcNow() + FailureCache;
        }
        finally
        {
            lock (entry)
            {
                // a refresh that was given up on must not clear the marker of its successor
                if (entry.Generation == generation)
                    entry.Loading = null;
            }
        }
    }

    /// <summary>Keeps the top options per estimate and drops the estimates of setups that are gone.</summary>
    private void Store(Entry entry, List<MinionSetupQuery> queries, IReadOnlyList<MinionSetupEstimate> estimates, HashSet<string> current)
    {
        var now = time.GetUtcNow();
        var keyById = queries.ToDictionary(q => q.Id, KeyOf);
        foreach (var estimate in estimates.Where(e => keyById.ContainsKey(e.Id)))
            entry.Cached[keyById[estimate.Id]] = (MinionSetupProvider.TrimToBest(estimate), now);
        foreach (var gone in entry.Cached.Keys.Where(k => !current.Contains(k)).ToList())
            entry.Cached.Remove(gone);
    }

    private void Sweep(DateTimeOffset now)
    {
        if (now < nextSweep && entries.Count <= MaxProfiles)
            return;
        nextSweep = now + SweepInterval;
        foreach (var idle in entries.Where(e => now - e.Value.LastAccess > IdleExpiry).Select(e => e.Key).ToList())
            entries.TryRemove(idle, out _);
        if (entries.Count <= MaxProfiles)
            return;
        var target = MaxProfiles * 9 / 10;
        foreach (var oldest in entries.OrderBy(e => e.Value.LastAccess).Take(entries.Count - target).Select(e => e.Key).ToList())
            entries.TryRemove(oldest, out _);
    }

    private sealed class Entry
    {
        public readonly Dictionary<string, (MinionSetupEstimate Estimate, DateTimeOffset ReadAt)> Cached = new();
        public DateTimeOffset AttemptAt, FailedUntil, LastAccess, LoadingSince;
        public int Generation;
        public Task? Loading;
    }
}
