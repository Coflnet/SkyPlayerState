using System;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// A per-player token that changes whenever the player's preferences changed on any pod. Caches remember the token
/// they read under; a different token means the cached copy is outdated.
/// </summary>
public interface IPreferenceVersions
{
    /// <summary>The current token; created when there is none. Throws when the backing store is down.</summary>
    Task<string> Current(Guid playerUuid);
    /// <summary>Replaces the token, so every cache that read the old one misses.</summary>
    Task Bump(Guid playerUuid);
    /// <summary>Removes the token (player data deletion); the next <see cref="Current"/> creates a new one.</summary>
    Task Remove(Guid playerUuid);
}

/// <summary>
/// Redis tokens (random guid, not a counter, so a removed and recreated key can never repeat an old value). The key
/// holds no player data and expires on its own long after any cache entry (<see cref="PreferenceCacheRules.Ttl"/>).
/// </summary>
public class RedisPreferenceVersions(IConnectionMultiplexer redis) : IPreferenceVersions
{
    public static readonly TimeSpan KeyTtl = TimeSpan.FromDays(2);

    public async Task<string> Current(Guid playerUuid)
    {
        var db = redis.GetDatabase();
        var key = Key(playerUuid);
        var value = await db.StringGetAsync(key);
        if (value.HasValue)
            return value;
        await db.StringSetAsync(key, NewToken(), KeyTtl, When.NotExists);
        return await db.StringGetAsync(key);
    }

    public Task Bump(Guid playerUuid) => redis.GetDatabase().StringSetAsync(Key(playerUuid), NewToken(), KeyTtl);

    public Task Remove(Guid playerUuid) => redis.GetDatabase().KeyDeleteAsync(Key(playerUuid));

    private static string NewToken() => Guid.NewGuid().ToString("N");

    internal static string Key(Guid playerUuid) => "recommendation:prefversion:" + playerUuid.ToString("N");
}

public static class PreferenceCacheRules
{
    /// <summary>Upper bound for a stale read when the token could not be bumped (redis down during a write).</summary>
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
}
