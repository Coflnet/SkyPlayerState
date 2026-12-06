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
    private readonly ILogger<RecommendationContextFactory> logger;

    public RecommendationContextFactory(TaskExecutionService tasks, TaskPriceService prices, RecommendationPreferenceReader preferences,
        TimeProvider time, ILogger<RecommendationContextFactory> logger)
    {
        this.tasks = tasks;
        this.prices = prices;
        this.preferences = preferences;
        this.time = time;
        this.logger = logger;
    }

    public async Task<RecommendationContext> Create(string playerName, StateObject state, CancellationToken ct, bool forPush = false)
    {
        var pricesTask = LoadPrices(ct);
        var taskContext = state == null ? await tasks.BuildContext(playerName, ct) : tasks.ContextFor(playerName, state, ct);
        var prefs = await preferences.Read(taskContext.PlayerUuid, ct, allowFresh: forPush);
        var source = new PlayerTaskSource(tasks, taskContext);
        return new RecommendationContext(playerName, taskContext.State, time.GetUtcNow().UtcDateTime, prefs.Preferences, await pricesTask, source)
        {
            PreferencesDegraded = prefs.Degraded
        };
    }

    private async Task<Dictionary<string, long>> LoadPrices(CancellationToken ct)
    {
        try
        {
            var all = await prices.GetPrices(ct).WaitAsync(PricesTimeout, ct);
            return all.ToDictionary(p => p.Key, p => (long)p.Value);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "prices unavailable for recommendations");
            return new Dictionary<string, long>();
        }
    }

    /// <summary>Runs tasks through <see cref="TaskExecutionService"/> against the context's lazy parameters.</summary>
    private sealed class PlayerTaskSource(TaskExecutionService service, PlayerTaskContext context) : IRecommendationTaskSource
    {
        public Task<TaskParams> Parameters() => context.Parameters();

        public async Task<TaskResult> Execute(string registryName)
            => await service.ExecuteOne(await context.Parameters(), registryName);

        public async Task<IReadOnlyList<TaskResult>> ExecuteAll()
            => await service.ExecuteAll(await context.Parameters());
    }
}
