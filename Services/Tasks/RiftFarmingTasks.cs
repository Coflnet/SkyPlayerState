using System;
using System.Collections.Generic;
using System.Linq;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

public abstract class RiftFarmingTask : MethodTask
{
    protected abstract string Product { get; }
    protected abstract double FastYieldPerHour { get; }
    protected override string Category => "Rift";
    protected override HashSet<string> Locations => ["Rift"];
    protected override HashSet<string> DetectionItems => [Product];
    // https://hypixelskyblock.minecraft.wiki/w/Travel_Scroll_to_The_Rift
    protected override string WarpCommand => "/warp rift";

    // https://hypixelskyblock.minecraft.wiki/w/Rift_Dimension
    // Budget one paid Dimensional Infusion per active hour. Free infusions and a Rift Prism waive this cost.
    // One entry an hour assumes Rift time upgraded close to an hour: the base is 8 minutes, so an unupgraded player pays
    // for several entries in the same hour.
    protected override List<MethodDrop> FormulaCosts => [new("GRAND_EXP_BOTTLE", 32)];
    protected override bool ScaleCostsByOutput => false;

    // A mass craft can arrive in seconds even though farming the materials took much longer.
    protected override TimeSpan MinimumPeriodDurationFor(Period period)
        => TimeSpan.FromHours(Math.Max(0, period.ItemsCollected?.GetValueOrDefault(Product) ?? 0) / FastYieldPerHour);

    // Each distinct batch represents separately gathered materials even when players craft them close together.
    internal override double WorkHours(IEnumerable<Period> periods)
        => periods.Sum(period => EffectiveDuration(period).TotalHours);

    // A positive export alongside a market purchase can be a purchase delayed across a location change.
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items)
        => items.Any(item => item.Value > 0 && PseudoItems.IsPurchase(item.Key));

    protected const string RiftEntry =
        "Enter the Wizard Portal in the Hub's Wizard Tower, or use /warp rift once you have unlocked the travel scroll. ";
}

public class RiftExportableCarrotsTask : RiftFarmingTask
{
    // Not published until players track hours here: the formula's 1,536/h for one player is more than the ~1,050/h the
    // whole bazaar absorbs, and no tracked session has confirmed any rate (batch-4 audit, 2026-12). Once tracked hours
    // pass the estimator's contributor gate the measured rate is published, without this formula as a prior.
    protected override bool PublishFormulaOnly => false;
    protected override string MethodName => "Exportable Carrots";
    protected override string Where => "Half-Eaten Cave";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Exportable_Carrots";
    protected override string Product => "EXPORTABLE_CARROTS";

    // https://hypixel.net/threads/hypixel-skyblock-0-27-1-chocolate-factory-improvements-qol-changes-and-more.6147732/
    // Halving the Nearly-Whole Carrot requirement could double the older measured rate of 2,048/h.
    protected override double FastYieldPerHour => 4_096;

    // https://hypixel.net/threads/rift-mmm-guide.5750673/ measured 8 stacks in 15 minutes.
    // Budget 24 stacks/h to leave time to gather both cruxes and transfer the finished stacks.
    protected override List<MethodDrop> FormulaDrops => [new(Product, 1_536)];
    // Village Plaza access (Chicken N Egg and Mirrorverse Timecharms) and Half-Eaten Carrot Collection III gate the recipe as
    // well. No requirement kind or profile field covers Rift areas or collection tiers, so like other collection unlocks
    // (Flint Collection II, Netherrack Collection IV) they are named in the how-to; the Horsezooka is an item.
    protected override List<RequiredItem> RequiredItems =>
        [new() { ItemTag = "HORSEZOOKA", Reason = "From Cowboy Nick in Village Plaza (needs the Chicken N Egg and Mirrorverse Timecharms); clears the hay so a rabbit can reach the carrots" }];
    protected override string HowTo => RiftEntry
        + "Each Rift visit ends when your Rift Time runs out (8 minutes at the start, more with Rift Time upgrades), and Village Plaza only lets you in with at least 8 minutes left, so upgrade Rift Time before you farm this for longer. "
        + "Village Plaza needs the Chicken N Egg and Mirrorverse Timecharms. Cowboy Nick there gives you the Horsezooka, required for this method. "
        + "In Half-Eaten Cave shoot horses with the Horsezooka to clear the hay, which regrows and can squash you, and lead a rabbit to the carrots to collect Half-Eaten Carrots. "
        + "You need Half-Eaten Carrot Collection III for the recipe: craft 80 Half-Eaten Carrots into one Nearly-Whole Carrot (Collection I). "
        + "Combine it with one Scribe Crux, dropped by Scribes near the plaza, and one Volt Crux, dropped by Volts in Dreadfarm, to craft 64 Exportable Carrots. "
        + "Give Inverted Sirius a Stability Elixir once (from Argofay Serialbather in the Shifted Tavern) to unlock the Rift Transfer Chest. "
        + "Put the stacks in it, retrieve them in the Hub, and sell them on the Bazaar.";
}

public class WiltedBerberisFarmingTask : RiftFarmingTask
{
    // Hidden until real sessions exist: the 48h export had no qualifying session, only 6 batch periods. The 294k snapshot
    // price was a single AH listing; sales sat around a 150k median and the AH absorbs about 30 bunches an hour, so a
    // published 40/h seed would price more than the market takes. Hidden only stops publishing: batches still fold here.
    protected override bool Hidden => true;
    protected override string MethodName => "Wilted Berberis Farming";
    protected override string Where => "Dreadfarm";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Wilted_Berberis_Bunch";
    protected override string Product => "WILTED_BERBERIS_BUNCH";

    // https://hypixel.net/threads/money-making-methods.5604595/ implies ~75 bunches/h at the quoted price.
    protected override double FastYieldPerHour => 80;

    // Production mixed 15 bunches with 63 Living Metal Hearts. A ring's worth of hearts at four per bunch
    // makes snake mining the higher-value activity at the observed export prices.
    // https://hypixelskyblock.minecraft.wiki/w/Bluetooth_Ring
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items)
    {
        var hearts = items.GetValueOrDefault("METAL_HEART");
        return base.IsForeignPeriod(items) || (hearts >= 32 && hearts >= 4L * items.GetValueOrDefault(Product));
    }

    // https://hypixel.net/threads/money-making-strat.6068497/ reports ~11M coins/h; at the ~150k sales median that is ~73 bunches/h.
    // https://hypixel.net/threads/money-making-methods.5604595/ reports 15M/h at 200k per bunch, or ~75/h.
    // The AH absorbs only about 30 bunches an hour at ~150k, so the seed stays at 40/h (about 6M/h gross at 150k), not the
    // guides' farming speed; the snapshot's 294k is one listing, not the sale price.
    protected override List<MethodDrop> FormulaDrops => [new(Product, 40)];
    protected override string HowTo => RiftEntry
        + "Each Rift visit ends when your Rift Time runs out (8 minutes at the start, more with Rift Time upgrades). "
        + "Secure the Supreme Timecharm to open Dreadfarm and get the Wand of Farming from Shania there. Harvest the dead bushes with purple particles, "
        + "then follow the particles to the next bush. At Wilted Berberis Collection I, craft each 20 Wilted Berberis into a bunch. "
        + "Give Inverted Sirius a Stability Elixir once (from Argofay Serialbather in the Shifted Tavern) to unlock the Rift Transfer Chest. "
        + "Put the bunches in it, retrieve them in the Hub, and list them on the Auction House.";
}
