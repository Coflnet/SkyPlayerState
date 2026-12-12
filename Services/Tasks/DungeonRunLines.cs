using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The per run view of a Catacombs floor (batch 4 audit, item 7): the measured runs per hour with the net per run, and an
/// estimate of the rate when the paid chest is only opened when it pays for itself. Informative lines only, the rate is
/// not changed by them.
/// </summary>
public static class DungeonRunLines
{
    /// <summary>
    /// Fewer runs per tracked hour than this are taken as an incomplete count (rows folded before the run counter was kept
    /// through row trimming hold the hours but not the runs), not as a real pace: no floor takes an hour per run.
    /// </summary>
    internal const double MinPlausibleRunsPerHour = 1;

    /// <summary>
    /// The modelled outcome of opening only profitable chests, per hour of runs at the measured pace.
    /// </summary>
    /// <param name="CoinsPerHour">estimated coins per hour</param>
    /// <param name="PaidShare">share of runs in which a chest was bought (observed)</param>
    /// <param name="SkippedShare">share of runs whose bought chest held no item worth its base cost (skipped)</param>
    /// <param name="OtherLootPerChest">value of a bought chest's other loot, lost when it is skipped</param>
    /// <param name="Items">items worth at least the base cost, most valuable first</param>
    internal sealed record ProfitableChestsEstimate(double CoinsPerHour, double PaidShare, double SkippedShare,
        double OtherLootPerChest, List<string> Items);

    private static string Price(double coins) => SimpleTaskFormatProvider.FormatPriceShort(coins);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Most chest spend per counted run or paid chest, in base costs of the floor's best chest. A run opens one chest (two
    /// with a key) and item surcharges average well below one base cost (M7: about 0.75M per run), so more spend than this
    /// means the counter is incomplete: hours folded before it was counted or kept hold the spend but not the count.
    /// </summary>
    internal const double MaxChestSpendInBaseCosts = 3;

    /// <summary>The lines of a floor estimate; empty without a plausible measured run rate.</summary>
    public static IEnumerable<TaskBreakdownLine> For(TaskEstimate estimate, long baseChestCost)
    {
        if (MeasuredRuns(estimate, baseChestCost) is not { } runs)
            return [];
        return new[] { PerRun(estimate, runs), ProfitableChestsOnly(estimate, runs, baseChestCost) }.Where(l => l != null);
    }

    /// <summary>
    /// The measured runs per hour; null when there is none, it is too low to be a complete count, or the chest spend per
    /// run is more than <see cref="MaxChestSpendInBaseCosts"/> base costs (runs missing from the count).
    /// </summary>
    internal static double? MeasuredRuns(TaskEstimate estimate, long baseChestCost)
    {
        if (estimate?.RunsPerHour is not { } runs || runs < MinPlausibleRunsPerHour)
            return null;
        if (baseChestCost > 0 && ChestCostPerHour(estimate) / runs > MaxChestSpendInBaseCosts * baseChestCost)
            return null;
        return runs;
    }

    /// <summary>Coins per hour spent opening chests (a positive amount), from the DUNGEON_CHEST_COST cost row.</summary>
    internal static double ChestCostPerHour(TaskEstimate estimate)
        => -(estimate.Drops ?? []).Where(d => d.ItemTag == PseudoItems.DUNGEON_CHEST_COST).Sum(d => d.ContributionPerHour);

    /// <summary>
    /// The saturation factor of the headline (<see cref="TaskEstimate.CoinsPerHour"/> over the raw rate), in (0, 1]: the
    /// drop rows the chest model reads are not saturated, the headline it is added to is.
    /// </summary>
    internal static double Saturation(TaskEstimate estimate)
    {
        if (estimate.RawCoinsPerHour == 0)
            return 1;
        var factor = estimate.CoinsPerHour / estimate.RawCoinsPerHour;
        return factor is > 0 and <= 1 ? factor : 1;
    }

    /// <summary>"Per run: 1.6M net at 11.5 runs/h measured, after 1.7M of chest costs (1.1 paid chests) per run".</summary>
    internal static TaskBreakdownLine PerRun(TaskEstimate estimate, double runs)
    {
        var net = estimate.CoinsPerHour / runs;
        var chestCost = ChestCostPerHour(estimate);
        var chests = estimate.PaidChestsPerHour is > 0 and var paid ? Invariant($" ({paid / runs:0.##} paid chests)") : "";
        var costs = chestCost > 0 ? Invariant($", after {Price(chestCost / runs)} of chest costs{chests} per run") : "";
        return new TaskBreakdownLine
        {
            Key = "per_run", Label = "Per run", CoinsPerHour = estimate.CoinsPerHour,
            Note = Invariant($"Per run: {Price(net)} net at {runs:0.#} runs/h measured") + costs
        };
    }

    /// <summary>
    /// "Opening only profitable chests: ~X/h at this run pace (observed Y/h)", see <see cref="EstimateProfitableChests"/>
    /// for the model. Null without a chest cost, a known base cost or a measured run rate.
    /// </summary>
    internal static TaskBreakdownLine ProfitableChestsOnly(TaskEstimate estimate, double runs, long baseChestCost)
    {
        if (EstimateProfitableChests(estimate, runs, baseChestCost) is not { } model)
            return null;
        return new TaskBreakdownLine
        {
            Key = "profitable_chests", Label = "Only profitable chests", CoinsPerHour = model.CoinsPerHour, Items = model.Items,
            Note = Invariant($"Opening only profitable chests: ~{Price(model.CoinsPerHour)}/h at this run pace (observed {Price(estimate.CoinsPerHour)}/h).")
                + Invariant($" Estimate: the bought chest is skipped in the {model.SkippedShare:0%} of runs where it holds no item worth its {Price(baseChestCost)} base cost,")
                + Invariant($" losing its other loot ({Price(model.OtherLootPerChest)}); item surcharges on the chest price and the free chest's loot are not counted")
        };
    }

    /// <summary>
    /// The observed rate plus what skipping the unprofitable paid chests saves. The aggregates hold no per chest data (loot
    /// and chest costs are summed per period), so the chest a drop came from is approximated:
    /// <list type="bullet">
    /// <item>q, the share of runs with a bought chest: paid chests per run (DUNGEON_PAID_CHEST), or while that count is
    /// missing the chest spend over one base cost per run; at most 1.</item>
    /// <item>A drop whose price is at least the base cost of the floor's best chest is a reason to open that chest: those
    /// chests are bought in both strategies, so their surcharges cancel. P = such drops per run, at most q.</item>
    /// <item>All other loot F is spread evenly over the bought chests (loot from secrets and mobs included, which makes
    /// the saving smaller, not larger).</item>
    /// <item>In the other q - P runs the chest is skipped: base cost saved, F lost, the free chest's loot not counted.</item>
    /// <item>The saving is saturated like the headline it is added to (<see cref="Saturation"/>).</item>
    /// </list>
    /// Null when the floor's base cost or the chest spend is unknown, or when skipping saves nothing (the other loot alone
    /// pays for the chest).
    /// </summary>
    internal static ProfitableChestsEstimate EstimateProfitableChests(TaskEstimate estimate, double runs, long baseChestCost)
    {
        var chestCost = ChestCostPerHour(estimate);
        if (baseChestCost <= 0 || runs <= 0 || chestCost <= 0)
            return null;
        var paidShare = PaidShare(estimate.PaidChestsPerHour, chestCost, runs, baseChestCost);
        var loot = Loot(estimate);
        var worthIt = loot.Where(d => d.PriceEach >= baseChestCost).OrderByDescending(d => d.PriceEach).ToList();
        var reasonShare = Math.Min(paidShare, worthIt.Sum(d => d.RatePerHour) / runs);
        var otherLoot = loot.Where(d => d.PriceEach < baseChestCost).Sum(d => d.ContributionPerHour) / runs / paidShare;
        var skippedShare = paidShare - reasonShare;
        var savedPerHour = skippedShare * Math.Max(0, baseChestCost - otherLoot) * runs * Saturation(estimate);
        if (savedPerHour <= 0)
            return null;
        return new ProfitableChestsEstimate(estimate.CoinsPerHour + savedPerHour, paidShare, skippedShare, otherLoot,
            worthIt.Select(d => d.ItemTag).ToList());
    }

    /// <summary>
    /// Share of runs with a bought chest, in (0, 1]: counted paid chests when the count is plausible, else the spend over
    /// one base cost. A count whose chests would each have cost more than <see cref="MaxChestSpendInBaseCosts"/> base costs
    /// misses chests (folded before DUNGEON_PAID_CHEST existed) and is not used.
    /// </summary>
    internal static double PaidShare(double? paidChestsPerHour, double chestCostPerHour, double runs, long baseChestCost)
    {
        var bySpend = chestCostPerHour / (runs * baseChestCost);
        var counted = paidChestsPerHour is > 0 and var paid
            && chestCostPerHour / paid <= MaxChestSpendInBaseCosts * baseChestCost ? paid / runs : bySpend;
        return Math.Min(1, counted);
    }

    private static List<TaskDropRate> Loot(TaskEstimate estimate)
        => (estimate.Drops ?? []).Where(d => d.RatePerHour > 0 && d.ContributionPerHour > 0 && !PseudoItems.IsPseudo(d.ItemTag)).ToList();
}
