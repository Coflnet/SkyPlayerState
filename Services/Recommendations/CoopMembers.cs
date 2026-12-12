using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Proxy.Client.Api;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>How many players share a profile (co-op members that did not leave or get deleted).</summary>
public interface ICoopMembers
{
    /// <summary>
    /// The member count when it is known from an earlier load, else null. Never waits for the Hypixel api: an unknown or
    /// expired entry starts a background load and the next call sees the result.
    /// </summary>
    int? Cached(Guid playerUuid, Guid profileId);
}

/// <summary>
/// Member counts from the Hypixel profile api through the proxy (<c>/v2/skyblock/profile?profile=</c>, one profile instead of
/// the megabytes of <c>/profiles</c>), the same member rule <c>FullAfVersionAdapter</c> in SkyModCommands uses for the auction list space. Nothing else in the state knows the
/// member count: the Manage Auctions menu only shows the other sellers' running auctions (a lower bound) and the
/// co-op profile menu loads its member heads lazily ("Loading...").
/// </summary>
public class CoopMemberService : ICoopMembers
{
    /// <summary>Members change rarely (a co-op invite), so a load is trusted for this long.</summary>
    public static readonly TimeSpan SuccessTtl = TimeSpan.FromHours(12);
    /// <summary>A failed load is not retried sooner than this, so a proxy outage is not hammered.</summary>
    public static readonly TimeSpan FailureTtl = TimeSpan.FromMinutes(10);
    private const int MaxEntries = 20_000;
    private const int TrimTarget = MaxEntries * 9 / 10;
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);

    private readonly Func<string, CancellationToken, Task<string>> fetch;
    private readonly TimeProvider time;
    private readonly ILogger logger;
    private readonly ConcurrentDictionary<(Guid Player, Guid Profile), Entry> cache = new();

    private sealed class Entry(int? count, DateTime at, bool loading, bool failed = false)
    {
        public int? Count { get; } = count;
        public DateTime At { get; } = at;
        public bool Loading { get; } = loading;
        public bool Failed { get; } = failed;
    }

    public CoopMemberService(IProxyApi proxy, TimeProvider time, ILogger<CoopMemberService> logger)
        : this(proxy == null ? null : (path, ct) => proxy.ProxyHypixelGetAsync(path, 0, ct), time, logger)
    {
    }

    /// <summary>The download is replaced by <paramref name="fetch"/> (null: no source, counts stay unknown).</summary>
    internal CoopMemberService(Func<string, Task<string>> fetch, TimeProvider time, ILogger logger)
        : this(fetch == null ? null : (path, _) => fetch(path), time, logger)
    {
    }

    /// <summary>The download gets a token that is cancelled after the load timeout, so a hung request is abandoned, not just ignored.</summary>
    private CoopMemberService(Func<string, CancellationToken, Task<string>> fetch, TimeProvider time, ILogger logger)
    {
        this.fetch = fetch;
        this.time = time;
        this.logger = logger;
    }

    public int? Cached(Guid playerUuid, Guid profileId)
    {
        if (fetch == null || playerUuid == Guid.Empty || profileId == Guid.Empty)
            return null;
        var key = (playerUuid, profileId);
        var now = time.GetUtcNow().UtcDateTime;
        while (true)
        {
            if (!cache.TryGetValue(key, out var entry))
            {
                if (!cache.TryAdd(key, new Entry(null, now, true)))
                    continue;
                StartLoad(key, null, now);
                return null;
            }
            if (entry.Loading || !IsExpired(entry, now))
                return entry.Count;
            if (cache.TryUpdate(key, new Entry(entry.Count, now, true), entry)) // only the caller that wins the swap loads
            {
                StartLoad(key, entry.Count, now);
                return entry.Count;
            }
        }
    }

    internal int EntryCount => cache.Count;

    private static bool IsExpired(Entry entry, DateTime now) => now - entry.At > (entry.Failed ? FailureTtl : SuccessTtl);

    private void StartLoad((Guid Player, Guid Profile) key, int? previous, DateTime now)
    {
        if (cache.Count > MaxEntries)
            Evict(now);
        _ = Load(key, previous, now);
    }

    /// <summary>
    /// Drops loaded entries older than a full ttl (entries still loading stay). When that is not enough the oldest loaded
    /// ones go too, down to <see cref="TrimTarget"/>, so the next scan is a few thousand inserts away instead of the next one.
    /// </summary>
    private void Evict(DateTime now)
    {
        foreach (var old in cache.Where(e => !e.Value.Loading && now - e.Value.At > SuccessTtl).Select(e => e.Key).ToList())
            cache.TryRemove(old, out _);
        var excess = cache.Count - TrimTarget;
        if (excess <= 0)
            return;
        var oldest = cache.Where(e => !e.Value.Loading).OrderBy(e => e.Value.At).Take(excess).Select(e => e.Key).ToList();
        foreach (var key in oldest)
            cache.TryRemove(key, out _);
    }

    private async Task Load((Guid Player, Guid Profile) key, int? previous, DateTime startedAt)
    {
        int? count = null;
        try
        {
            using var timeout = new CancellationTokenSource(LoadTimeout);
            var json = await fetch($"/v2/skyblock/profile?profile={key.Profile}", timeout.Token).WaitAsync(LoadTimeout);
            count = CoopMemberParser.CountMembers(json, key.Profile);
        }
        catch (Exception e)
        {
            logger?.LogWarning(e, "Could not load the co-op member count of {player}", key.Player);
        }
        // a failed reload keeps the old count (stale beats unknown) and is retried after the failure delay
        cache[key] = new Entry(count ?? previous, startedAt, false, failed: count == null);
    }
}

/// <summary>Reads the member count out of a Hypixel <c>/v2/skyblock/profiles</c> response.</summary>
public static class CoopMemberParser
{
    /// <summary>
    /// Members of the profile <paramref name="profileId"/> without a deletion notice (a deleted member no longer shares
    /// the auction slots); null when the response is not a profile list or does not hold the profile.
    /// </summary>
    public static int? CountMembers(string json, Guid profileId)
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return CountIn(doc.RootElement, profileId);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int? CountIn(JsonElement root, Guid profileId)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("profile", out var profile) || profile.ValueKind != JsonValueKind.Object)
            return null;
        if (!IsProfile(profile, profileId) || !profile.TryGetProperty("members", out var members) || members.ValueKind != JsonValueKind.Object)
            return null;
        return CountActive(members);
    }

    /// <summary>The response is the profile asked for; a different <c>profile_id</c> is not trusted.</summary>
    private static bool IsProfile(JsonElement profile, Guid profileId)
        => profile.TryGetProperty("profile_id", out var id) && id.ValueKind == JsonValueKind.String
           && Guid.TryParse(id.GetString(), out var parsed) && parsed == profileId;

    private static int CountActive(JsonElement members)
    {
        var count = 0;
        foreach (var member in members.EnumerateObject())
        {
            if (!IsDeleted(member.Value))
                count++;
        }
        return count;
    }

    private static bool IsDeleted(JsonElement member)
        => member.ValueKind == JsonValueKind.Object && member.TryGetProperty("profile", out var profile) && profile.ValueKind == JsonValueKind.Object
           && profile.TryGetProperty("deletion_notice", out var notice) && notice.ValueKind == JsonValueKind.Object
           && notice.TryGetProperty("timestamp", out var at) && at.ValueKind != JsonValueKind.Null;
}
