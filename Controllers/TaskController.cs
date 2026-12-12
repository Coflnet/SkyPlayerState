using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Core;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Controllers;

/// <summary>
/// Serves ranked, stat aware, saturation adjusted task estimates and live task metrics.
/// </summary>
[ApiController]
[Route("[controller]")]
public class TaskController : ControllerBase
{
    private readonly IPersistenceService persistence;
    private readonly TaskEstimator estimator;
    private readonly TaskActivityService activity;
    private readonly TaskPriceService prices;
    private readonly TaskAggregateService aggregates;
    private readonly TaskExecutionService execution;
    private readonly TaskRegistry registry;
    private readonly ILogger<TaskController> logger;

    public TaskController(IPersistenceService persistence, TaskEstimator estimator,
        TaskActivityService activity, TaskPriceService prices, TaskAggregateService aggregates,
        TaskExecutionService execution, TaskRegistry registry, ILogger<TaskController> logger)
    {
        this.persistence = persistence;
        this.estimator = estimator;
        this.activity = activity;
        this.prices = prices;
        this.aggregates = aggregates;
        this.execution = execution;
        this.registry = registry;
        this.logger = logger;
    }

    /// <summary>
    /// Ranked task estimates for one player, best coins per hour first.
    /// </summary>
    /// <param name="playerId">The player's Minecraft name - player state (<see cref="LoadState"/>)
    /// is keyed by name, not uuid. Calling this with a uuid instead degrades gracefully to
    /// community-only estimates (<see cref="TaskEstimator"/> treats an unresolved/empty state the
    /// same as no personal data), it does not throw.</param>
    /// <param name="events">Which event bonuses count in the rates (see <see cref="EventInclusion.Parse"/>): "active" (default,
    /// the events running now), "all", "none" or comma separated event keys (spooky_festival, fishing_festival, mining_fiesta).</param>
    /// <param name="cancellationToken"></param>
    [HttpGet("{playerId}")]
    [ProducesResponseType(typeof(List<TaskEstimate>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<List<TaskEstimate>>> GetEstimates(string playerId, CancellationToken cancellationToken,
        [FromQuery] string events = null)
    {
        var inclusion = EventInclusion.Parse(events);
        if (inclusion == null)
            return UnknownEvents(events);
        var stateTask = LoadState(playerId, cancellationToken);
        var pricesTask = prices.GetPrices(cancellationToken);
        var state = await stateTask;
        var priceLookup = await pricesTask;
        var estimates = await estimator.EstimateAll(state, priceLookup, cancellationToken, inclusion);
        return estimates.OrderByDescending(e => e.CoinsPerHour).ToList();
    }

    private BadRequestObjectResult NonCanonicalEvents(string events, EventInclusion inclusion)
    {
        if (HttpContext != null)
            Response.Headers.CacheControl = "no-store";
        return BadRequest($"Write the events value as '{inclusion.CanonicalValue}' (lowercase, event keys sorted), not '{events}'.");
    }

    /// <summary>400 that no cache may keep (the community endpoint's response cache would otherwise apply).</summary>
    private BadRequestObjectResult UnknownEvents(string events)
    {
        if (HttpContext != null)
            Response.Headers.CacheControl = "no-store";
        return BadRequest($"Unknown events '{events}': use active, all, none or event keys "
            + string.Join(", ", EventOnlyLoot.Sets.Select(s => s.Key)));
    }

    /// <summary>
    /// Community-only estimates for every public (non hidden) method task, best coins per hour first. No player
    /// state is involved: every task is estimated from the tracked data of all players (all stat buckets, see
    /// <see cref="TaskEstimator.EstimateCommunity"/>), so personal fields are zero/empty and TraceId is null.
    /// Cached for ~2 minutes (response cache) on top of the estimator's own 60 second in-memory cache, but never past the
    /// next known start or end of an event: the default rates include the bonus of the events running now.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <param name="events">Which event bonuses count, see <see cref="GetEstimates"/>.</param>
    [HttpGet("estimates")]
    [ResponseCache(Duration = CommunityResponseSeconds, VaryByQueryKeys = new[] { "events" })]
    [ProducesResponseType(typeof(List<TaskEstimate>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<List<TaskEstimate>>> GetCommunityEstimates(CancellationToken cancellationToken,
        [FromQuery] string events = null)
    {
        var inclusion = EventInclusion.Parse(events);
        if (inclusion == null)
            return UnknownEvents(events);
        // the response cache keys on the raw value: one spelling per inclusion keeps variants from filling it
        if (!inclusion.IsCanonical(events))
            return NonCanonicalEvents(events, inclusion);
        var priceSet = await prices.GetPriceSet(cancellationToken);
        if (!priceSet.IsComplete)
            return PricesUnavailable();
        var states = await estimator.CurrentEventStates(cancellationToken);
        var estimates = await estimator.GetCommunityEstimates(priceSet.Prices, cancellationToken, inclusion);
        Response.Headers.CacheControl = CacheControlUntil(states.NextChangeAt, states.AsOf, CommunityResponseSeconds);
        return estimates;
    }

    private const int CommunityResponseSeconds = 120;

    /// <summary>
    /// Public caching for at most <paramref name="maxSeconds"/>, and never past <paramref name="nextChange"/> (an event
    /// starting or ending changes the rates); "no-store" when that is less than a second away.
    /// </summary>
    internal static string CacheControlUntil(DateTime? nextChange, DateTime now, int maxSeconds)
    {
        var seconds = maxSeconds;
        if (nextChange is { } change)
            seconds = (int)Math.Min(maxSeconds, Math.Floor((change - now).TotalSeconds));
        return seconds >= 1 ? $"public,max-age={seconds}" : "no-store";
    }

    /// <summary>503 that no cache (response cache, proxies) may keep: priced with missing sources, every drop would be valued wrong.</summary>
    private ObjectResult PricesUnavailable()
    {
        Response.Headers.CacheControl = "no-store";
        logger.LogWarning("task prices incomplete, answering 503");
        return StatusCode(StatusCodes.Status503ServiceUnavailable, "Prices are not available yet, retry shortly");
    }

    private async Task<StateObject> LoadState(string playerId, CancellationToken cancellationToken)
    {
        try
        {
            return await persistence.GetStateObject(playerId)
                .WaitAsync(TimeSpan.FromSeconds(1), cancellationToken);
        }
        catch (TimeoutException e)
        {
            logger.LogWarning(e, "player state timed out for {player}; using community estimates", playerId);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "player state unavailable for {player}; using community estimates", playerId);
        }
        return null;
    }

    /// <summary>
    /// Executes every registered task for one player and returns the full results (message,
    /// accessibility, MethodBreakdown with steps/wiki/where/drops/costs/effects, ...), sorted
    /// accessible-first then by profit/hour. This is what SkyModCommands' /cofl task and API
    /// consumers render directly - unlike <see cref="GetEstimates"/>, which only covers the
    /// stat-aware community estimate tier for MethodTask.
    /// </summary>
    /// <param name="playerId">The player's Minecraft name (not uuid) - see
    /// <see cref="TaskExecutionService.LoadStateAndHistory"/>, which resolves the uuid used for the
    /// (uuid-keyed) profit history from the loaded state instead of requiring the caller to know it.
    /// Calling this with a uuid still works (history/PlayerUuid use it directly) but returns no
    /// personal state (no skills/HOTM/purse/claimed task).</param>
    /// <param name="cancellationToken"></param>
    [HttpGet("{playerId}/results")]
    public async Task<List<TaskResult>> GetResults(string playerId, CancellationToken cancellationToken)
    {
        return await execution.ExecuteAll(playerId, cancellationToken);
    }

    /// <summary>
    /// Executes a single registered task for one player and returns its full result, including the
    /// MethodBreakdown (steps, wiki, where, island, warp, drops, costs, effects). 404s when no task
    /// is registered under <paramref name="taskName"/> (see <see cref="TaskRegistry.GetByName"/> -
    /// matches by MethodTask.MethodName or the class-derived <see cref="ProfitTask.Name"/>).
    /// </summary>
    /// <param name="playerId">The player's Minecraft name (not uuid) - see <see cref="GetResults"/>.</param>
    /// <param name="taskName"></param>
    /// <param name="cancellationToken"></param>
    [HttpGet("{playerId}/results/{taskName}")]
    public async Task<TaskResult> GetResult(string playerId, string taskName, CancellationToken cancellationToken)
    {
        var result = await execution.ExecuteOne(playerId, taskName, cancellationToken);
        if (result == null)
            throw new CoflnetException("task_not_found", $"No task named '{taskName}' is registered.");
        return result;
    }

    /// <summary>
    /// Metadata (name, description) for every registered money-making method, no player data
    /// needed. SkyModCommands forwards its own <c>/api/task/methods</c> to this.
    /// </summary>
    [HttpGet("methods")]
    [ResponseCache(Duration = 300)]
    public List<MethodMetadata> GetMethods()
    {
        // hidden accounting tasks (bazaar/auction purchase absorption, minion collection - see
        // MethodTask.Hidden) must never be offered to players as a "thing you can do".
        return registry.PublicMethodTasks
            .Select(t => new MethodMetadata { Name = t.Name, Description = t.Description })
            .ToList();
    }

    /// <summary>
    /// Live metrics per task: current doers, 20 minute change, total tracked hours.
    /// </summary>
    [HttpGet("metrics")]
    [ResponseCache(Duration = 60)]
    public async Task<List<TaskMetrics>> GetMetrics()
    {
        var counts = await activity.GetCounts();
        var deltas = await activity.GetChange20m();
        var trackedHours = GetTrackedHours(aggregates.GetSnapshot());
        return counts.Select(c => new TaskMetrics
        {
            TaskName = c.Key,
            CurrentDoers = c.Value,
            Change20m = deltas.GetValueOrDefault(c.Key),
            TotalTrackedHours = trackedHours.GetValueOrDefault(c.Key)
        }).OrderByDescending(m => m.CurrentDoers).ToList();
    }

    internal static Dictionary<string, double> GetTrackedHours(
        Dictionary<(string task, byte bucket), BucketAggregate> snapshot) =>
        snapshot.GroupBy(e => e.Key.task, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Value.WSeconds) / 3600,
                StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Read-only dump of every stat bucket aggregate of one task with the rate and its parts, for
    /// diagnosing inflated or deflated community estimates. 404 for an unknown task.
    /// </summary>
    [HttpGet("aggregate/{taskName}")]
    public async Task<ActionResult<List<TaskAggregateInfo>>> GetAggregate(string taskName, CancellationToken cancellationToken)
    {
        var task = registry.GetByName(taskName) as MethodTask;
        if (task == null)
            return NotFound($"No task named '{taskName}' is registered.");
        var priceSet = await prices.GetPriceSet(cancellationToken);
        return BuildAggregateInfo(task, aggregates.GetSnapshot(), priceSet.Prices, priceSet.FetchedAt);
    }

    internal static List<TaskAggregateInfo> BuildAggregateInfo(MethodTask task,
        Dictionary<(string task, byte bucket), BucketAggregate> snapshot, Dictionary<string, double> priceLookup,
        DateTime? pricesFetchedAt = null)
    {
        var name = task.GetDetectionSignature().MethodName;
        var buckets = snapshot.Where(e => string.Equals(e.Key.task, name, StringComparison.OrdinalIgnoreCase)).ToList();
        var undeclaredPlayers = UndeclaredPool.TaskPlayerCoins(buckets.Select(e => e.Value))
            .ToDictionary(e => e.Key, e => UndeclaredPool.EvidencePlayers(e.Value));
        return buckets
            .OrderBy(e => e.Key.bucket)
            .Select(e =>
            {
                var agg = e.Value;
                var parts = TaskEstimator.RateParts(task, agg, priceLookup);
                return new TaskAggregateInfo
                {
                    Bucket = e.Key.bucket,
                    PricesFetchedAt = pricesFetchedAt,
                    WSeconds = agg.WSeconds,
                    Hours = agg.WSeconds / 3600.0,
                    WPeriods = agg.WPeriods,
                    RareCoins = agg.RareCoins,
                    ResidualCoins = agg.ResidualCoins,
                    RefItemValue = agg.RefItemValue,
                    ItemCounts = new Dictionary<string, double>(agg.ItemCounts),
                    Contributors = agg.ContributorCount,
                    CoinsPerHour = parts.Rate,
                    LiveItemValue = parts.LiveItemValue,
                    FormulaCost = parts.FormulaCost,
                    DriftScale = parts.DriftScale,
                    ScaledResidualCoins = parts.ScaledResidualCoins,
                    ScaledRareCoins = parts.ScaledRareCoins,
                    RareItemCoins = new Dictionary<string, double>(agg.RareItemCoins),
                    RareItemCounts = new Dictionary<string, double>(agg.RareItemCounts),
                    UntracedRareCoins = agg.RareCoins - agg.RareItemCoins.Values.Sum(),
                    UndeclaredItemCoins = agg.UndeclaredItemCoins(),
                    UndeclaredPlayers = agg.UndeclaredPlayerCoins.Keys.ToDictionary(tag => tag, tag => undeclaredPlayers.GetValueOrDefault(tag)),
                    PromotedUndeclaredItemCoins = new Dictionary<string, double>(agg.PromotedUndeclaredItemCoins),
                    PromotedUndeclaredCoins = agg.PromotedUndeclaredCoins,
                    UntracedUndeclaredCoins = agg.UndeclaredTrimmedCoins,
                    Events = agg.Events.ToDictionary(ev => ev.Key, ev => EventLootInfo.Of(task, ev.Value, priceLookup))
                };
            }).ToList();
    }

    /// <summary>
    /// Coins the player realized from folded task periods in a time range (default the last 24 hours), summed
    /// from the short lived fold ledger (it keeps about 2 days). Only realized outcomes are in it.
    /// </summary>
    /// <param name="playerId">minecraft uuid, with or without dashes</param>
    [HttpGet("{playerId}/realized")]
    public async Task<ActionResult<RealizedTaskValue>> GetRealized(string playerId, DateTime? from = null, DateTime? to = null)
    {
        if (!Guid.TryParse(playerId, out var uuid))
            return BadRequest("playerId must be a minecraft uuid");
        var end = to ?? DateTime.UtcNow;
        var start = from ?? end.AddDays(-1);
        var rows = await aggregates.GetRealized(uuid.ToString("N"), start, end);
        return BuildRealized(rows, start, end);
    }

    internal static RealizedTaskValue BuildRealized(IEnumerable<TaskRealizedDailyRow> rows, DateTime from, DateTime to)
    {
        var list = rows.ToList();
        return new RealizedTaskValue
        {
            From = from,
            To = to,
            Total = list.Sum(r => r.Value),
            PerTask = list.GroupBy(r => r.Task).ToDictionary(g => g.Key, g => g.Sum(r => r.Value))
        };
    }

    /// <summary>
    /// The task the player is currently detected or claimed to be doing.
    /// </summary>
    [HttpGet("{playerId}/current")]
    public async Task<CurrentTask> GetCurrent(string playerId)
    {
        var state = await persistence.GetStateObject(playerId);
        var info = state?.ExtractedInfo;
        if (info == null)
            return null;
        if (info.ClaimedTask != null && DateTime.UtcNow - info.ClaimedAt < TimeSpan.FromMinutes(30))
            return new CurrentTask { TaskName = info.ClaimedTask, Since = info.ClaimedAt, Source = "claimed" };
        if (info.CurrentTask != null)
            return new CurrentTask { TaskName = info.CurrentTask, Since = info.CurrentTaskSince, Source = "auto" };
        return null;
    }

    /// <summary>
    /// Players currently doing a task (roster for the activity proxy).
    /// </summary>
    [HttpGet("{taskName}/players")]
    public async Task<List<string>> GetDoers(string taskName)
    {
        return await activity.GetDoers(taskName);
    }
}

public class RealizedTaskValue
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    /// <summary>summed realized coins</summary>
    public long Total { get; set; }
    public Dictionary<string, long> PerTask { get; set; } = new();
}

public class TaskMetrics
{
    public string TaskName { get; set; }
    public int CurrentDoers { get; set; }
    public int Change20m { get; set; }
    public double TotalTrackedHours { get; set; }
}

public class CurrentTask
{
    public string TaskName { get; set; }
    public DateTime Since { get; set; }
    public string Source { get; set; }
}

public class MethodMetadata
{
    public string Name { get; set; }
    public string Description { get; set; }
}

public class TaskAggregateInfo
{
    public byte Bucket { get; set; }
    /// <summary>When the prices this rate was valued with were fetched (differs between pods, see PriceHistory).</summary>
    public DateTime? PricesFetchedAt { get; set; }
    public double WSeconds { get; set; }
    public double Hours { get; set; }
    public double WPeriods { get; set; }
    public double RareCoins { get; set; }
    public double ResidualCoins { get; set; }
    public double RefItemValue { get; set; }
    public Dictionary<string, double> ItemCounts { get; set; }
    public int Contributors { get; set; }
    /// <summary>TaskEstimator.RateFromAggregate for this bucket.</summary>
    public double CoinsPerHour { get; set; }
    public double LiveItemValue { get; set; }
    public double FormulaCost { get; set; }
    public double DriftScale { get; set; }
    /// <summary>Residual pool after drift scaling.</summary>
    public double ScaledResidualCoins { get; set; }
    /// <summary>
    /// Rare EV pool as the rate counts it (before the evidence scale), the promoted undeclared coins included: drift
    /// scaled with full value rates off, its counted tags at live prices with them on.
    /// </summary>
    public double ScaledRareCoins { get; set; }
    /// <summary>The rare pool per item tag (unscaled, like <see cref="RareCoins"/>).</summary>
    public Dictionary<string, double> RareItemCoins { get; set; }
    /// <summary>
    /// Units behind the counted part of <see cref="RareItemCoins"/>, re-priced live when full value rates are on (see
    /// <see cref="ScaledRareCoins"/>); tags without a count are counted at face value.
    /// </summary>
    public Dictionary<string, double> RareItemCounts { get; set; }
    /// <summary>Rare coins no tag explains: rows written before the pool was itemized.</summary>
    public double UntracedRareCoins { get; set; }
    /// <summary>
    /// The undeclared pool per item tag (unscaled, uncapped): expensive gains the task does not declare. Not in
    /// <see cref="RareCoins"/>; only <see cref="PromotedUndeclaredItemCoins"/> count in the rate.
    /// </summary>
    public Dictionary<string, double> UndeclaredItemCoins { get; set; }
    /// <summary>
    /// Players per tag of <see cref="UndeclaredItemCoins"/> over all buckets of the task with at least
    /// UndeclaredPool.MinPlayerCoins of it (the promotion evidence; capped per day row).
    /// </summary>
    public Dictionary<string, int> UndeclaredPlayers { get; set; }
    /// <summary>
    /// The counted coins of this bucket's promoted tags (found by UndeclaredPool.PromotionPlayers players, each player
    /// capped at the second largest player's coins), unscaled; part of the rate's rare pool.
    /// </summary>
    public Dictionary<string, double> PromotedUndeclaredItemCoins { get; set; }
    /// <summary>Sum of <see cref="PromotedUndeclaredItemCoins"/>.</summary>
    public double PromotedUndeclaredCoins { get; set; }
    /// <summary>Undeclared coins cut off by the per day row bounds: kept here, never counted in the rate.</summary>
    public double UntracedUndeclaredCoins { get; set; }
    /// <summary>The event pools of this bucket per event key, kept out of <see cref="CoinsPerHour"/> (see EventOnlyLoot).</summary>
    public Dictionary<string, EventLootInfo> Events { get; set; }
}

/// <summary>One event pool of a bucket: drops of an event the task does not own and the time folded while it ran.</summary>
public class EventLootInfo
{
    /// <summary>Weighted, decayed hours folded while the event ran.</summary>
    public double Hours { get; set; }
    public int Contributors { get; set; }
    public Dictionary<string, double> ItemCounts { get; set; }
    /// <summary>The bonus while the event runs: the drops at live prices over <see cref="Hours"/>, before saturation and the contributor gate.</summary>
    public double CoinsPerHour { get; set; }

    internal static EventLootInfo Of(MethodTask task, EventAggregate pool, Dictionary<string, double> prices) => new()
    {
        Hours = pool.WSeconds / 3600.0,
        Contributors = pool.Contributors,
        ItemCounts = new Dictionary<string, double>(pool.ItemCounts),
        CoinsPerHour = EventBonuses.Rate(task, pool, prices)
    };
}
