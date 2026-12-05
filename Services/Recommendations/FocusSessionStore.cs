using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>The focus the user pinned: a kind, optionally one recommendation of it.</summary>
public record FocusPinState(string Kind, string ItemId);

/// <summary>
/// Focus session of one player: the pin and the snapshot revision. Session state, so it lives in Redis with a TTL
/// instead of the preference table; any pod can serve the next focus request. The pin is written only by pin and
/// unpin, the revision only by an atomic compare-and-bump, so a concurrent GET can never undo a pin.
/// </summary>
public interface IFocusSessionStore
{
    /// <summary>Null when nothing is pinned or the session expired.</summary>
    Task<FocusPinState> GetPin(Guid playerUuid);
    /// <summary>Sets the pin, or clears it when <paramref name="pin"/> is null. Touches no other field.</summary>
    Task SetPin(Guid playerUuid, FocusPinState pin);
    /// <summary>
    /// Atomically: when <paramref name="contentHash"/> differs from the stored one, stores it and increments the
    /// revision. Returns the (possibly new) revision and restarts the TTL. Never touches the pin.
    /// </summary>
    Task<long> StampRevision(Guid playerUuid, string contentHash);
    Task Delete(Guid playerUuid);
}

/// <summary>Focus sessions on the state Redis (REDIS_HOST) as a hash under recfocus:{uuid}.</summary>
public class RedisFocusSessionStore(IConnectionMultiplexer redis) : IFocusSessionStore
{
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(6);
    private static readonly RedisValue[] PinFields = ["pinKind", "pinId"];

    internal const string SetPinScript = @"
if ARGV[1] == '' then
  redis.call('HDEL', KEYS[1], 'pinKind', 'pinId')
else
  redis.call('HSET', KEYS[1], 'pinKind', ARGV[1])
  if ARGV[2] == '' then redis.call('HDEL', KEYS[1], 'pinId') else redis.call('HSET', KEYS[1], 'pinId', ARGV[2]) end
end
redis.call('EXPIRE', KEYS[1], ARGV[3])
return 1";

    internal const string StampScript = @"
local rev
if redis.call('HGET', KEYS[1], 'hash') ~= ARGV[1] then
  rev = redis.call('HINCRBY', KEYS[1], 'rev', 1)
  redis.call('HSET', KEYS[1], 'hash', ARGV[1])
else
  rev = tonumber(redis.call('HGET', KEYS[1], 'rev') or '0')
end
redis.call('EXPIRE', KEYS[1], ARGV[2])
return rev";

    public async Task<FocusPinState> GetPin(Guid playerUuid)
    {
        var values = await redis.GetDatabase().HashGetAsync(Key(playerUuid), PinFields);
        if (values[0].IsNullOrEmpty)
            return null;
        return new FocusPinState(values[0].ToString(), values[1].IsNullOrEmpty ? null : values[1].ToString());
    }

    public Task SetPin(Guid playerUuid, FocusPinState pin)
        => redis.GetDatabase().ScriptEvaluateAsync(SetPinScript, new RedisKey[] { Key(playerUuid) },
            new RedisValue[] { pin?.Kind ?? "", pin?.ItemId ?? "", (long)Ttl.TotalSeconds });

    public async Task<long> StampRevision(Guid playerUuid, string contentHash)
    {
        var result = await redis.GetDatabase().ScriptEvaluateAsync(StampScript, new RedisKey[] { Key(playerUuid) },
            new RedisValue[] { contentHash, (long)Ttl.TotalSeconds });
        return (long)result;
    }

    public Task Delete(Guid playerUuid) => redis.GetDatabase().KeyDeleteAsync(Key(playerUuid));

    internal static string Key(Guid playerUuid) => $"recfocus:{playerUuid:N}";
}

/// <summary>In-memory <see cref="IFocusSessionStore"/> with the same field semantics, for tests.</summary>
public class InMemoryFocusSessionStore : IFocusSessionStore
{
    private readonly ConcurrentDictionary<Guid, Session> sessions = new();

    /// <summary>How often the pin fields were written.</summary>
    public int PinWrites { get; private set; }

    public Task<FocusPinState> GetPin(Guid playerUuid)
    {
        sessions.TryGetValue(playerUuid, out var session);
        lock (sessions)
            return Task.FromResult(session?.Pin);
    }

    public Task SetPin(Guid playerUuid, FocusPinState pin)
    {
        var session = sessions.GetOrAdd(playerUuid, _ => new Session());
        lock (sessions)
        {
            session.Pin = pin;
            PinWrites++;
        }
        return Task.CompletedTask;
    }

    public Task<long> StampRevision(Guid playerUuid, string contentHash)
    {
        var session = sessions.GetOrAdd(playerUuid, _ => new Session());
        lock (sessions)
            return Task.FromResult(session.Stamp(contentHash));
    }

    public Task Delete(Guid playerUuid)
    {
        sessions.TryRemove(playerUuid, out _);
        return Task.CompletedTask;
    }

    private sealed class Session
    {
        public FocusPinState Pin;
        private long revision;
        private string hash;

        public long Stamp(string contentHash)
        {
            if (hash == contentHash)
                return revision;
            hash = contentHash;
            return ++revision;
        }
    }
}
