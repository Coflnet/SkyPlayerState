using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>One placed minion as sent to the evaluation. <see cref="Id"/> is echoed in the answer.</summary>
public record MinionSetupQuery(string Id, string GeneratorTag, int Tier, string? Fuel, IReadOnlyList<string> Upgrades, string? Shipping);

/// <summary>A single change of fuel, upgrade or shipping item. <see cref="Recurring"/> items are used up, their running cost is already netted in the gain.</summary>
public record MinionSetupChange(
    string Kind, string Tag, string Name, string? Replaces, double ItemCost, double DeltaCoinsPerHour, double? PaybackHours, bool Recurring);

/// <summary>Another minion type at the tier of the current one that earns more with the same fuel, upgrades and hopper.</summary>
public record MinionReplacementChange(string Name, int Tier, double DeltaCoinsPerHour, double Cost, bool CostIsFloor, double PaybackHours);

/// <summary>The evaluation of one setup. Not <see cref="Known"/> means the minion is not in the data, there are no figures.</summary>
public record MinionSetupEstimate(
    string Id, bool Known, double? CoinsPerHour, IReadOnlyList<MinionSetupChange> Changes, IReadOnlyList<MinionReplacementChange> Replacements);

/// <summary>
/// The batch evaluation of placed minions (SkyApi <c>POST /api/minions/evaluate</c>), implemented by <see cref="ApiMinionSetupEvaluator"/>.
/// </summary>
public interface IMinionSetupEvaluator
{
    /// <summary>The estimates in any order, null when the evaluation is not available.</summary>
    Task<IReadOnlyList<MinionSetupEstimate>?> Evaluate(IReadOnlyList<MinionSetupQuery> setups, double awayHours, CancellationToken ct);
}
