using System;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// How long a composter reading lasts. The menu has no production timer, so the run time is derived: one compost every
/// <see cref="BaseCycleSeconds"/> (10 minutes) divided by 1 + speed upgrade, each taking <see cref="BaseMatter"/> organic
/// matter and <see cref="BaseFuel"/> fuel less the cost reduction (the menu states the reduced amounts). This matches
/// <c>ComposterService.GetBestFlip</c> (6 cycles an hour).
/// </summary>
/// <remarks>
/// <see cref="DryAt"/> can be up to one cycle early: the meters already have the cost of the compost in progress taken off.
/// </remarks>
/// <param name="MatterComposts">Composts the stored organic matter pays for.</param>
/// <param name="FuelComposts">Composts the stored fuel pays for.</param>
/// <param name="DryAt">When the last paid compost is done; the read time when nothing is left.</param>
/// <param name="CycleSeconds">Seconds per compost; null when the speed upgrade was never read (only possible with nothing left).</param>
/// <param name="FullRuntime">How long a composter filled to both caps runs; null when unknown.</param>
public sealed record ComposterOutlook(long MatterComposts, long FuelComposts, DateTime DryAt, double? CycleSeconds, TimeSpan? FullRuntime)
{
    public const double BaseCycleSeconds = 600;
    public const int BaseMatter = 4000, BaseFuel = 2000;

    public long Composts => Math.Min(MatterComposts, FuelComposts);
    public bool NeedsMatter => MatterComposts <= FuelComposts;
    public bool NeedsFuel => FuelComposts <= MatterComposts;

    /// <summary>Composts of margin after the first resource runs out within which the other one is refilled on the same visit.</summary>
    public const int TopUpMarginComposts = 2;
    /// <summary>A resource below this share of its cap is refilled on the same visit.</summary>
    public const double TopUpShare = 0.25;

    /// <summary>Matter is refilled this visit: it runs out first, shortly after the other, or is low when the composter runs dry.</summary>
    public bool FillsMatter(Composter composter)
        => NeedsMatter || MatterComposts <= Composts + TopUpMarginComposts
            || IsLow(LeftAtDry(composter.MatterStored, MatterCost(composter)), composter.MatterCap);

    /// <summary>Fuel is refilled this visit: it runs out first, shortly after the other, or is low when the composter runs dry.</summary>
    public bool FillsFuel(Composter composter)
        => NeedsFuel || FuelComposts <= Composts + TopUpMarginComposts
            || IsLow(LeftAtDry(composter.FuelStored, FuelCost(composter)), composter.FuelCap);

    /// <summary>What is left of a resource when the paid composts are done, the moment the refill is due.</summary>
    private long LeftAtDry(int stored, int costPerCompost) => stored - Composts * costPerCompost;

    private static bool IsLow(long left, int cap) => cap > 0 && left < cap * TopUpShare;

    /// <summary>
    /// The outlook of a reading; null when the run time cannot be told: compost is still paid for but the speed
    /// upgrade was never read (<paramref name="upgradesKnown"/> false).
    /// </summary>
    public static ComposterOutlook Of(Composter composter, bool upgradesKnown)
    {
        var matterCost = MatterCost(composter);
        var fuelCost = FuelCost(composter);
        var matter = composter.MatterStored / matterCost;
        var fuel = composter.FuelStored / fuelCost;
        if (!upgradesKnown && Math.Min(matter, fuel) > 0)
            return null;
        if (!upgradesKnown)
            return new ComposterOutlook(matter, fuel, composter.SeenAt, null, null);
        var cycle = CycleSecondsOf(composter);
        var dryAt = composter.SeenAt.AddSeconds(Math.Min(matter, fuel) * cycle);
        return new ComposterOutlook(matter, fuel, dryAt, cycle, FullRuntimeOf(composter, matterCost, fuelCost, cycle));
    }

    public static int MatterCost(Composter composter)
        => composter.MatterPerCompost > 0 ? composter.MatterPerCompost : Reduced(BaseMatter, composter.CostReductionPercent);

    public static int FuelCost(Composter composter)
        => composter.FuelPerCompost > 0 ? composter.FuelPerCompost : Reduced(BaseFuel, composter.CostReductionPercent);

    public static double CycleSecondsOf(Composter composter) => BaseCycleSeconds / (1 + Math.Max(composter.SpeedPercentIncrease, 0) / 100.0);

    private static int Reduced(int baseCost, int reductionPercent) => (int)Math.Round(baseCost * (1 - Math.Clamp(reductionPercent, 0, 90) / 100.0));

    private static TimeSpan? FullRuntimeOf(Composter composter, int matterCost, int fuelCost, double cycle)
    {
        if (composter.MatterCap <= 0 || composter.FuelCap <= 0)
            return null;
        var composts = Math.Min(composter.MatterCap / matterCost, composter.FuelCap / fuelCost);
        return composts <= 0 ? null : TimeSpan.FromSeconds(composts * cycle);
    }
}
