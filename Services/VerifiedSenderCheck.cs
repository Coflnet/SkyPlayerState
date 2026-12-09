using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerName.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>What <see cref="VerifiedSenderCheck"/> found out about the sender of an update</summary>
public enum SenderVerification
{
    /// <summary>Not checked (no UserId, anonymous state), the guard decides as before</summary>
    NotChecked,
    /// <summary>The sender verified the minecraft account of the state</summary>
    Verified,
    /// <summary>Nobody verified the minecraft account, any logged in sender may write</summary>
    Unclaimed,
    /// <summary>Someone verified the minecraft account, but not the sender</summary>
    NotVerified,
    /// <summary>Could not be found out (McConnect or name lookup failed) and the sender isn't known</summary>
    Unknown
}

/// <summary>
/// The player name on an update is self declared by the mod and the UserId only proves the sender is logged in.
/// Checks that the sender verified the minecraft account the update is for.
/// Confirmed senders are stored on the state (<see cref="StateObject.VerifiedUserIds"/>), so McConnect is only
/// asked when a sender isn't known yet or was confirmed longer than <see cref="RecheckAfter"/> ago.
/// Never throws, runs on the consumer while the state is locked.
/// </summary>
public class VerifiedSenderCheck
{
    /// <summary>Known senders are confirmed again after this, an unverify takes effect at the latest then</summary>
    public static readonly TimeSpan RecheckAfter = TimeSpan.FromDays(1);
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(3);
    // short, newly verified accounts and users should take effect soon
    private static readonly TimeSpan LookupCacheTime = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan NameCacheTime = TimeSpan.FromHours(1);
    /// <summary>
    /// After a failed lookup no lookups are tried for this long, the consumer must not wait for (and log)
    /// a timeout on every update while McConnect or the name service is down
    /// </summary>
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(30);
    private static readonly Prometheus.Counter checkCount = Prometheus.Metrics.CreateCounter("sky_playerstate_sender_check",
        "Results of checking that the logged in sender of an update verified the minecraft account.", new Prometheus.CounterConfiguration { LabelNames = new[] { "result" } });

    private readonly McConnect.Api.IConnectApi connectApi;
    private readonly IPlayerNameApi playerNameApi;
    private readonly ILogger<VerifiedSenderCheck> logger;
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 200_000 });
    private long backoffUntilTicks;

    public VerifiedSenderCheck(McConnect.Api.IConnectApi connectApi, IPlayerNameApi playerNameApi, ILogger<VerifiedSenderCheck> logger)
    {
        this.connectApi = connectApi;
        this.playerNameApi = playerNameApi;
        this.logger = logger;
    }

    /// <summary>
    /// Checks the sender of <paramref name="msg"/> against <paramref name="state"/>, remembering confirmed senders on the state.
    /// The caller must hold the state lock.
    /// </summary>
    public async Task<SenderVerification> Check(UpdateMessage msg, StateObject state)
    {
        if (string.IsNullOrWhiteSpace(msg.UserId) || StateObject.IsAnonymous(state.PlayerId))
            return SenderVerification.NotChecked;
        var known = state.VerifiedUserIds ??= new();
        var wasKnown = known.TryGetValue(msg.UserId, out var confirmedAt);
        if (wasKnown && DateTime.UtcNow - confirmedAt < RecheckAfter)
            return Count(SenderVerification.Verified, "known");
        // a known owner keeps writing while McConnect is unavailable
        var failedResult = wasKnown ? SenderVerification.Verified : SenderVerification.Unknown;
        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref backoffUntilTicks))
            return Count(failedResult, wasKnown ? "backoff_known" : "backoff");
        SenderVerification result;
        try
        {
            using var cts = new CancellationTokenSource(LookupTimeout);
            result = await Lookup(msg.UserId, state, cts.Token);
        }
        catch (Exception e)
        {
            Interlocked.Exchange(ref backoffUntilTicks, (DateTime.UtcNow + FailureBackoff).Ticks);
            logger.LogWarning(e, "could not check sender {user} of {player}, not checking for {backoff}", msg.UserId, state.PlayerId, FailureBackoff);
            return Count(failedResult, wasKnown ? "failed_known" : "failed");
        }
        if (result == SenderVerification.Verified)
            known[msg.UserId] = DateTime.UtcNow;
        else if (result is SenderVerification.NotVerified or SenderVerification.Unclaimed)
            known.Remove(msg.UserId); // unverified since it was confirmed
        return Count(result, result.ToString().ToLowerInvariant());
    }

    private async Task<SenderVerification> Lookup(string userId, StateObject state, CancellationToken token)
    {
        var uuid = state.McInfo?.Uuid is Guid stored && stored != default ? stored : await ResolveUuid(state.PlayerId, token);
        if (uuid == null)
            // nobody can have verified an account without uuid, unless the state knows otherwise
            return state.VerifiedUserIds.Count == 0 ? SenderVerification.Unclaimed : SenderVerification.Unknown;
        var mcUuid = uuid.Value.ToString("N");
        // only returns a user if a verified link exists, nobody verified is an empty 204 (null).
        // Every error status throws, also 404 which the route doesn't produce
        var verifiedBy = await Cached("mc:" + mcUuid, () => connectApi.ConnectMinecraftMcUuidGetAsync(mcUuid, cancellationToken: token));
        if (verifiedBy == null || (string.IsNullOrEmpty(verifiedBy.ExternalId) && !(verifiedBy.Accounts?.Count > 0)))
            return SenderVerification.Unclaimed;
        if (verifiedBy.ExternalId == userId)
            return SenderVerification.Verified;
        // McConnect names one user per account, others (more emails) can have it verified too
        var sender = await Cached("user:" + userId, () => connectApi.ConnectUserUserIdGetAsync(userId, cancellationToken: token));
        var verified = sender?.Accounts?.Any(a => a.Verified && Guid.TryParse(a.AccountUuid, out var account) && account == uuid.Value) == true;
        return verified ? SenderVerification.Verified : SenderVerification.NotVerified;
    }

    /// <summary>
    /// The uuid of the player name, null if the name is unknown. Lookup errors throw.
    /// Same source as <see cref="ProfileAndNameUpdate"/>.
    /// </summary>
    private async Task<Guid?> ResolveUuid(string playerName, CancellationToken token)
    {
        var key = "name:" + playerName.ToLowerInvariant();
        if (cache.TryGetValue(key, out Guid? cached))
            return cached;
        var response = await playerNameApi.PlayerNameUuidNameGetAsync(playerName, cancellationToken: token);
        Guid? uuid = Guid.TryParse(response?.Trim('"'), out var parsed) ? parsed : null;
        // unknown names are cached shortly, the player may just have joined
        cache.Set(key, uuid, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = uuid == null ? LookupCacheTime : NameCacheTime });
        return uuid;
    }

    private async Task<T> Cached<T>(string key, Func<Task<T>> load)
    {
        if (cache.TryGetValue(key, out T value))
            return value;
        value = await load();
        cache.Set(key, value, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = LookupCacheTime });
        return value;
    }

    private static SenderVerification Count(SenderVerification result, string label)
    {
        checkCount.WithLabels(label).Inc();
        return result;
    }
}
