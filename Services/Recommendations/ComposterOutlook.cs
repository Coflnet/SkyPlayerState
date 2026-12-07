using System;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// How long a composter reading lasts. The run time is derived: one compost every <see cref="BaseCycleSeconds"/> (10
/// minutes) divided by 1 + speed upgrade, each taking <see cref="BaseMatter"/> organic matter and <see cref="BaseFuel"/> fuel
/// less the cost reduction (the menu states the reduced amounts). This matches <c>ComposterService.GetBestFlip</c> (6 cycles
/// an hour). The first cycle uses the "Next Compost" countdown the menu shows while it runs
/// (<see cref="Composter.NextCompostAt"/>) instead of a guess. The 600 s base is confirmed by production samples of
/// 2026-12-07: "Next Compost: 00:10:00" in the menu of a composter whose upgrade menus (read minutes later) show speed 0%
/// and caps 40k/100k, the same as the menu (same player not proven, no player id in samples).
/// </summary>
/// <remarks>
/// UNVERIFIED: whether the meters already have the cost of the running compost taken off (cost at start) or lose it when it
/// finishes. With an observed countdown cost-at-start is assumed: the compost in progress is not part of the meters'
/// composts, so the last paid one finishes at <c>NextCompostAt + composts * cycle</c>. Without a countdown the old guess
/// (<c>SeenAt + composts * cycle</c>) can then be up to one cycle early. Two menu reads one cycle apart with the meters
/// and "Next Compost" shown settle it: a drop of one cost between the reads while the timer restarted means cost-at-start.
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
            return new ComposterOutlook(matter, fuel, HasObservedNext(composter) ? composter.NextCompostAt : composter.SeenAt, null, null);
        var cycle = CycleSecondsOf(composter);
        var dryAt = DryAtOf(composter, Math.Min(matter, fuel), cycle);
        return new ComposterOutlook(matter, fuel, dryAt, cycle, FullRuntimeOf(composter, matterCost, fuelCost, cycle));
    }

    /// <summary>
    /// With an observed countdown the compost in progress finishes at that time and every paid one needs one more cycle
    /// (cost taken at start, UNVERIFIED, see the type remarks); with none of them paid it is dry when that one is done.
    /// Without a usable observation (not running, or a countdown longer than a base cycle: a misread) every compost counts one cycle from the read time.
    /// </summary>
    private static DateTime DryAtOf(Composter composter, long composts, double cycle)
    {
        if (!HasObservedNext(composter))
            return composter.SeenAt.AddSeconds(composts * cycle);
        return composter.NextCompostAt.AddSeconds(composts * cycle);
    }

    /// <summary>The menu showed a countdown that fits within a cycle (the allowance covers the countdown rounding).</summary>
    private static bool HasObservedNext(Composter composter)
    {
        var wait = (composter.NextCompostAt - composter.SeenAt).TotalSeconds;
        return composter.NextCompostAt != default && wait >= 0 && wait <= BaseCycleSeconds + 1;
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
