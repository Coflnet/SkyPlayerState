using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Keeps a player's preferences in memory for <see cref="PreferenceCacheRules.Ttl"/>, so a request costs one Redis GET
/// of the player's version token instead of a LocalQuorum read. Every write on any pod replaces the token after the
/// Cassandra write, so another pod sees it with its next request. The token is read before Cassandra is, so a write
/// racing with a read leaves an entry under the old token that the next request drops. When Redis fails, reads go
/// straight to the inner store (nothing is cached) and a write that cannot replace the token is only visible on other
/// pods after the TTL.
/// </summary>
public class CachedRecommendationPreferenceStore(IRecommendationPreferenceStore inner, IPreferenceVersions versions, TimeProvider time,
    ILogger<CachedRecommendationPreferenceStore> logger) : IRecommendationPreferenceStore
{
    private const int SweepThreshold = 10_000;
    private readonly ConcurrentDictionary<Guid, Entry> entries = new();

    private record Entry(string Version, DateTime ReadAt, RecommendationPreferences Preferences);

    public async Task<RecommendationPreferences> Get(Guid playerUuid)
    {
        var version = await TryGetVersion(playerUuid);
        if (version == null)
            return await inner.Get(playerUuid);
        if (entries.TryGetValue(playerUuid, out var entry) && entry.Version == version && Now - entry.ReadAt < PreferenceCacheRules.Ttl)
            return Copy(entry.Preferences);
        var preferences = await inner.Get(playerUuid);
        Remember(playerUuid, new Entry(version, Now, preferences));
        return Copy(preferences);
    }

    public Task Set(Guid playerUuid, string kind, string itemId, bool disabled, DateTime? snoozedUntil)
        => Written(playerUuid, inner.Set(playerUuid, kind, itemId, disabled, snoozedUntil));

    public Task Clear(Guid playerUuid, string kind, string itemId) => Written(playerUuid, inner.Clear(playerUuid, kind, itemId));

    public async Task DeletePlayer(Guid playerUuid)
    {
        entries.TryRemove(playerUuid, out _);
        await inner.DeletePlayer(playerUuid);
        entries.TryRemove(playerUuid, out _);
        await TryVersion(() => versions.Remove(playerUuid), playerUuid);
    }

    private async Task Written(Guid playerUuid, Task write)
    {
        entries.TryRemove(playerUuid, out _);
        await write;
        entries.TryRemove(playerUuid, out _);
        await TryVersion(() => versions.Bump(playerUuid), playerUuid);
    }

    private async Task<string> TryGetVersion(Guid playerUuid)
    {
        try
        {
            return await versions.Current(playerUuid);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "preference version unavailable for {uuid}, reading the store directly", playerUuid);
            return null;
        }
    }

    /// <summary>The write itself succeeded; a failing token update must not fail it (other pods catch up after the TTL).</summary>
    private async Task TryVersion(Func<Task> update, Guid playerUuid)
    {
        try
        {
            await update();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "could not update the preference version of {uuid}, other pods see the change within {ttl}",
                playerUuid, PreferenceCacheRules.Ttl);
        }
    }

    private void Remember(Guid playerUuid, Entry entry)
    {
        entries[playerUuid] = entry;
        if (entries.Count < SweepThreshold)
            return;
        foreach (var (key, old) in entries)
            if (Now - old.ReadAt >= PreferenceCacheRules.Ttl)
                entries.TryRemove(key, out _);
    }

    /// <summary>Callers get their own list: the reader and the engine keep what they were given.</summary>
    private static RecommendationPreferences Copy(RecommendationPreferences source) => new()
    {
        Entries = source.Entries.Select(e => new RecommendationPreference
        {
            Kind = e.Kind, ItemId = e.ItemId, Disabled = e.Disabled, SnoozedUntil = e.SnoozedUntil, UpdatedAt = e.UpdatedAt
        }).ToList()
    };

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
