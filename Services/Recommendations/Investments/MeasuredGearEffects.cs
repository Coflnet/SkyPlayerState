using System.Collections.Generic;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services.Gear;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>The measured within-player modifier effects of a task (<see cref="GearModifierEffects"/>), already in memory.</summary>
public interface IMeasuredGearEffects
{
    /// <summary>Empty for an unknown task or before the first derivation.</summary>
    IReadOnlyList<GearModifierEffect> For(string taskName);
}

/// <summary>
/// Reads the effects of the last hourly derivation of <see cref="GearModelService"/> (each pod derives its own copy): no store
/// read per evaluation. The effects are the published ones (at least <see cref="GearModelOptions.MinPlayers"/> players, ratios
/// rounded below 5 players). Without the gear model service (not registered) there are no effects.
/// </summary>
public class GearModelMeasuredEffects(GearModelService? models) : IMeasuredGearEffects
{
    public IReadOnlyList<GearModifierEffect> For(string taskName)
    {
        if (models == null)
            return [];
        var name = models.CanonicalTaskName(taskName) ?? taskName;
        return models.GetMeasured(name)?.Effects ?? [];
    }
}
