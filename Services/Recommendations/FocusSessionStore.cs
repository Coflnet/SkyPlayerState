using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>The focus the user pinned: a kind, optionally one recommendation of it.</summary>
public record FocusPinState(string Kind, string ItemId);

/// <summary>
/// A snapshot to stamp. <paramref name="SourceTicks"/> orders the state it was built from
/// (<see cref="Models.StateObject.AppliedAt"/>): a snapshot of an older state never replaces one of a newer state.
/// <paramref name="IsRead"/> marks a read by the mod (GET, pin, unpin), which keeps the session active for pushes.
/// </summary>
public record FocusStampRequest(string ContentHash, long SourceTicks, string SnapshotJson, DateTime Now, bool IsRead);

/// <summary>
/// The outcome of a stamp: the revision, whether the content was new, and the stored snapshot (json) when it was
/// built from a newer state than the request's, which the caller must answer with instead of its own.
/// </summary>
public record FocusStampResult(long Revision, bool Changed, string NewerSnapshotJson = null);

/// <summary>The pin and the last stamped snapshot (json, null when none), read in one round trip.</summary>
public record FocusSessionView(FocusPinState Pin, string SnapshotJson);

/// <summary>
/// Focus session of one player: the pin, the snapshot revision and the last stamped snapshot. Session state, so it
/// lives in Redis with a TTL instead of the preference table; any pod can serve the next focus request. The pin is
/// written only by pin and unpin, the revision and snapshot only by an atomic compare-and-bump, so a concurrent GET
/// can never undo a pin.
/// </summary>
public interface IFocusSessionStore
{
    /// <summary>Null when nothing is pinned or the session expired.</summary>
    Task<FocusPinState> GetPin(Guid playerUuid);
    /// <summary>Pin and stored snapshot; the snapshot's focus is the one the display shows, kept until it is done.</summary>
    Task<FocusSessionView> GetSession(Guid playerUuid);
    /// <summary>Sets the pin, or clears it when <paramref name="pin"/> is null, and forgets the stored snapshot. Touches no other field.</summary>
    Task SetPin(Guid playerUuid, FocusPinState pin);
    /// <summary>
    /// Atomically: when the stored snapshot comes from a newer state (and is at most
    /// <see cref="FocusSessionRules.PreferStoredFor"/> old), returns it unchanged. Otherwise, when the hash differs
    /// from the stored one, stores hash and snapshot and increments the revision. Restarts the TTL. Never touches the pin.
    /// </summary>
    Task<FocusStampResult> Stamp(Guid playerUuid, FocusStampRequest request);
    /// <summary>When the mod last read the focus (GET, pin, unpin); null without a session.</summary>
    Task<DateTime?> LastRead(Guid playerUuid);
    /// <summary>The last stamped snapshot (json), null when none is stored.</summary>
    Task<string> GetSnapshot(Guid playerUuid);
    /// <summary>
    /// After a preference change: the stored snapshot no longer wins over a request (it was built with the old
    /// preferences), but it is kept as the memory of the current focus. Pin and revision stay.
    /// </summary>
    Task ForgetSnapshot(Guid playerUuid);
    Task Delete(Guid playerUuid);
}

/// <summary>Timing rules shared by the stores.</summary>
public static class FocusSessionRules
{
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(6);
    /// <summary>
    /// How long a stored snapshot of a newer state wins over a request built from an older one. Covers the state
    /// mirror (60 s TTL, synced at most once per second and only on an update) and the Cassandra save throttle (8 s).
    /// </summary>
    public static readonly TimeSpan PreferStoredFor = TimeSpan.FromMinutes(2);
}

/// <summary>Focus sessions on the state Redis (REDIS_HOST) as a hash under recfocus:{uuid}.</summary>
public class RedisFocusSessionStore(IConnectionMultiplexer redis) : IFocusSessionStore
{
    public static readonly TimeSpan Ttl = FocusSessionRules.Ttl;
    private static readonly RedisValue[] PinFields = ["pinKind", "pinId"];
    private static readonly RedisValue[] SessionFields = ["pinKind", "pinId", "snap"];
    private static readonly RedisValue[] PreferenceFields = ["src", "at"];

    internal const string SetPinScript = @"
if ARGV[1] == '' then
  redis.call('HDEL', KEYS[1], 'pinKind', 'pinId')
else
  redis.call('HSET', KEYS[1], 'pinKind', ARGV[1])
  if ARGV[2] == '' then redis.call('HDEL', KEYS[1], 'pinId') else redis.call('HSET', KEYS[1], 'pinId', ARGV[2]) end
end
redis.call('HDEL', KEYS[1], 'snap', 'src', 'at')
redis.call('EXPIRE', KEYS[1], ARGV[3])
return 1";

    /// <summary>
    /// ARGV: hash, source (µs since 1970), snapshot json, ttl seconds, now (unix seconds), prefer-stored seconds, is read
    /// (1/0). Every exit goes through <c>finish</c>, which sets the TTL after the writes: an EXPIRE before them is a no-op
    /// on a missing key (first stamp, or deleted by the data deletion), and the HSET would then create it without a TTL.
    /// </summary>
    internal const string StampScript = @"
local function finish(result)
  redis.call('EXPIRE', KEYS[1], ARGV[4])
  return result
end
local src = tonumber(ARGV[2])
local now = tonumber(ARGV[5])
if ARGV[7] == '1' then redis.call('HSET', KEYS[1], 'read', ARGV[5]) end
local storedSrc = tonumber(redis.call('HGET', KEYS[1], 'src') or '-1')
local storedAt = tonumber(redis.call('HGET', KEYS[1], 'at') or '0')
local rev = tonumber(redis.call('HGET', KEYS[1], 'rev') or '0')
if src < storedSrc and now - storedAt <= tonumber(ARGV[6]) then
  local snap = redis.call('HGET', KEYS[1], 'snap')
  if snap then return finish({rev, 0, snap}) end
end
if redis.call('HGET', KEYS[1], 'hash') ~= ARGV[1] then
  rev = redis.call('HINCRBY', KEYS[1], 'rev', 1)
  redis.call('HSET', KEYS[1], 'hash', ARGV[1], 'src', ARGV[2], 'snap', ARGV[3], 'at', ARGV[5])
  return finish({rev, 1})
end
if src >= storedSrc then redis.call('HSET', KEYS[1], 'src', ARGV[2], 'snap', ARGV[3], 'at', ARGV[5]) end
return finish({rev, 0})";

    public async Task<FocusPinState> GetPin(Guid playerUuid)
    {
        var values = await redis.GetDatabase().HashGetAsync(Key(playerUuid), PinFields);
        if (values[0].IsNullOrEmpty)
            return null;
        return new FocusPinState(values[0].ToString(), values[1].IsNullOrEmpty ? null : values[1].ToString());
    }

    public async Task<FocusSessionView> GetSession(Guid playerUuid)
    {
        var values = await redis.GetDatabase().HashGetAsync(Key(playerUuid), SessionFields);
        var pin = values[0].IsNullOrEmpty ? null : new FocusPinState(values[0].ToString(), values[1].IsNullOrEmpty ? null : values[1].ToString());
        return new FocusSessionView(pin, values[2].IsNullOrEmpty ? null : values[2].ToString());
    }

    public Task SetPin(Guid playerUuid, FocusPinState pin)
        => redis.GetDatabase().ScriptEvaluateAsync(SetPinScript, new RedisKey[] { Key(playerUuid) },
            new RedisValue[] { pin?.Kind ?? "", pin?.ItemId ?? "", (long)Ttl.TotalSeconds });

    public async Task<FocusStampResult> Stamp(Guid playerUuid, FocusStampRequest request)
    {
        var result = await redis.GetDatabase().ScriptEvaluateAsync(StampScript, new RedisKey[] { Key(playerUuid) },
            new RedisValue[]
            {
                request.ContentHash, ScriptSource(request.SourceTicks), request.SnapshotJson, (long)Ttl.TotalSeconds,
                UnixSeconds(request.Now), (long)FocusSessionRules.PreferStoredFor.TotalSeconds, request.IsRead ? 1 : 0
            });
        return Parse((RedisResult[])result);
    }

    internal static FocusStampResult Parse(RedisResult[] values)
    {
        var newer = values.Length > 2 ? values[2].ToString() : null;
        return new FocusStampResult((long)values[0], (long)values[1] == 1, newer);
    }

    public async Task<DateTime?> LastRead(Guid playerUuid)
    {
        var value = await redis.GetDatabase().HashGetAsync(Key(playerUuid), "read");
        if (value.IsNullOrEmpty || !value.TryParse(out long seconds))
            return null;
        return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
    }

    public async Task<string> GetSnapshot(Guid playerUuid)
    {
        var value = await redis.GetDatabase().HashGetAsync(Key(playerUuid), "snap");
        return value.IsNullOrEmpty ? null : value.ToString();
    }

    public Task ForgetSnapshot(Guid playerUuid) => redis.GetDatabase().HashDeleteAsync(Key(playerUuid), PreferenceFields);

    public Task Delete(Guid playerUuid) => redis.GetDatabase().KeyDeleteAsync(Key(playerUuid));

    internal static string Key(Guid playerUuid) => $"recfocus:{playerUuid:N}";

    /// <summary>
    /// The source as microseconds since 1970: Lua numbers are doubles, exact only up to 2^53, and today's
    /// <see cref="DateTime.Ticks"/> (~6.4e17) would lose about 13 µs, enough to misorder two close updates.
    /// </summary>
    internal static long ScriptSource(long ticks)
        => ticks <= DateTime.UnixEpoch.Ticks ? 0 : (ticks - DateTime.UnixEpoch.Ticks) / 10;

    private static long UnixSeconds(DateTime time) => new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)).ToUnixTimeSeconds();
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

    public async Task<FocusSessionView> GetSession(Guid playerUuid)
        => new(await GetPin(playerUuid), await GetSnapshot(playerUuid));

    public Task SetPin(Guid playerUuid, FocusPinState pin)
    {
        var session = sessions.GetOrAdd(playerUuid, _ => new Session());
        lock (sessions)
        {
            session.Pin = pin;
            session.DropSnapshot();
            PinWrites++;
        }
        return Task.CompletedTask;
    }

    public Task<FocusStampResult> Stamp(Guid playerUuid, FocusStampRequest request)
    {
        var session = sessions.GetOrAdd(playerUuid, _ => new Session());
        lock (sessions)
            return Task.FromResult(session.Stamp(request));
    }

    public Task<DateTime?> LastRead(Guid playerUuid)
    {
        sessions.TryGetValue(playerUuid, out var session);
        lock (sessions)
            return Task.FromResult(session?.ReadAt);
    }

    public Task<string> GetSnapshot(Guid playerUuid)
    {
        sessions.TryGetValue(playerUuid, out var session);
        lock (sessions)
            return Task.FromResult(session?.Snapshot);
    }

    public Task ForgetSnapshot(Guid playerUuid)
    {
        if (!sessions.TryGetValue(playerUuid, out var session))
            return Task.CompletedTask;
        lock (sessions)
            session.ForgetSnapshot();
        return Task.CompletedTask;
    }

    public Task Delete(Guid playerUuid)
    {
        sessions.TryRemove(playerUuid, out _);
        return Task.CompletedTask;
    }

    private sealed class Session
    {
        public FocusPinState Pin;
        public DateTime? ReadAt;
        private long revision;
        private string hash;
        private long source = -1;
        private string snapshot;
        private DateTime storedAt;

        public string Snapshot => snapshot;

        public FocusStampResult Stamp(FocusStampRequest request)
        {
            if (request.IsRead)
                ReadAt = request.Now;
            if (PrefersStored(request))
                return new FocusStampResult(revision, false, snapshot);
            if (hash != request.ContentHash)
            {
                hash = request.ContentHash;
                Store(request);
                return new FocusStampResult(++revision, true);
            }
            if (request.SourceTicks >= source)
                Store(request);
            return new FocusStampResult(revision, false);
        }

        private bool PrefersStored(FocusStampRequest request)
            => snapshot != null && request.SourceTicks < source && request.Now - storedAt <= FocusSessionRules.PreferStoredFor;

        private void Store(FocusStampRequest request)
        {
            source = request.SourceTicks;
            snapshot = request.SnapshotJson;
            storedAt = request.Now;
        }

        /// <summary>Keeps the snapshot as the focus memory, it only stops winning over requests.</summary>
        public void ForgetSnapshot() => source = -1;

        public void DropSnapshot()
        {
            snapshot = null;
            source = -1;
        }
    }
}
