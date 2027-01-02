using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Tasks;

// TaskEstimate/TaskDropRate live in TaskEstimate.cs, since MethodTask.ComputeFromServerEstimate
// renders them and TaskParams.ServerEstimates is serialized to SkyModCommands via the generated
// PlayerState.Client - its shape must stay in sync with the OpenAPI schema.

/// <summary>
/// Produces the blended, stat aware, saturation adjusted coins per hour estimate
/// for every task and one player. This is the tier that replaces the mod side
/// in-process global averages.
/// </summary>
public class TaskEstimator
{
    private readonly TaskRegistry registry;
    private readonly TaskAggregateService aggregates;
    private readonly StatScoreService statScore;
    private readonly TaskActivityService activityService;
    private readonly CoinValueRegistry coinValues;
    private readonly CurrentMayorService mayorService;
    private readonly SkyblockEventClock eventClock;
    private readonly GatheringGearRates gearRates;
    private readonly ILogger<TaskEstimator> logger;

    // pseudo-count shrinkage strengths (in effective hours)
    private const double GlobalPseudoHours = 2;
    private const double BucketPseudoHours = 4;
    private const double GlobalHoursCap = 500;
    private const int MinContributors = 3;
    private const double SaturationFloor = 0.75;
    private const double PriceDriftClampLow = 0.25;
    private const double PriceDriftClampHigh = 4;
    // rare pool evidence gate (TaskRateOptions.FullValueRates only): counted in full from this many distinct players with
    // rare coins, with fewer scaled by their share of it
    internal const int RarePoolMinContributors = 3;
    // best spot candidacy: enough distinct players, enough decayed time, and a real share of the task's time
    internal const int BestZoneMinPlayers = 3;
    internal const double BestZoneMinSeconds = 20 * 60;
    internal const double BestZoneMinShare = 0.10;
    private static readonly TimeSpan OptionalReadTimeout = TimeSpan.FromSeconds(1);

    public TaskEstimator(TaskRegistry registry, TaskAggregateService aggregates, StatScoreService statScore,
        TaskActivityService activityService, CoinValueRegistry coinValues, ILogger<TaskEstimator> logger,
        CurrentMayorService mayorService = null, TimeProvider time = null, SkyblockEventClock eventClock = null,
        GatheringGearRates gearRates = null)
    {
        this.gearRates = gearRates;
        this.eventClock = eventClock ?? new SkyblockEventClock(mayorService, time);
        this.registry = registry;
        this.aggregates = aggregates;
        this.statScore = statScore;
        this.activityService = activityService;
        this.coinValues = coinValues;
        this.logger = logger;
        this.mayorService = mayorService;
    }

    /// <summary>
    /// Estimate coins per hour for every method task for this player. <paramref name="events"/> says which event bonuses
    /// count (see <see cref="EventBonuses"/>), by default those of the events running now.
    /// </summary>
    public Task<List<TaskEstimate>> EstimateAll(StateObject state, Dictionary<string, double> prices,
        CancellationToken cancellationToken = default, EventInclusion events = null)
        => EstimateAll(state, prices, events ?? EventInclusion.ActiveNow, null, cancellationToken);

    /// <summary>
    /// <see cref="EstimateAll(StateObject, Dictionary{string, double}, CancellationToken, EventInclusion)"/> at the event
    /// <paramref name="states"/> the caller already resolved (the community cache keys on them), or the current ones when null.
    /// </summary>
    private async Task<List<TaskEstimate>> EstimateAll(StateObject state, Dictionary<string, double> prices,
        EventInclusion events, EventStates states, CancellationToken cancellationToken)
    {
        using var span = TaskTelemetry.Source.StartActivity("task-estimate-all");
        var snapshot = aggregates.GetSnapshot();
        var zoneSnapshot = aggregates.GetZoneSnapshot();
        var coinValuesTask = RefreshCoinValues(cancellationToken);
        var countsTask = LoadOptional(activityService.GetCounts(), new(), "task activity counts", cancellationToken);
        var deltasTask = LoadOptional(activityService.GetChange20m(), new(), "task activity changes", cancellationToken);
        var playerStatsTask = LoadPlayerStats(state?.McInfo?.Uuid ?? Guid.Empty,
            aggregates.GetPlayerStats, OptionalReadTimeout, logger, cancellationToken);
        var mayorTask = LoadMayor(cancellationToken);
        await Task.WhenAll(coinValuesTask, countsTask, deltasTask, playerStatsTask, mayorTask);
        var counts = countsTask.Result;
        var deltas = deltasTask.Result;
        var playerStats = playerStatsTask.Result;
        var now = eventClock.Now;
        var selection = new EventSelection(states ?? EventStates.At(now, eventClock.ForTermAt(mayorTask.Result, now)), events);

        var results = new List<TaskEstimate>();
        // hidden accounting tasks (see MethodTask.Hidden) still classify/fold normally but must
        // never surface as a stat-aware estimate for a player to pick.
        foreach (var task in registry.PublicMethodTasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var taskName = GetTaskName(task);
                var estimate = await EstimateOne(task, taskName, state, prices, snapshot, counts, deltas,
                    playerStats.GetValueOrDefault(taskName), zoneSnapshot.GetValueOrDefault(taskName), selection);
                if (IsUnpublishedFormula(task, estimate))
                    continue;
                estimate.Lines = task.LinesOf(estimate, eventClock.ForTermAt(mayorTask.Result, now));
                results.Add(WithAvailability(estimate, task, now, mayorTask.Result));
            }
            catch (Exception e)
            {
                logger.LogError(e, "failed to estimate task {task}", task.Name);
            }
        }
        span?.SetTag("tasks", results.Count);
        return results;
    }

    /// <summary>A formula-only estimate of a task that opted out of publishing one (<see cref="MethodTask.PublishesFormulaOnly"/>).</summary>
    internal static bool IsUnpublishedFormula(MethodTask task, TaskEstimate estimate)
        => !task.PublishesFormulaOnly && estimate.Source == "formula";

    private static readonly TimeSpan CommunityCacheDuration = TimeSpan.FromSeconds(60);
    /// <summary>Cache time while the aggregate snapshot is not warmed up yet (formula-only result, retry soon).</summary>
    internal static readonly TimeSpan CommunityColdCacheDuration = TimeSpan.FromSeconds(5);
    private TimeSpan communityCacheDuration = CommunityCacheDuration;
    private readonly SemaphoreSlim communityLock = new(1, 1);

    /// <summary>One cached community result: the event states it was made at, when and for how long.</summary>
    private sealed record CommunityEntry(string StatesFingerprint, List<TaskEstimate> Estimates, DateTime CachedAt, TimeSpan Ttl);

    /// <summary>Per <see cref="EventInclusion.Fingerprint"/> (a handful of values, see <see cref="EventInclusion.Parse"/>).</summary>
    private readonly ConcurrentDictionary<string, CommunityEntry> communityCache = new();

    /// <summary>
    /// Community-only estimates for every public method task, best coins/hour first, with no player involved.
    /// Computed once per <see cref="CommunityCacheDuration"/> (only a few seconds while the aggregate snapshot is cold) and shared (~180 tasks are too many to recompute per
    /// request); callers must not mutate the returned list. A cached result is only served while the event states are the
    /// ones it was made at (<see cref="EventStates.Fingerprint"/>), so an event bonus is gone the moment its event ends,
    /// not a cache lifetime later. <paramref name="events"/> as for <see cref="EstimateAll(StateObject, Dictionary{string, double}, CancellationToken, EventInclusion)"/>.
    /// </summary>
    public async Task<List<TaskEstimate>> GetCommunityEstimates(Dictionary<string, double> prices,
        CancellationToken cancellationToken = default, EventInclusion events = null)
    {
        var inclusion = events ?? EventInclusion.ActiveNow;
        var states = await CurrentEventStates(cancellationToken);
        if (FreshCommunity(inclusion, states) is { } cached)
            return cached;
        await communityLock.WaitAsync(cancellationToken);
        try
        {
            if (FreshCommunity(inclusion, states) is { } again)
                return again;
            // the shared result must not depend on this caller's token: a slow compute would otherwise never be cached
            var warm = aggregates.IsSnapshotWarm;
            var estimates = await EstimateCommunity(prices, inclusion, states, CancellationToken.None);
            communityCacheDuration = warm ? CommunityCacheDuration : CommunityColdCacheDuration;
            communityCache[inclusion.Fingerprint] = new CommunityEntry(states.Fingerprint, estimates, DateTime.UtcNow, communityCacheDuration);
            return estimates;
        }
        finally
        {
            communityLock.Release();
        }
    }

    internal TimeSpan CommunityCacheTtl => communityCacheDuration;

    private List<TaskEstimate> FreshCommunity(EventInclusion inclusion, EventStates states)
        => communityCache.TryGetValue(inclusion.Fingerprint, out var entry) && entry.StatesFingerprint == states.Fingerprint
            && DateTime.UtcNow - entry.CachedAt < entry.Ttl ? entry.Estimates : null;

    /// <summary>Which events run now, from the mayor of the running term (see <see cref="SkyblockEventClock"/>).</summary>
    public async Task<EventStates> CurrentEventStates(CancellationToken cancellationToken = default)
    {
        var mayor = await LoadMayor(cancellationToken);
        var now = eventClock.Now;
        return EventStates.At(now, eventClock.ForTermAt(mayor, now));
    }

    /// <summary>
    /// The no-player path: <see cref="EstimateAll"/> with a null state. Without a state no stat factor resolves, so
    /// every task reports <see cref="StatScoreService.UnknownBucket"/> (3), the personal tier is skipped (no uuid,
    /// no personal rows) and the rate, tracked hours and drops come from the global (all buckets) aggregate blended
    /// with the formula, as for any player of unknown stats. Bucket 3 itself is not used: few players have unknown
    /// stats, so it held a few hours of unrepresentative data that the community rate was then shrunk toward. The
    /// saturation penalty still
    /// applies (it counts all current doers, since nobody is excluded). The trace id is cleared, it belongs
    /// to the computing request and the result is shared between callers.
    /// </summary>
    internal Task<List<TaskEstimate>> EstimateCommunity(Dictionary<string, double> prices, CancellationToken cancellationToken)
        => EstimateCommunity(prices, EventInclusion.ActiveNow, null, cancellationToken);

    private async Task<List<TaskEstimate>> EstimateCommunity(Dictionary<string, double> prices, EventInclusion events,
        EventStates states, CancellationToken cancellationToken)
    {
        var estimates = await EstimateAll(null, prices, events, states, cancellationToken);
        foreach (var estimate in estimates)
            estimate.TraceId = null;
        return estimates.OrderByDescending(e => e.CoinsPerHour).ToList();
    }

    internal static string GetTaskName(MethodTask task) => task.GetDetectionSignature().MethodName;

    /// <summary>The current mayor for event gated tasks, null (= unknown, the tasks stay available) without the mayor service or when it fails.</summary>
    private Task<MayorSnapshot> LoadMayor(CancellationToken cancellationToken) => mayorService == null
        ? Task.FromResult<MayorSnapshot>(null)
        : LoadOptional(mayorService.GetCurrentMayorSnapshot(), null, "current mayor", cancellationToken);

    /// <summary>Sets the availability fields from the task's <see cref="MethodTask.RequiredEvent"/>.</summary>
    internal static TaskEstimate WithAvailability(TaskEstimate estimate, MethodTask task, DateTime utcNow, MayorSnapshot mayor)
    {
        var availability = task.AvailabilityAt(utcNow, mayor);
        estimate.RequiredEvent = task.RequiredEvent?.Name;
        estimate.Available = availability.Available;
        estimate.AvailabilityNote = availability.Note;
        estimate.NextAvailableAt = availability.NextAvailableAt;
        return estimate;
    }

    private async Task RefreshCoinValues(CancellationToken cancellationToken)
    {
        try
        {
            await coinValues.EnsureFresh().WaitAsync(OptionalReadTimeout, cancellationToken);
        }
        catch (TimeoutException e)
        {
            logger.LogWarning(e, "resource coin values timed out; using cached values");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "resource coin values unavailable; using cached values");
        }
    }

    private async Task<T> LoadOptional<T>(Task<T> operation, T fallback, string name,
        CancellationToken cancellationToken)
    {
        try
        {
            return await operation.WaitAsync(OptionalReadTimeout, cancellationToken);
        }
        catch (TimeoutException e)
        {
            logger.LogWarning(e, "{name} timed out; using fallback", name);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "{name} unavailable; using fallback", name);
        }
        return fallback;
    }

    internal static async Task<Dictionary<string, TaskPlayerStatRow>> LoadPlayerStats(Guid playerUuid,
        Func<string, Task<List<TaskPlayerStatRow>>> load, TimeSpan timeout, ILogger logger,
        CancellationToken cancellationToken = default)
    {
        if (playerUuid == Guid.Empty)
            return new Dictionary<string, TaskPlayerStatRow>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var rows = await load(playerUuid.ToString("N")).WaitAsync(timeout, cancellationToken);
            return rows.GroupBy(s => RetiredTasks.Current(s.TaskName), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.MaxBy(s => s.CumulativeMinutes * Decay(s)), StringComparer.OrdinalIgnoreCase);
        }
        catch (TimeoutException e)
        {
            logger.LogWarning(e, "personal task stats timed out for {player}; using community estimates", playerUuid);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "personal task stats unavailable for {player}; using community estimates", playerUuid);
        }
        return new Dictionary<string, TaskPlayerStatRow>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>How much of a player's row still counts: half of it every 7 days since its last fold.</summary>
    private static double Decay(TaskPlayerStatRow row) => Math.Pow(0.5, (DateTime.UtcNow - row.LastFold).TotalDays / 7);

    private async Task<TaskEstimate> EstimateOne(MethodTask task, string name, StateObject state,
        Dictionary<string, double> prices, Dictionary<(string, byte), BucketAggregate> snapshot,
        Dictionary<string, int> counts, Dictionary<string, int> deltas, TaskPlayerStatRow personal,
        Dictionary<string, ZoneAggregate> zones, EventSelection selection)
    {
        using var span = TaskTelemetry.Source.StartActivity("task-estimate");
        var signature = task.GetDetectionSignature();
        span?.SetTag("task", name);

        var factors = task.StatFactors;
        var bucket = await statScore.GetBucket(factors, state);
        var mB = BucketPriorMultiplier(task, bucket);

        // tier 3: formula
        var rFormula = FormulaRate(task, prices);

        // tier 2a: global (all buckets merged) with min-contributor gating
        var globalAgg = MergeBuckets(snapshot, name);
        var globalContributors = globalAgg?.Contributors.Count ?? 0;
        double hG = 0, rG = 0, globalHours = 0;
        if (globalAgg != null && globalContributors >= MinContributors)
        {
            globalHours = globalAgg.WSeconds / 3600.0;
            hG = Math.Min(globalHours, GlobalHoursCap);
            rG = RateFromAggregate(task, globalAgg, prices);
        }
        // a task that does not publish its formula alone (MethodTask.PublishesFormulaOnly) gets no formula prior either
        var formulaInformative = HasPricedFormulaDrop(task, prices) && task.PublishesFormulaOnly;
        var rGlobalStar = ShrinkTowardFormula(hG, rG, rFormula, formulaInformative);

        // tier 2b: stat bucket, shrunk toward the stat-adjusted global. Unknown stats (no player, or a player whose
        // stats did not resolve) would land in the sparse "unknown" bucket, so they use the global tier as is.
        var useGlobal = bucket == StatScoreService.UnknownBucket;
        var bucketAgg = useGlobal ? null : snapshot.GetValueOrDefault((name, bucket));
        double hB = 0, rB = 0;
        if (bucketAgg != null && bucketAgg.Contributors.Count >= MinContributors)
        {
            hB = bucketAgg.WSeconds / 3600.0;
            rB = RateFromAggregate(task, bucketAgg, prices);
        }
        var rBucketStar = useGlobal ? rGlobalStar
            : (hB * rB + BucketPseudoHours * mB * rGlobalStar) / (hB + BucketPseudoHours);

        // gathering: the rate of players with similar gear (at typical gear while the gear is unknown) instead of the bucket's.
        // The gear rate is in fold time prices, so it follows the price drift of the recently tracked items (older moves stay in it)
        var gearRate = hG > 0 ? gearRates?.For(name, state, eventClock.Now) : null;
        var rGear = gearRate?.CoinsPerHour * RateParts(task, globalAgg, prices).DriftScale;
        var rSimilar = rGear ?? rBucketStar;

        // tier 1: personal, blended by the confidence ramp
        double personalMinutes = 0, rPersonal = 0;
        if (personal != null && TaskDataResets.IsBeforeReset(name, personal.LastFold))
            personal = null; // folded before the task's data reset
        if (personal != null)
        {
            var decay = Decay(personal);
            personalMinutes = personal.CumulativeMinutes * decay;
            rPersonal = RateFromPlayerStat(task, personal, prices, decay);
        }
        var p = TaskPeriodFolder.Ramp(personalMinutes);

        // saturation penalty, excluding the player themselves
        var doers = counts.GetValueOrDefault(name);
        var others = Math.Max(0, doers - (state?.ExtractedInfo?.CurrentTask == name ? 1 : 0));
        var saturation = Math.Max(Math.Pow(0.99, others), SaturationFloor);

        // event drops are kept apart from the rates above; the selected events' bonuses are added on top
        var events = EventBonuses.For(task, bucketAgg, globalAgg, prices, selection, saturation);
        var regular = p * rPersonal + (1 - p) * rSimilar;
        var estimate = regular + events.IncludedRate;
        var displayed = estimate * saturation;

        var source = p > 0.5 ? "personal"
            : gearRate?.OwnGear ?? hB > 0 ? "stat_bucket"
            : hG > 0 ? "global"
            : "formula";

        span?.SetTag("bucket", bucket);
        span?.SetTag("r_personal", rPersonal);
        span?.SetTag("r_bucket", rBucketStar);
        span?.SetTag("r_gear", rGear);
        span?.SetTag("r_global", rGlobalStar);
        span?.SetTag("r_formula", rFormula);
        span?.SetTag("h_bucket", hB);
        span?.SetTag("m_bucket", mB);
        span?.SetTag("ramp", p);
        span?.SetTag("contributors", globalContributors);
        span?.SetTag("doers", doers);
        span?.SetTag("saturation", saturation);
        span?.SetTag("source", source);
        span?.SetTag("event_bonus", events.IncludedRate);

        // a gear rate has no drops of its own: those of all players, scaled to the rate shown
        var dropScale = rGear != null && rG > 0 && regular > 0 ? regular / rG : 1;
        var dropAgg = PublishableAggregate(useGlobal || rGear != null ? globalAgg : bucketAgg);
        var showsPersonal = p > 0.5 && personal != null;
        var (dropCounts, dropSeconds) = DropSource(showsPersonal, personal, dropAgg);
        var trackedDrops = WithRareDrops(BuildDrops(task, dropCounts, dropSeconds, prices),
            showsPersonal ? null : BuildRareDrops(task, dropAgg, prices));
        var costRows = BuildCostRows(task, dropCounts, dropSeconds, prices);
        if (!showsPersonal)
        {
            ScaleRates(trackedDrops, dropScale);
            ScaleRates(costRows, dropScale);
        }

        var topPlayers = TopPlayersFigure(source, TopPlayersSpread(snapshot, name),
            (rGlobalStar + events.IncludedRate) * saturation, displayed);
        span?.SetTag("top_players", topPlayers.CoinsPerHour);

        var bestZones = RankBestZones(zones);
        var bestZone = bestZones.FirstOrDefault();
        var steps = task.StepsForTest;
        if (bestZones.Count > 0)
            steps = WithBestSpotStep(steps, bestZones);
        steps = TaskStepTexts.WithTopDrops(steps,
            trackedDrops.Select(d => (d.ItemTag, d.RatePerHour, d.ContributionPerHour)), task.DeclaresDrop);

        var estimateResult = new TaskEstimate
        {
            TaskName = name,
            Category = signature.Category,
            Description = task.Description,
            Type = task.TaskTypeForTest,
            Source = source,
            StatBucket = bucket,
            CoinsPerHour = displayed,
            RawCoinsPerHour = estimate,
            PersonalTrackedMinutes = personalMinutes,
            // the hours behind the rate shown: all of them, the 500 h cap only limits the global tier's pull against the formula
            CommunityTrackedHours = hB > 0 ? hB : globalHours,
            TopPlayersCoinsPerHour = topPlayers.CoinsPerHour,
            TopPlayersSampleSize = topPlayers.SampleSize,
            Contributors = globalContributors,
            CurrentDoers = doers,
            DoersChange20m = deltas.GetValueOrDefault(name),
            Drops =
            [
                .. WithRareDrops(trackedDrops, events.Drops),
                .. costRows
            ],
            Requirements = task.AllRequirements.Select(TaskRequirementInfo.From).ToList(),
            TraceId = span?.TraceId.ToString() ?? System.Diagnostics.Activity.Current?.TraceId.ToString(),
            WikiUrl = task.WikiUrlForTest,
            Where = task.WhereForTest,
            Island = task.IslandForTest,
            WhereWikiUrl = task.WhereWikiUrlForTest,
            Warp = task.EffectiveWarpCommandForTest,
            Steps = steps,
            BestZones = bestZones.Select(z => new BestZoneEntry { Zone = z.Zone, CoinsPerHour = z.CoinsPerHour, Players = z.Players }).ToList(),
            BestZone = bestZone?.Zone,
            BestZoneCoinsPerHour = bestZone?.CoinsPerHour ?? 0,
            BestZonePlayers = bestZone?.Players ?? 0,
            EventBonuses = events.Bonuses,
            EventBonusCoinsPerHour = events.IncludedRate * saturation,
            RunsPerHour = CounterRate(task.RunCounterTagForEstimate, dropCounts, dropSeconds, MinCountedRuns),
            PaidChestsPerHour = CounterRate(task.PaidChestCounterTagForEstimate, dropCounts, dropSeconds, 0)
        };
        return WithSellAnalysis(task.NormalizeEstimate(estimateResult), saturation, prices);
    }

    private static void ScaleRates(List<TaskDropRate> drops, double scale)
    {
        foreach (var drop in drops)
        {
            drop.RatePerHour *= scale;
            drop.ContributionPerHour *= scale;
        }
    }

    /// <summary>Decayed runs a run counter needs before <see cref="TaskEstimate.RunsPerHour"/> is published.</summary>
    internal const double MinCountedRuns = 5;

    /// <summary>
    /// Per hour rate of a counter pseudo tag in <paramref name="counts"/> over <paramref name="seconds"/>, by magnitude (a
    /// paid chest counter is negative). Null without a tag, without hours, or with fewer than <paramref name="minCount"/>
    /// (and at least one) counted.
    /// </summary>
    internal static double? CounterRate(string tag, Dictionary<string, double> counts, double seconds, double minCount)
    {
        if (tag == null || counts == null || seconds <= 0 || !counts.TryGetValue(tag, out var count))
            return null;
        var magnitude = Math.Abs(count);
        if (magnitude <= 0 || magnitude < minCount)
            return null;
        return magnitude / (seconds / 3600.0);
    }

    /// <summary>Adds the instant-sell rate and the sell time of the published drops (<see cref="TaskSellAnalysis"/>).</summary>
    internal static TaskEstimate WithSellAnalysis(TaskEstimate estimate, double saturation, Dictionary<string, double> prices)
    {
        var analysis = TaskSellAnalysis.For(estimate.Drops, estimate.CoinsPerHour, saturation, BazaarMarkets.Of(prices));
        estimate.InstaSellCoinsPerHour = analysis.InstaSellCoinsPerHour;
        estimate.SellTime = analysis.SellTime;
        estimate.MarketNote = analysis.Note;
        return estimate;
    }

    /// <summary>
    /// The "top players" figure (<see cref="TopPlayersRate"/>) for an estimate from community data: the community rate
    /// <paramref name="communityRate"/> (the global tier after saturation, what the community estimates show) plus the offset
    /// of the top players' rate over the pooled rate of the global aggregate's per player rates. None for a formula or personal headline, the figure is
    /// community data only and never changes the headline. Published only above <paramref name="headline"/>.
    /// </summary>
    internal static TopPlayersRate.Figure TopPlayersFigure(string source, TopPlayersRate.Spread spread, double communityRate,
        double headline)
    {
        if (source is not ("global" or "stat_bucket"))
            return TopPlayersRate.Figure.None;
        return TopPlayersRate.FigureOf(spread, communityRate, headline);
    }

    /// <summary>The spreads of one snapshot per task, null for a task without enough players.</summary>
    private sealed record SpreadCache(object Snapshot, ConcurrentDictionary<string, TopPlayersRate.Spread> Spreads);
    private SpreadCache spreadCache = new(null, new());

    /// <summary>
    /// The spread of the task's per player rates over all stat buckets (<see cref="TopPlayersRate.SpreadOf"/>), computed
    /// once per snapshot: estimates run per request for every task, the snapshot only changes once a minute.
    /// </summary>
    private TopPlayersRate.Spread TopPlayersSpread(Dictionary<(string, byte), BucketAggregate> snapshot, string task)
    {
        var cache = spreadCache;
        if (!ReferenceEquals(cache.Snapshot, snapshot))
            spreadCache = cache = new SpreadCache(snapshot, new());
        return cache.Spreads.GetOrAdd(task, t => TopPlayersRate.SpreadOf(TopPlayersRate.MergedPlayers(snapshot, t)));
    }

    internal record BestZoneResult(string Zone, double CoinsPerHour, int Players);

    internal const int BestZoneMaxShown = 3;

    /// <summary>
    /// The zones with at least <see cref="BestZoneMinPlayers"/> distinct players, <see cref="BestZoneMinSeconds"/> of
    /// decayed time and <see cref="BestZoneMinShare"/> of the task's total tracked zone time and a positive rate,
    /// best coins/hour first, at most <see cref="BestZoneMaxShown"/>. Empty when none qualifies.
    /// </summary>
    internal static List<BestZoneResult> RankBestZones(Dictionary<string, ZoneAggregate> zones)
    {
        var result = new List<BestZoneResult>();
        if (zones == null || zones.Count == 0)
            return result;
        var total = zones.Values.Sum(z => z.WSeconds);
        if (total <= 0)
            return result;
        foreach (var z in zones.Values)
        {
            if (z.Contributors.Count < BestZoneMinPlayers || z.WSeconds < BestZoneMinSeconds
                || z.WSeconds / total < BestZoneMinShare)
                continue;
            var rate = z.Value / (z.WSeconds / 3600.0);
            if (rate > 0)
                result.Add(new BestZoneResult(z.Zone, rate, z.Contributors.Count));
        }
        return result.OrderByDescending(r => r.CoinsPerHour).ThenBy(r => r.Zone, StringComparer.Ordinal).Take(BestZoneMaxShown).ToList();
    }

    /// <summary>The single best zone, null when none qualifies.</summary>
    internal static BestZoneResult PickBestZone(Dictionary<string, ZoneAggregate> zones) => RankBestZones(zones).FirstOrDefault();

    /// <summary>
    /// Copy of <paramref name="steps"/> with the best spot hint inserted before the closing "Check /cofl task again"
    /// step (appended when there is none) and everything renumbered. The task's own step objects are not touched.
    /// Names the spot and its player count only: the zone rate is a raw value over hours, without costs or shrinkage,
    /// a median 1.8x (up to 48x) the headline, so it is not shown next to it.
    /// </summary>
    internal static List<TaskStep> WithBestSpotStep(List<TaskStep> steps, IReadOnlyList<BestZoneResult> zones)
    {
        string Spot(BestZoneResult z) => $"{z.Zone} ({z.Players} players)";
        var text = zones.Count == 1
            ? $"Best spot seen: {Spot(zones[0])}."
            : $"Best spots seen: {string.Join(", ", zones.Select(Spot))}.";
        var result = TaskStepTexts.Copy(steps);
        var closing = result.FindLastIndex(s => s.Text != null && s.Text.StartsWith("Check /cofl task again", StringComparison.Ordinal));
        result.Insert(closing >= 0 ? closing : result.Count, new TaskStep { Text = text });
        for (var i = 0; i < result.Count; i++)
            result[i].Number = i + 1;
        return result;
    }

    /// <summary>
    /// The aggregate when enough players contributed to publish its drops, like the rate itself; null otherwise, so a
    /// player's own drops are never shown to others (the drop list then falls back to the formula drops).
    /// </summary>
    internal static BucketAggregate PublishableAggregate(BucketAggregate agg)
        => agg != null && agg.Contributors.Count >= MinContributors ? agg : null;

    /// <summary>Counts and the hours basis they belong to: personal counts use the personal row's seconds.</summary>
    internal static (Dictionary<string, double> counts, double wSeconds) DropSource(bool usePersonal, TaskPlayerStatRow personal, BucketAggregate bucketAgg)
        => usePersonal && personal != null
            ? (PlayerStatCounts(personal), personal.WSeconds)
            : (bucketAgg?.ItemCounts, bucketAgg?.WSeconds ?? personal?.WSeconds ?? 0);

    private static Dictionary<string, double> PlayerStatCounts(TaskPlayerStatRow row) => row.ItemCounts ?? new();

    internal static double FormulaRate(MethodTask task, Dictionary<string, double> prices)
    {
        double total = 0;
        var dropRates = new Dictionary<string, double>();
        foreach (var drop in task.FormulaDropsAt(prices))
        {
            var price = prices?.GetValueOrDefault(drop.ItemTag) ?? 0;
            if (price > 0)
                total += drop.RatePerHour * price;
            // rates, not counts, but ScaledFormulaCost below is called with hours = 1 so its own
            // "count / hours" math reduces back to these same per-hour rates.
            dropRates[drop.ItemTag] = dropRates.GetValueOrDefault(drop.ItemTag) + drop.RatePerHour;
        }
        // Net out ingredient costs (e.g. the 16 fine gems per Gemstone Mixture) - otherwise the
        // formula baseline (used as the cold-start prior even once community data exists) counts
        // the full output price and silently drops what the recipe consumes to make it.
        var cost = task.ScaledFormulaCost(dropRates, 1.0, tag => prices?.GetValueOrDefault(tag) ?? 0);
        return total - cost;
    }

    /// <summary>
    /// The global rate <paramref name="rG"/> over <paramref name="hG"/> hours shrunk toward the formula rate by
    /// <see cref="PriorHours"/> pseudo-hours; the formula rate alone when neither has any weight.
    /// </summary>
    internal static double ShrinkTowardFormula(double hG, double rG, double rF, bool informative)
    {
        var weight = ScheduledChanges.IsOn(ScheduledChanges.FormulaPriorAgreementFrom)
            ? PriorHours(hG, rG, rF, informative)
            : GlobalPseudoHours; // before the start: the fixed weight, whatever the data or formula say
        return hG + weight > 0 ? (hG * rG + weight * rF) / (hG + weight) : rF;
    }

    /// <summary>
    /// Pseudo-hours the formula rate <paramref name="rF"/> weighs against the global rate <paramref name="rG"/>. A fixed
    /// <see cref="GlobalPseudoHours"/> pulled thin tasks toward 0 when the formula has no priced drop or a stale seed
    /// (Lapis Zombie, Spring Critters; Ruby at 600 Rough for 2.5 coins) and toward a high seed elsewhere. Continuous in
    /// both rates, the larger of:
    /// <list type="bullet">
    /// <item>agreement: <see cref="GlobalPseudoHours"/> at rF = rG, falling with |ln(rF/rG)| to 0 at a 4x ratio, for rates
    /// of the same sign (two losses agree too);</item>
    /// <item>a fade that gives any formula the full weight without data and none after <see cref="GlobalPseudoHours"/> hours.</item>
    /// </list>
    /// 0 when no formula drop has a price: the formula rate then only holds its costs.
    /// </summary>
    internal static double PriorHours(double hG, double rG, double rF, bool informative)
    {
        if (!informative)
            return 0;
        var fade = GlobalPseudoHours * Math.Max(0, 1 - hG / GlobalPseudoHours);
        return Math.Max(fade, AgreementHours(rG, rF));
    }

    /// <summary>Ratio between the rates at which an agreeing formula has lost all its weight.</summary>
    private const double FormulaDisagreementRatio = 4;

    private static double AgreementHours(double rG, double rF)
    {
        if (rG == 0 || rF == 0 || Math.Sign(rG) != Math.Sign(rF))
            return 0;
        var distance = Math.Abs(Math.Log(rF / rG)) / Math.Log(FormulaDisagreementRatio);
        return GlobalPseudoHours * Math.Max(0, 1 - distance);
    }

    /// <summary>Whether any <see cref="MethodTask.FormulaDrops"/> entry has a rate and a price, i.e. the formula rate means something.</summary>
    internal static bool HasPricedFormulaDrop(MethodTask task, Dictionary<string, double> prices)
        => prices != null && task.FormulaDropsAt(prices).Any(d => d.RatePerHour > 0 && prices.GetValueOrDefault(d.ItemTag) > 0);

    /// <summary>
    /// Effects-seeded prior multiplier for a bucket: M(E) = product(1 + (m_j-1)*E),
    /// normalized across bucket midpoints so the three buckets differ even with no data.
    /// </summary>
    private double BucketPriorMultiplier(MethodTask task, byte bucket)
    {
        if (bucket == StatScoreService.UnknownBucket)
            return 1.0;
        var multipliers = task.EffectMultipliersForEstimate;
        if (multipliers.Count == 0)
            return 1.0;
        double[] midpoints = { 1.0 / 6, 0.5, 5.0 / 6 };
        double M(double e) => multipliers.Aggregate(1.0, (acc, m) => acc * (1 + (m - 1) * e));
        var values = midpoints.Select(M).ToArray();
        var mean = values.Average();
        if (mean <= 0)
            return 1.0;
        return values[bucket] / mean;
    }

    /// <summary>All stat buckets of one task merged into one aggregate, null when the task has none.</summary>
    internal static BucketAggregate MergeBuckets(Dictionary<(string, byte), BucketAggregate> snapshot, string task)
    {
        BucketAggregate merged = null;
        for (byte b = 0; b < StatScoreService.BucketCount; b++)
        {
            if (!snapshot.TryGetValue((task, b), out var agg))
                continue;
            merged ??= new BucketAggregate { TaskName = task, Bucket = 255 };
            merged.WSeconds += agg.WSeconds;
            merged.ResidualCoins += agg.ResidualCoins;
            merged.RareCoins += agg.RareCoins;
            merged.WPeriods += agg.WPeriods;
            merged.RefItemValue += agg.RefItemValue;
            merged.ItemRefValue += agg.ItemRefValue;
            merged.LegacyRefValue |= agg.LegacyRefValue;
            foreach (var (tag, count) in agg.ItemCounts)
                merged.ItemCounts[tag] = merged.ItemCounts.GetValueOrDefault(tag) + count;
            merged.Contributors.UnionWith(agg.Contributors);
            merged.RareContributors.UnionWith(agg.RareContributors);
            RareRepricing.AddStored(RareTags.Of(merged), RareTags.Of(agg), 1);
            UndeclaredPool.Merge(merged, agg);
            EventPool.Merge(merged, agg);
        }
        return merged;
    }

    /// <summary>
    /// Rate from an aggregate: items re-priced live, ingredient cost netted for recipe tasks
    /// (e.g. Sludge Mining (Gem Mixture) consuming Fine gems via <see
    /// cref="MethodTask.FormulaCosts"/>/<see cref="MethodTask.ScaledFormulaCost"/>), coin pools
    /// scaled for price drift. Netting the cost here - rather than only in <see cref="FormulaRate"/>
    /// - is what makes the community/stat-bucket tiers net too: <see
    /// cref="TaskPeriodFolder.FoldDerivedTasks"/> stores this task's real, gross converted item
    /// counts (<see cref="BucketAggregate.ItemCounts"/>) plus a like-for-like GROSS <see
    /// cref="BucketAggregate.RefItemValue"/> drift reference, never a netted pool, so this is the
    /// only place community/stat-bucket data ever gets charged for the ingredients it consumed.
    /// </summary>
    internal static double RateFromAggregate(MethodTask task, BucketAggregate agg, Dictionary<string, double> prices)
        => RateParts(task, agg, prices).Rate;

    /// <summary>
    /// The components <see cref="RateFromAggregate"/> sums, exposed for the read-only aggregate endpoint.
    /// <see cref="ScaledRareCoins"/> is the rare pool as the rate counts it (promoted undeclared tags included, see
    /// <see cref="BucketAggregate.EffectiveRareCoins"/>, see <see cref="RarePoolCoins"/>); the rate counts it times
    /// <see cref="RareEvidenceScale"/>.
    /// </summary>
    internal record AggregateRateParts(double Rate, double LiveItemValue, double FormulaCost, double DriftScale,
        double ScaledResidualCoins, double ScaledRareCoins, double RareEvidenceScale = 1);

    internal static AggregateRateParts RateParts(MethodTask task, BucketAggregate agg, Dictionary<string, double> prices)
    {
        if (agg == null || agg.WSeconds <= 0)
            return new AggregateRateParts(0, 0, 0, 1, 0, 0);
        var hours = agg.WSeconds / 3600.0;
        var owned = OwnedCounts(task, agg.ItemCounts);
        var liveItemValue = LiveValue(owned, prices);
        var cost = task?.ScaledFormulaCost(owned, hours, tag => UnitValue(tag, prices)) ?? 0;
        // drift compares all stored counts with their fold time reference, which holds the foreign loot too
        var driftScale = DriftScale(MarketValue(agg.ItemCounts, prices), agg.RefItemValue, agg.ItemRefValue, agg.LegacyRefValue);
        var residual = agg.ResidualCoins * driftScale;
        var rare = RarePoolCoins(agg, prices, driftScale, task);
        var evidence = RareEvidenceScale(agg.EffectiveRareContributors().Count);
        var rate = (liveItemValue - cost + residual + rare * evidence) / hours;
        return new AggregateRateParts(rate, liveItemValue, cost, driftScale, residual, rare, evidence);
    }

    /// <summary>
    /// The aggregate's rare pool as its rate counts it, before <see cref="RareEvidenceScale"/>. With
    /// <see cref="TaskRateOptions.FullValueRates"/> off the fold time coins times <paramref name="driftScale"/>, as before
    /// (the drift floor damps the pool there in place of the evidence gate). On, every counted rare tag at its live price
    /// (<see cref="RareRepricing"/>) and the rest (untraced legacy coins, promoted undeclared tags) at face value, never
    /// scaled by the price drift of the common items: one wrong common price on one pod scaled the whole pool.
    /// </summary>
    internal static double RarePoolCoins(BucketAggregate agg, Dictionary<string, double> prices, double driftScale,
        MethodTask task = null)
    {
        var tags = OwnedRareTags(task, RareTags.Of(agg));
        var foreignFace = ForeignCoins(task, agg.RareItemCoins) + ForeignCoins(task, agg.PromotedUndeclaredItemCoins);
        if (!TaskRateOptions.FullValueRates)
            return (agg.EffectiveRareCoins - foreignFace) * driftScale;
        return agg.EffectiveRareCoins - foreignFace + RareRepricing.LiveAdjustment(tags, tag => UnitValue(tag, prices));
    }

    /// <summary>The rare tags without loot claimed elsewhere, like <see cref="OwnedCounts"/> for the common counts.</summary>
    private static RareTags OwnedRareTags(MethodTask task, RareTags tags)
    {
        if (task == null)
            return tags;
        return new RareTags(OwnedTags(task, tags.Coins), OwnedTags(task, tags.Counts), OwnedTags(task, tags.CountedCoins));
    }

    private static Dictionary<string, double> OwnedTags(MethodTask task, Dictionary<string, double> byTag)
        => byTag == null || task == null ? byTag
            : new Dictionary<string, double>(byTag.Where(e => !TaskPeriodFolder.IsForeignClaimLoot(e.Key, task)), byTag.Comparer);

    private static double ForeignCoins(MethodTask task, Dictionary<string, double> byTag)
        => task == null || byTag == null ? 0
            : byTag.Where(e => TaskPeriodFolder.IsForeignClaimLoot(e.Key, task)).Sum(e => e.Value);

    /// <summary><see cref="RarePoolCoins"/> per tag, the promoted undeclared tags (coins only) at face value.</summary>
    internal static Dictionary<string, double> RarePoolItemCoins(BucketAggregate agg, Dictionary<string, double> prices,
        double driftScale, MethodTask task = null)
    {
        if (!TaskRateOptions.FullValueRates)
            return OwnedTags(task, agg.EffectiveRareItemCoins()).ToDictionary(e => e.Key, e => e.Value * driftScale);
        var result = RareRepricing.LiveItemCoins(OwnedRareTags(task, RareTags.Of(agg)), tag => UnitValue(tag, prices));
        TaskAggregateService.AddInto(result, OwnedTags(task, agg.PromotedUndeclaredItemCoins));
        return result;
    }

    /// <summary>
    /// Share of an aggregate's rare pool its rate counts. With <see cref="TaskRateOptions.FullValueRates"/> off always 1:
    /// there the price drift floor already damps the pool. On, the pool counts in full once
    /// <see cref="RarePoolMinContributors"/> distinct players found rare drops, however few hours they played (a well
    /// attended short task such as a Kuudra tier keeps its rare drops); with fewer it counts n / 3, so one player's
    /// single outlier adds a third of its value. Not a per player cap: every drop stays in the pool, the gate only asks
    /// for evidence that the rate is not one player's luck. Rows written before rare players were stored add none, so
    /// the switch is flipped only once every row of the 8 day window carries them.
    /// </summary>
    internal static double RareEvidenceScale(int rareContributors)
    {
        if (!TaskRateOptions.FullValueRates)
            return 1;
        return Math.Min(1.0, (double)rareContributors / RarePoolMinContributors);
    }

    /// <summary>
    /// Personal-stat mirror of <see cref="RateFromAggregate"/>: same live re-pricing, ingredient
    /// cost netting and price-drift scaling, applied to one player's decayed row instead of a
    /// shared bucket aggregate. Item counts are decayed the same as their coin value so the cost -
    /// computed from those same decayed counts - is discounted by the identical staleness factor.
    /// The rare pool follows <see cref="RarePoolCoins"/>: drift scaled with the flag off, live priced per tag with it on.
    /// </summary>
    internal static double RateFromPlayerStat(MethodTask task, TaskPlayerStatRow row, Dictionary<string, double> prices,
        double decay)
    {
        var wSeconds = row.WSeconds * decay;
        if (wSeconds <= 0)
            return 0;
        var hours = wSeconds / 3600.0;
        var decayedCounts = (row.ItemCounts ?? new()).ToDictionary(e => e.Key, e => e.Value * decay);
        var owned = OwnedCounts(task, decayedCounts);
        var liveItemValue = LiveValue(owned, prices);
        var cost = task?.ScaledFormulaCost(owned, hours, tag => UnitValue(tag, prices)) ?? 0;
        var legacy = TaskAggregateService.IsLegacyRef(row.ItemCounts, row.ItemRefValues);
        var itemRefValue = (row.ItemRefValues?.Values.Sum() ?? 0) * decay;
        var driftScale = DriftScale(MarketValue(decayedCounts, prices), row.RefItemValue * decay, itemRefValue, legacy);
        var pools = (row.ResidualCoins * driftScale + PlayerRareCoins(row, prices, driftScale)) * decay;
        return (liveItemValue - cost + pools) / hours;
    }

    /// <summary>
    /// The undecayed rare pool of a player row as <see cref="RarePoolCoins"/> counts it, never below 0. Coins and counts
    /// decay alike, so the live price ratio of the decayed row is that of the stored one. The tags are bounded by the
    /// row's pool (<see cref="RareRepricing.BoundedBy"/>): older code decays the pool but not the tags.
    /// </summary>
    internal static double PlayerRareCoins(TaskPlayerStatRow row, Dictionary<string, double> prices, double driftScale)
    {
        if (!TaskRateOptions.FullValueRates)
            return row.RareCoins * driftScale;
        var tags = RareRepricing.BoundedBy(RareTags.Of(row), row.RareCoins);
        return Math.Max(0, row.RareCoins + RareRepricing.LiveAdjustment(tags, tag => UnitValue(tag, prices)));
    }

    /// <summary>
    /// Price drift of the stored counts, scaling the rare and residual pools: their live market value over a fold
    /// time reference, clamped. With <see cref="TaskRateOptions.FullValueRates"/> off the reference is the whole
    /// fold time value (<see cref="BucketAggregate.RefItemValue"/>, rare drops included, so the floor usually
    /// applies). On, it is the market value of exactly the stored counts, and legacy data gets no drift.
    /// </summary>
    internal static double DriftScale(double liveMarketValue, double refItemValue, double itemRefValue, bool legacyRef)
    {
        if (!TaskRateOptions.FullValueRates)
            return ClampedRatio(liveMarketValue, refItemValue);
        return legacyRef ? 1 : ClampedRatio(liveMarketValue, itemRefValue);
    }

    private static double ClampedRatio(double live, double reference)
        => reference > 0 && live > 0 ? Math.Clamp(live / reference, PriceDriftClampLow, PriceDriftClampHigh) : 1;

    /// <summary>Market price of a tag, 0 for tags without one (costs, powder). Drift only ever looks at these.</summary>
    internal static double LivePrice(string tag, Dictionary<string, double> prices) => prices?.GetValueOrDefault(tag) ?? 0;

    /// <summary>
    /// Coin value of one unit when a rate is read, in <see cref="CoinValueRegistry.Value"/>'s order: a pseudo tag
    /// (chest cost), copper or an override (powder) first, then the market price. Cost tags count only with
    /// <see cref="TaskRateOptions.FullValueRates"/>, before that they stay at their (absent) market price.
    /// </summary>
    internal static double UnitValue(string tag, Dictionary<string, double> prices)
    {
        if (PseudoItems.IsCost(tag) && !TaskRateOptions.FullValueRates)
            return LivePrice(tag, prices);
        return CoinValueRegistry.TryGetNonMarketValue(tag, out var value) ? value : LivePrice(tag, prices);
    }

    /// <summary>
    /// The stored counts the rate values: without loot claimed elsewhere (<see cref="TaskPeriodFolder.IsForeignClaimLoot"/>)
    /// that rows folded before its rule still hold, like the published drop list (<see cref="BuildDrops"/>).
    /// </summary>
    internal static Dictionary<string, double> OwnedCounts(MethodTask task, Dictionary<string, double> counts)
    {
        if (task == null || counts == null)
            return counts;
        return new Dictionary<string, double>(
            counts.Where(e => e.Value <= 0 || !TaskPeriodFolder.IsForeignClaimLoot(e.Key, task)), counts.Comparer);
    }

    /// <summary>Coin value of the counts at <see cref="UnitValue"/>, costs (negative counts) included.</summary>
    internal static double LiveValue(Dictionary<string, double> counts, Dictionary<string, double> prices)
        => counts.Sum(e => UnitValue(e.Key, prices) * e.Value);

    /// <summary>Market value of the counts, the side of the price drift ratio that can drift.</summary>
    internal static double MarketValue(Dictionary<string, double> counts, Dictionary<string, double> prices)
        => counts.Sum(e => LivePrice(e.Key, prices) * e.Value);

    /// <summary>Market value of each count, the fold time drift reference of the new mode.</summary>
    internal static Dictionary<string, double> ItemValues(Dictionary<string, double> counts, Dictionary<string, double> prices)
        => counts.ToDictionary(e => e.Key, e => LivePrice(e.Key, prices) * e.Value);

    /// <summary>Most rare pool drops listed per task, besides the <see cref="PublishedDropLimit"/> regular ones.</summary>
    internal const int PublishedRareDropLimit = 10;

    /// <summary>
    /// The regular drops plus the rare pool drops, one entry per tag, most valuable first. A tag that is both (common in
    /// one bucket's counts, rare in another period) gets one entry whose rate and contribution are the sum of both, so
    /// the list stays explainable and every consumer can key it by tag.
    /// </summary>
    internal static List<TaskDropRate> WithRareDrops(List<TaskDropRate> drops, List<TaskDropRate> rareDrops)
    {
        var byTag = drops.ToDictionary(d => d.ItemTag, StringComparer.OrdinalIgnoreCase);
        foreach (var rare in rareDrops ?? [])
        {
            if (!byTag.TryGetValue(rare.ItemTag, out var regular))
            {
                byTag[rare.ItemTag] = rare;
                continue;
            }
            regular.RatePerHour += rare.RatePerHour;
            regular.ContributionPerHour += rare.ContributionPerHour;
        }
        return byTag.Values.OrderByDescending(d => d.ContributionPerHour).ToList();
    }

    /// <summary>
    /// The items of <paramref name="agg"/>'s rare/EV pool as drops, each contributing its share of the pool exactly as
    /// <see cref="RateParts"/> counts it (<see cref="RarePoolItemCoins"/> times evidence scale per hour), so the listed
    /// drops explain the rate.
    /// Promoted undeclared tags are part of the pool (<see cref="BucketAggregate.EffectiveRareItemCoins"/>), the others
    /// are not counted and not listed. Empty for an aggregate without itemized rare coins.
    /// </summary>
    internal static List<TaskDropRate> BuildRareDrops(MethodTask task, BucketAggregate agg, Dictionary<string, double> prices)
    {
        var rareItemCoins = agg?.EffectiveRareItemCoins();
        if (agg == null || agg.WSeconds <= 0 || rareItemCoins.Count == 0)
            return [];
        var parts = RateParts(task, agg, prices);
        var perHour = parts.RareEvidenceScale / (agg.WSeconds / 3600.0);
        return RarePoolItemCoins(agg, prices, parts.DriftScale, task).Where(e => e.Value > 0)
            .OrderByDescending(e => e.Value)
            .Take(PublishedRareDropLimit)
            .Select(e => RareDrop(e.Key, e.Value * perHour, prices))
            .ToList();
    }

    private static TaskDropRate RareDrop(string tag, double contributionPerHour, Dictionary<string, double> prices)
    {
        var price = LivePrice(tag, prices);
        return new TaskDropRate
        {
            ItemTag = tag,
            PriceEach = price,
            RatePerHour = price > 0 ? contributionPerHour / price : 0,
            ContributionPerHour = contributionPerHour,
            Kind = TaskDropRate.RareKind
        };
    }

    /// <summary>Most cost rows listed per task, besides the <see cref="PublishedDropLimit"/> positive drops.</summary>
    internal const int PublishedCostLimit = 10;

    /// <summary>
    /// What the task spends as rows with a negative rate and a negative contribution (rate times the positive
    /// <see cref="TaskDropRate.PriceEach"/>), the biggest cost first, at most <see cref="PublishedCostLimit"/>.
    /// Measured counts: net negative item tags and coin cost pseudo tags (priced 1 coin, only while the rate counts them).
    /// No counts yet (formula tier): the formula costs, scaled so they sum to what <see cref="FormulaRate"/> subtracts.
    /// </summary>
    internal static List<TaskDropRate> BuildCostRows(MethodTask task, Dictionary<string, double> itemCounts, double wSeconds,
        Dictionary<string, double> prices)
    {
        var lines = itemCounts == null || itemCounts.Count == 0 || wSeconds <= 0
            ? FormulaCostLinesPerHour(task, prices)
            : MeasuredCostLinesPerHour(task, itemCounts, wSeconds / 3600.0, prices);
        return MergeCostLines(lines).OrderBy(r => r.ContributionPerHour).Take(PublishedCostLimit).ToList();
    }

    /// <summary>Observed spend (net negative counts, valued like the rate) plus the formula's unobserved part, in per hour counts.</summary>
    private static IEnumerable<MethodTask.CostLine> MeasuredCostLinesPerHour(MethodTask task, Dictionary<string, double> itemCounts,
        double hours, Dictionary<string, double> prices)
    {
        var observed = itemCounts.Where(e => e.Value < 0 && !PseudoItems.IsEvidence(e.Key))
            .Select(e => new MethodTask.CostLine(e.Key, -e.Value, -e.Value * UnitValue(e.Key, prices)));
        return observed.Concat(task.FormulaCostLines(itemCounts, hours, tag => UnitValue(tag, prices)))
            .Select(l => l with { Count = l.Count / hours, Value = l.Value / hours });
    }

    private static IEnumerable<MethodTask.CostLine> FormulaCostLinesPerHour(MethodTask task, Dictionary<string, double> prices)
    {
        var rates = new Dictionary<string, double>();
        foreach (var drop in task.FormulaDropsAt(prices))
            rates[drop.ItemTag] = rates.GetValueOrDefault(drop.ItemTag) + drop.RatePerHour;
        return task.FormulaCostLines(rates, 1.0, tag => prices?.GetValueOrDefault(tag) ?? 0);
    }

    /// <summary>One row per tag: counts and values added up, the price each their ratio. Lines worth nothing give no row.</summary>
    private static IEnumerable<TaskDropRate> MergeCostLines(IEnumerable<MethodTask.CostLine> lines)
        => lines.Where(l => l.Count > 0 && l.Value > 0)
            .GroupBy(l => l.Tag, StringComparer.OrdinalIgnoreCase)
            .Select(g => CostRow(g.Key, g.Sum(l => l.Count), g.Sum(l => l.Value)));

    private static TaskDropRate CostRow(string tag, double ratePerHour, double valuePerHour)
        => new()
        {
            ItemTag = tag,
            RatePerHour = -ratePerHour,
            PriceEach = valuePerHour / ratePerHour,
            ContributionPerHour = -valuePerHour
        };

    private static bool IsPublishableDrop(string tag, double count, MethodTask task)
        => count > 0 && !PseudoItems.IsPseudo(tag) && !TaskPeriodFolder.IsForeignClaimLoot(tag, task);

    /// <summary>Most drops listed per task in the public breakdown.</summary>
    internal const int PublishedDropLimit = 20;

    internal static List<TaskDropRate> BuildDrops(MethodTask task, Dictionary<string, double> itemCounts, double wSeconds, Dictionary<string, double> prices)
    {
        var drops = new List<TaskDropRate>();
        // Cold-start (formula tier): no tracked item counts yet, so surface the task's
        // declared FormulaDrops as the breakdown instead of returning nothing.
        if (itemCounts == null || itemCounts.Count == 0 || wSeconds <= 0)
        {
            foreach (var drop in task.FormulaDropsAt(prices).OrderByDescending(d => d.RatePerHour * (prices?.GetValueOrDefault(d.ItemTag) ?? 0)).Take(PublishedDropLimit))
            {
                var price = prices?.GetValueOrDefault(drop.ItemTag) ?? 0;
                drops.Add(new TaskDropRate
                {
                    ItemTag = drop.ItemTag,
                    RatePerHour = drop.RatePerHour,
                    PriceEach = price,
                    ContributionPerHour = drop.RatePerHour * price
                });
            }
            return drops;
        }
        var hours = wSeconds / 3600.0;
        // pseudo tags (purchase evidence, dungeon runs, costs) are accounting signal, never drops shown to users; consumed
        // items (negative counts: hand-ins, keys, eyes) are costs, not drops at a negative rate
        // most valuable first: by count, cheap bulk items pushed the valuable low count drops out of the list.
        // Loot claimed elsewhere is no drop of the task (the folder drops it; older rows may still hold it).
        foreach (var (tag, count) in itemCounts.Where(e => IsPublishableDrop(e.Key, e.Value, task))
                     .OrderByDescending(e => e.Value * (prices?.GetValueOrDefault(e.Key) ?? 0)).ThenByDescending(e => e.Value)
                     .Take(PublishedDropLimit))
        {
            var price = prices?.GetValueOrDefault(tag) ?? 0;
            var rate = count / hours;
            drops.Add(new TaskDropRate
            {
                ItemTag = tag,
                RatePerHour = rate,
                PriceEach = price,
                ContributionPerHour = rate * price
            });
        }
        return drops;
    }
}

/// <summary>Switches of the task rate math, set from configuration at startup.</summary>
public static class TaskRateOptions
{
    /// <summary>
    /// Full value rates (TASKS:FULL_VALUE_RATES), off by default. On: price drift against the market value of
    /// exactly the stored counts (the rare and residual pools count in full), cost pseudo tags (chest costs)
    /// subtracted when a rate is read, consumed items as costs where a task declares them
    /// for full value only (<see cref="MethodTask.IsConsumedCost"/>), and the rare pool evidence gate
    /// (<see cref="TaskEstimator.RareEvidenceScale"/>). These belong together: the costs buy the loot in the rare pool,
    /// and the gate keeps one lucky drop on a thin task from setting its rate.
    /// Flip it only ~8 days after the deploy that started storing rare players per aggregate row
    /// (<see cref="TaskBucketAggregateRow.RarePlayers"/>): older rows add no rare players, so their rare pools would be
    /// under-counted. The full value costs are only folded while on, so they too need ~8 days to fill the window.
    /// Flipping it back off leaves the folded full value costs in the stored rows, priced until they age out (~8 days for
    /// day rows, a 7 day half life for player rows).
    /// Off: the origin/main drift and costs valued at 0. The AFK check does not depend on it (see <see cref="AfkPolicy"/>).
    /// </summary>
    public static bool FullValueRates { get; set; }
}
