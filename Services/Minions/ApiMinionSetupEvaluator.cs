using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.Api.Client.Model;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// <see cref="IMinionSetupEvaluator"/> on the generated SkyApi client (<c>POST /api/minions/evaluate</c>). Any failure (503 while
/// SkyApi has no prices, a timeout, a cancelled token, a bad answer) is null, which the cache remembers as a failed refresh; nothing is
/// thrown into the cache.
/// </summary>
public sealed class ApiMinionSetupEvaluator(IMinionApiAsync api, ILogger<ApiMinionSetupEvaluator> logger) : IMinionSetupEvaluator
{
    public async Task<IReadOnlyList<MinionSetupEstimate>?> Evaluate(IReadOnlyList<MinionSetupQuery> setups, double awayHours, CancellationToken ct)
    {
        if (setups.Count == 0)
            return [];
        try
        {
            var response = await api.ApiMinionsEvaluatePostAsync(Request(setups, awayHours), 0, ct);
            return response?.Setups?.Select(Map).ToList();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Minion setup evaluation failed, advice waits for the next refresh");
            return null;
        }
    }

    internal static MinionSetupRequest Request(IReadOnlyList<MinionSetupQuery> setups, double awayHours)
        => new() { Setups = setups.Select(Input).ToList(), AwayHours = awayHours };

    private static MinionSetupInput Input(MinionSetupQuery q)
        => new(q.Id, q.GeneratorTag, q.Tier, q.Fuel, q.Upgrades.ToList(), q.Shipping);

    internal static MinionSetupEstimate Map(MinionSetupResult result)
    {
        if (result.UnreliableFigure == true || result.UnpricedFuel == true || result.UnknownItems is { Count: > 0 })
            return new(result.Id, result.Known, null, [], []);
        return new(result.Id, result.Known, result.CoinsPerHour,
            (result.Options ?? []).Select(Map).ToList(),
            (result.Replacements ?? []).Select(Map).ToList());
    }

    private static MinionSetupChange Map(MinionSetupOption o)
        => new(o.Kind, o.Tag, o.Name, o.Replaces, o.ItemCost, o.DeltaCoinsPerHour, o.PaybackHours, o.Recurring);

    private static MinionReplacementChange Map(MinionReplacement r)
        => new(r.Name, r.Tier, r.DeltaCoinsPerHour, r.Cost, r.CostIsFloor, r.PaybackHours);
}
