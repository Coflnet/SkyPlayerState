using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.Api.Client.Model;
using Coflnet.Sky.PlayerState.Recommendations;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

public interface IMinionPlacementRanking
{
    Task<(MinionRanking? Pick, bool Pending)> Best(long budget, DateTime now);
}

/// <summary>Shared market rankings by budget, refreshed without delaying the slot reminder.</summary>
public sealed class ApiMinionPlacementRanking(IMinionApiAsync api, TimeProvider time, ILogger<ApiMinionPlacementRanking> logger) : IMinionPlacementRanking
{
    private readonly ConcurrentDictionary<long, StaleWhileRevalidate<MinionRankingResponse>> rankings = new();

    public async Task<(MinionRanking? Pick, bool Pending)> Best(long budget, DateTime now)
    {
        if (budget <= 0)
            return default;
        var ranking = rankings.GetOrAdd(BudgetBucket(budget), cap =>
            new(() => Load(api, cap), TimeSpan.FromMinutes(5), TimeSpan.Zero, time,
                onError: e => logger.LogWarning(e, "Could not load minion placement rankings")));
        var response = await ranking.Get();
        // One more read also covers a load that completed just after Get returned an empty cache.
        return (Select(response, budget, now), response == null && (ranking.IsLoading || ranking.HasValue));
    }

    // SkyApi returns only one tier per minion at the queried budget. Round down to two significant digits
    // so similar purses share the same ranking and a small purse can still find the cheaper tiers.
    internal static long BudgetBucket(long budget)
    {
        long step = 1;
        while (budget / step >= 100)
            step *= 10;
        return budget / step * step;
    }

    internal static MinionRanking? Select(MinionRankingResponse? response, long budget, DateTime now)
    {
        if (response == null || now - response.GeneratedAt >= MinionSetupCache.MaxAge)
            return null;
        return response.Minions?.FirstOrDefault(m => m.MissingRequirements?.Count == 0
            && m.Tier > 0 && double.IsFinite(m.CoinsPerDay) && m.CoinsPerDay > 0
            && m.SetupCost >= 0 && m.SetupCost <= budget
            // Match setup replacements. Recipe costs alone do not establish Slayer unlocks.
            && Tasks.MinionData.Minions.Any(data => data.Name == m.Name && data.Type != "Slayer"));
    }

    private static async Task<MinionRankingResponse> Load(IMinionApiAsync api, long budget)
    {
        using var timeout = new CancellationTokenSource(MinionSetupCache.CallTimeout);
        return await api.ApiMinionsBestGetAsync(offlineHours: MinionSetupCache.AwayHours,
            budget: budget, compaction: false, limit: 100, cancellationToken: timeout.Token);
    }
}
