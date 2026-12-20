using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Builds the <see cref="RecommendationContext"/> for one player.</summary>
public interface IRecommendationContextFactory
{
    /// <summary>
    /// Reads the state (Redis mirror, not the live copy, so never inside the per-player update lock) unless the
    /// caller passes the one it already read in <paramref name="state"/>, then the preferences and the cached
    /// prices. Task parameters are built lazily; use <see cref="RecommendationContext.WithoutTasks"/> for the focus scope.
    /// <paramref name="forPush"/> (focus push runs only) may use preferences read in the last seconds.
    /// </summary>
    Task<RecommendationContext> Create(string playerName, StateObject state, CancellationToken ct, bool forPush = false);
}

public class RecommendationContextFactory : IRecommendationContextFactory
{
    /// <summary>The prices are cached (stale-while-revalidate); only a cold pod waits, and requests must answer in under 1 s.</summary>
    private static readonly TimeSpan PricesTimeout = TimeSpan.FromMilliseconds(500);
    private readonly TaskExecutionService tasks;
    private readonly TaskPriceService prices;
    private readonly RecommendationPreferenceReader preferences;
    private readonly TimeProvider time;
    private readonly SkyblockEventClock eventClock;
    private readonly ILogger<RecommendationContextFactory> logger;

    public RecommendationContextFactory(TaskExecutionService tasks, TaskPriceService prices, RecommendationPreferenceReader preferences,
        TimeProvider time, ILogger<RecommendationContextFactory> logger, SkyblockEventClock eventClock = null)
    {
        this.eventClock = eventClock;
        this.tasks = tasks;
        this.prices = prices;
        this.preferences = preferences;
        this.time = time;
        this.logger = logger;
    }

    public async Task<RecommendationContext> Create(string playerName, StateObject state, CancellationToken ct, bool forPush = false)
    {
        var pricesTask = LoadPrices(ct);
        var eventsTask = EventFingerprint(ct);
        var taskContext = state == null ? await tasks.BuildContext(playerName, ct) : tasks.ContextFor(playerName, state, ct);
        var prefs = await preferences.Read(taskContext.PlayerUuid, ct, allowFresh: forPush);
        var source = new PlayerTaskSource(tasks, taskContext);
        var (marketPrices, buyPrices) = await pricesTask;
        return new RecommendationContext(playerName, taskContext.State, time.GetUtcNow().UtcDateTime, prefs.Preferences, marketPrices, source, buyPrices)
        {
            PreferencesDegraded = prefs.Degraded,
            EventFingerprint = await eventsTask
        };
    }

    /// <summary>Which events run now (see <see cref="RecommendationContext.EventFingerprint"/>); empty without the clock.</summary>
    private async Task<string> EventFingerprint(CancellationToken ct)
        => eventClock == null ? "" : (await eventClock.Current(ct)).Fingerprint;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PriceSet, ConvertedPrices> ConvertedSets = new();

    private sealed record ConvertedPrices(Dictionary<string, long> Prices, Dictionary<string, long> BuyPrices);

    /// <summary>
    /// The whole-coin prices of a price set, converted once per set and shared by every context built from it (providers
    /// only read them), so caches keyed by the dictionary instance (readable names of the visitor prices) hit across evaluations.
    /// </summary>
    internal static (Dictionary<string, long> Prices, Dictionary<string, long> BuyPrices) Converted(PriceSet set)
    {
        var converted = ConvertedSets.GetValue(set, s => new ConvertedPrices(ToLongs(s.Prices), ToLongs(s.BazaarBuyPrices)));
        return (converted.Prices, converted.BuyPrices);
    }

    private static Dictionary<string, long> ToLongs(Dictionary<string, double> source) => source.ToDictionary(p => p.Key, p => (long)p.Value);

    private async Task<(Dictionary<string, long> Prices, Dictionary<string, long> BuyPrices)> LoadPrices(CancellationToken ct)
    {
        try
        {
            var set = await prices.GetPriceSet(ct).WaitAsync(PricesTimeout, ct);
            return Converted(set);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "prices unavailable for recommendations");
            return (new Dictionary<string, long>(), new Dictionary<string, long>());
        }
    }

    /// <summary>Runs tasks through <see cref="TaskExecutionService"/> against the context's lazy parameters.</summary>
    private sealed class PlayerTaskSource(TaskExecutionService service, PlayerTaskContext context) : IRecommendationTaskSource
    {
        public async Task<TaskParams> Parameters()
        {
            var result = await context.Parameters();
            result.ForRecommendations = true;
            return result;
        }

        public async Task<TaskResult> Execute(string registryName)
            => await service.ExecuteOne(await Parameters(), registryName);

        public async Task<IReadOnlyList<TaskResult>> ExecuteAll()
            => await service.ExecuteAll(await Parameters());
    }
}
