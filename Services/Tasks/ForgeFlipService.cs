using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Crafts.Client.Api;
using Coflnet.Sky.Crafts.Client.Model;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RestSharp;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Resolves the forge flips a task can suggest. Instead of calling the PlayerState HTTP api for
/// the heart of the mountain tier (which would be a self call) the caller's own
/// <see cref="ExtractedInfo"/> is used directly. Implements <see cref="IForgeFlipService"/> so
/// <see cref="ForgeTask"/>/<see cref="ForgeCraftTask"/> resolve it via <see
/// cref="TaskParams.GetService{T}"/> instead of depending on this concrete type, which lets tests
/// substitute a mock.
/// </summary>
public class ForgeFlipService : IForgeFlipService
{
    private readonly IForgeApi forgeApi;
    private readonly ProfileForgeClient profileClient;

    public ForgeFlipService(IForgeApi forgeApi, ProfileForgeClient profileClient)
    {
        this.forgeApi = forgeApi;
        this.profileClient = profileClient;
    }

    /// <summary>
    /// The tier the menu readings give. The profile data may be up to 10 min old and a reading a lower bound (a scrolled view);
    /// tiers never drop, so the higher one is right. The old profile independent field may be another profile's tier, it is
    /// only used while the profile data knows nothing (tier 0).
    /// </summary>
    internal static int MenuTier(ExtractedInfo extractedInfo, int profileTier)
        => (profileTier > 0 ? HotmTiers.OfProfile(extractedInfo) : HotmTiers.Of(extractedInfo))?.Tier ?? 0;

    public Task<IEnumerable<ForgeFlip>> GetForgeFlips(TaskParams parameters)
        => GetForgeFlips(parameters.PlayerUuid, parameters.ExtractedInfo);

    public async Task<IEnumerable<ForgeFlip>> GetForgeFlips(string mcUuid, ExtractedInfo extractedInfo, string profile = "current")
    {
        var profileId = extractedInfo?.CurrentProfileId ?? Guid.Empty;
        // never waits for the profile service (a cold lookup took 1.4 s of the plan build): the cached answer, else the
        // live Heart of the Mountain tier and no quick forge, while the lookup runs in the background for the next build
        var unlocked = mcUuid == null ? null : profileClient.GetForgeDataIfCached(mcUuid, profile, profileId) ?? new ProfileForgeClient.ForgeData();
        var forgeFlips = await forgeApi.GetAllForgeAsync();
        // SkyCrafts' Duration is the own recipe only, its profit per hour counts the forged ingredients too
        foreach (var flip in forgeFlips)
            flip.Duration += flip.CraftData?.Ingredients?.Sum(i => i.ForgeDuration) ?? 0;
        if (unlocked == null)
            return forgeFlips;
        unlocked.HotMLevel = Math.Max(unlocked.HotMLevel, MenuTier(extractedInfo, unlocked.HotMLevel));
        var result = new List<ForgeFlip>();
        foreach (var item in forgeFlips)
        {
            if (unlocked.HotMLevel < item.RequiredHotMLevel)
                continue;
            if (item.ProfitPerHour <= 0)
                continue;
            ForgeFlipProfit.Record(item);
            if (unlocked.QuickForgeSpeed != 0)
            {
                item.Duration = (int)((float)item.Duration * unlocked.QuickForgeSpeed);
            }
            if (item.ProfitPerHour > 1_000_000_000) // probably a calculation error, use daily volume instead
                item.ProfitPerHour = (item.CraftData.SellPrice - item.CraftData.CraftCost) * item.CraftData.Volume;
            result.Add(item);
        }
        return result.OrderByDescending(r => r.ProfitPerHour);
    }
}

/// <summary>
/// The profit of one craft of a flip, taken before <see cref="ForgeFlipService"/> shortens its duration for quick forge
/// or replaces its rate by the daily volume fallback: both leave SkyCrafts' profit per hour out of step with the
/// duration, so the per-craft profit cannot be derived from the adjusted flip.
/// </summary>
public static class ForgeFlipProfit
{
    /// <summary>SkyCrafts' rate is per this many seconds at least (a craft takes its duration plus <see cref="OverheadSeconds"/>).</summary>
    private const double MinCycleSeconds = 300, OverheadSeconds = 100, MaxPlausibleRate = 1_000_000_000;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ForgeFlip, System.Runtime.CompilerServices.StrongBox<double?>> recorded = new();

    /// <summary>Remembers the per-craft profit of a flip as it came from SkyCrafts (the first record wins); call before changing the flip.</summary>
    public static void Record(ForgeFlip flip) => recorded.TryAdd(flip, new System.Runtime.CompilerServices.StrongBox<double?>(FromRate(flip)));

    /// <summary>The recorded per-craft profit, else the one of the flip as it is (right for a flip nobody adjusted); null when implausible.</summary>
    public static double? PerCraft(ForgeFlip flip)
        => recorded.TryGetValue(flip, out var known) ? known.Value : FromRate(flip);

    internal static double? FromRate(ForgeFlip flip)
    {
        if (!(flip.ProfitPerHour > 0) || flip.ProfitPerHour > MaxPlausibleRate)
            return null;
        var cycleSeconds = Math.Max(flip.Duration + OverheadSeconds, MinCycleSeconds);
        return flip.ProfitPerHour * cycleSeconds / 3600;
    }
}

/// <summary>
/// Slim profile service client, only the forge data lookup the task system needs. The profile service may fetch the
/// Hypixel api on a miss (seen at 5.4 s inside one plan build), so plan builds use <see cref="GetForgeDataIfCached"/>
/// and never wait for it; a lookup is capped at <see cref="Timeout"/>, shared by
/// concurrent callers and cached: <see cref="CacheFor"/> after success, <see cref="FailureCacheFor"/> after a failure or
/// timeout (then the defaults are used: no Heart of the Mountain tier from here, no quick forge). Callers get their own
/// copy, so adjusting it (the live Heart of the Mountain tier) never leaks into the cache, and the key includes the
/// profile id when known, so a profile switch does not reuse the forge data of "current" from before it.
/// </summary>
public class ProfileForgeClient
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan FailureCacheFor = TimeSpan.FromMinutes(1);
    /// <summary>Expired entries are dropped at most this often.</summary>
    public static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);
    private readonly RestClient profileClient;
    private readonly ILogger<ProfileForgeClient> logger;
    private readonly ConcurrentDictionary<string, CachedLookup> cache = new();
    /// <summary>The last successful answer per key, served while an expired entry is refreshed (stale-while-revalidate).</summary>
    private readonly ConcurrentDictionary<string, ForgeData> lastGood = new();
    private readonly object sweepLock = new();
    private DateTime nextSweepAt;

    public ProfileForgeClient(IConfiguration config, ILogger<ProfileForgeClient> logger)
    {
        profileClient = new RestClient(config["PROFILE_BASE_URL"] ?? "http://localhost:5014");
        this.logger = logger;
    }

    /// <summary>The clock of the cache (tests move it).</summary>
    protected virtual DateTime Now => DateTime.UtcNow;

    /// <summary>Sweeps run (tests).</summary>
    internal int Sweeps { get; private set; }

    /// <summary>Cached entries (tests).</summary>
    internal int CachedCount => cache.Count;

    public virtual async Task<ForgeData> GetForgeData(string playerId, string profile, Guid profileId = default)
    {
        var data = await Shared(playerId, profile, profileId);
        return new ForgeData { HotMLevel = data.HotMLevel, QuickForgeSpeed = data.QuickForgeSpeed };
    }

    /// <summary>
    /// The forge data when it is already known (cached, also a remembered failure as defaults), else null. Never waits:
    /// a miss starts the lookup in the background, so the next call after it landed finds it.
    /// </summary>
    public virtual ForgeData GetForgeDataIfCached(string playerId, string profile, Guid profileId = default)
    {
        var lookup = Shared(playerId, profile, profileId);
        var data = lookup.IsCompletedSuccessfully ? lookup.Result : lastGood.GetValueOrDefault(KeyOf(playerId, profile, profileId));
        return data == null ? null : new ForgeData { HotMLevel = data.HotMLevel, QuickForgeSpeed = data.QuickForgeSpeed };
    }

    /// <summary>
    /// The cached lookup, or a new one. The entry is inserted before the request starts (TryAdd/TryUpdate), so
    /// concurrent misses share one request, and the request only shortens its own entry after a failure.
    /// </summary>
    private Task<ForgeData> Shared(string playerId, string profile, Guid profileId)
    {
        var key = KeyOf(playerId, profile, profileId);
        while (true)
        {
            var now = Now;
            var hit = cache.GetValueOrDefault(key);
            if (hit != null && hit.ExpiresAt > now)
                return hit.Data.Task;
            var mine = new CachedLookup(now + CacheFor);
            var claimed = hit == null ? cache.TryAdd(key, mine) : cache.TryUpdate(key, mine, hit);
            if (!claimed)
                continue; // another caller inserted first: use its entry
            SweepIfDue(now);
            _ = Fill(key, mine, playerId, profile);
            return mine.Data.Task;
        }
    }

    private static string KeyOf(string playerId, string profile, Guid profileId)
        => profileId == Guid.Empty ? $"{playerId}/{profile}" : $"{playerId}/{profile}/{profileId:N}";

    private async Task Fill(string key, CachedLookup entry, string playerId, string profile)
    {
        var data = await LookupWithin(playerId, profile);
        if (data != null)
            lastGood[key] = data;
        else
        {
            cache.TryUpdate(key, entry.Until(Now + FailureCacheFor), entry);
            data = lastGood.GetValueOrDefault(key) ?? new ForgeData();
        }
        entry.Data.SetResult(data);
    }

    /// <summary>The forge data, or null when the lookup failed or took longer than <see cref="Timeout"/>.</summary>
    private async Task<ForgeData> LookupWithin(string playerId, string profile)
    {
        using var cts = new CancellationTokenSource(Timeout);
        try
        {
            return await Fetch(playerId, profile, cts.Token).WaitAsync(cts.Token);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "forge data lookup for {playerId} failed or took longer than {timeout}, using defaults", playerId, Timeout);
            return null;
        }
    }

    /// <summary>One request to the profile service; null when it did not answer with data.</summary>
    protected virtual async Task<ForgeData> Fetch(string playerId, string profile, CancellationToken ct)
    {
        var request = new RestRequest($"api/profile/{playerId}/{profile}/data/forge", Method.Get);
        var response = await profileClient.ExecuteAsync<ForgeData>(request, ct);
        return response.IsSuccessful ? response.Data : null;
    }

    /// <summary>Drops expired entries at most once per <see cref="SweepInterval"/>, never on every insert.</summary>
    private void SweepIfDue(DateTime now)
    {
        lock (sweepLock)
        {
            if (now < nextSweepAt)
                return;
            nextSweepAt = now + SweepInterval;
            Sweeps++;
        }
        foreach (var (key, entry) in cache)
            if (entry.ExpiresAt <= now)
                cache.TryRemove(new KeyValuePair<string, CachedLookup>(key, entry));
        foreach (var key in lastGood.Keys.Where(k => !cache.ContainsKey(k)))
            lastGood.TryRemove(key, out _);
    }

    /// <summary>Compared by reference, so <c>TryUpdate</c> only replaces the exact entry a lookup inserted.</summary>
    private sealed class CachedLookup
    {
        private CachedLookup(TaskCompletionSource<ForgeData> data, DateTime until)
        {
            Data = data;
            ExpiresAt = until;
        }

        public CachedLookup(DateTime until) : this(new TaskCompletionSource<ForgeData>(TaskCreationOptions.RunContinuationsAsynchronously), until)
        {
        }

        public TaskCompletionSource<ForgeData> Data { get; }
        public DateTime ExpiresAt { get; }

        /// <summary>The same pending lookup with another expiry.</summary>
        public CachedLookup Until(DateTime until) => new(Data, until);
    }

    public class ForgeData
    {
        public int HotMLevel { get; set; }
        public float QuickForgeSpeed { get; set; }
    }
}
