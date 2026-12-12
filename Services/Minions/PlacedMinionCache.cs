using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// The minion rows of a profile. <see cref="Rows"/> may be older than the stamp asked for when re-reads are throttled;
/// <see cref="ThrottledUntil"/> then says when the next read is allowed.
/// </summary>
public record CachedMinions(IReadOnlyList<PlacedMinion> Rows, DateTime? ThrottledUntil = null);

/// <summary>Reads the rows of <c>placed_minions</c> for the advisor without a read per evaluation.</summary>
public interface IPlacedMinionCache
{
    /// <summary>
    /// The rows of the profile. <paramref name="stamp"/> is the profile's <c>MinionsSeenAt</c>: the listener writes the rows before it
    /// advances the stamp, so rows read for a stamp stay valid until it changes. Throws while a failed read is remembered.
    /// </summary>
    Task<CachedMinions> Get(Guid profileId, DateTime stamp);
}

/// <summary>
/// Per pod cache of the rows by (profile, stamp): reads are single flight, a changed stamp re-reads at most once per
/// <see cref="MinRereadInterval"/> (the mod uploads every few seconds while a menu is open) and serves the cached rows meanwhile,
/// a failed read is remembered for <see cref="FailureCache"/>. Entries only expire to bound memory.
/// </summary>
public sealed class PlacedMinionCache(IPlacedMinionStore store, TimeProvider time) : IPlacedMinionCache
{
    public static readonly TimeSpan MinRereadInterval = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan FailureCache = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan IdleExpiry = TimeSpan.FromHours(6);
    public const int MaxProfiles = 20_000;
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<Guid, Entry> entries = new();
    private DateTimeOffset nextSweep = DateTimeOffset.MinValue;

    public int Count => entries.Count;

    public async Task<CachedMinions> Get(Guid profileId, DateTime stamp)
    {
        var now = time.GetUtcNow();
        Sweep(now);
        var entry = entries.GetOrAdd(profileId, _ => new Entry(profileId));
        var (ready, load) = Decide(entry, stamp, now);
        if (ready != null)
            return ready;
        return await Loaded(entry, load!, now);
    }

    /// <summary>The read result; a failed read serves the rows read before, when there are any.</summary>
    private async Task<CachedMinions> Loaded(Entry entry, Task<IReadOnlyList<PlacedMinion>> load, DateTimeOffset now)
    {
        try
        {
            return new CachedMinions(await load);
        }
        catch (Exception) when (StaleRows(entry) is { } stale)
        {
            return new CachedMinions(stale, (now + FailureCache).UtcDateTime);
        }
    }

    private static IReadOnlyList<PlacedMinion>? StaleRows(Entry entry)
    {
        lock (entry)
            return entry.Rows;
    }

    /// <summary>Either the answer from memory or the (shared) read to wait for.</summary>
    private (CachedMinions? Ready, Task<IReadOnlyList<PlacedMinion>>? Load) Decide(Entry entry, DateTime stamp, DateTimeOffset now)
    {
        lock (entry)
        {
            entry.LastAccess = now;
            if (entry.Rows != null && entry.Stamp == stamp)
                return (new CachedMinions(entry.Rows), null);
            if (entry.FailedUntil > now && entry.Rows != null)
                return (new CachedMinions(entry.Rows, entry.FailedUntil.UtcDateTime), null);
            if (entry.FailedUntil > now)
                throw new InvalidOperationException("placed minions unavailable: " + entry.Failure!.Message, entry.Failure);
            if (entry.Rows != null && now < entry.ReadAt + MinRereadInterval)
                return (new CachedMinions(entry.Rows, (entry.ReadAt + MinRereadInterval).UtcDateTime), null);
            return (null, entry.Loading ??= Read(entry, stamp));
        }
    }

    private async Task<IReadOnlyList<PlacedMinion>> Read(Entry entry, DateTime stamp)
    {
        await Task.Yield();
        try
        {
            var rows = await store.Get(entry.ProfileId);
            lock (entry)
            {
                entry.Rows = rows;
                entry.Stamp = stamp;
                entry.ReadAt = time.GetUtcNow();
                entry.Failure = null;
            }
            return rows;
        }
        catch (Exception e)
        {
            lock (entry)
            {
                entry.Failure = e;
                entry.FailedUntil = time.GetUtcNow() + FailureCache;
            }
            throw;
        }
        finally
        {
            lock (entry)
                entry.Loading = null;
        }
    }

    /// <summary>Drops profiles idle for <see cref="IdleExpiry"/>, then, above <see cref="MaxProfiles"/>, the least recently used down to 90% of it (one sort per batch, not per call).</summary>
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

    private sealed class Entry(Guid profileId)
    {
        public readonly Guid ProfileId = profileId;
        public IReadOnlyList<PlacedMinion>? Rows;
        public DateTime Stamp;
        public DateTimeOffset ReadAt, LastAccess, FailedUntil;
        public Exception? Failure;
        public Task<IReadOnlyList<PlacedMinion>>? Loading;
    }
}
