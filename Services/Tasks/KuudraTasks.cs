using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

public abstract class BaseKuudraTask : MethodTask
{
    protected override string Category => "Kuudra";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Kuudra";
    protected override string ActionUnit => "runs";
    // https://hypixelskyblock.minecraft.wiki/w/Travel_Scrolls
    protected override string WarpCommand => "/warp isle";
    private const string SkullStep = "Walk to the Forgotten Skull on the Crimson Isle. With MVP+ and the scroll that drops from Kuudra, /warp kuudra is a shortcut.";
    protected override List<TaskStep> Steps => WithSkullStep(base.Steps);

    private static List<TaskStep> WithSkullStep(List<TaskStep> steps)
    {
        var warp = steps.FindIndex(s => s.OnClick == "/warp isle");
        steps.Insert(warp + 1, new TaskStep { Text = SkullStep });
        for (var i = 0; i < steps.Count; i++)
            steps[i].Number = i + 1;
        return steps;
    }
    /// <summary>Kuudra tier this task covers, 1 (Basic) to 5 (Infernal); 0 for tasks not tied to one tier.</summary>
    protected virtual int KuudraTier => 0;
    protected override IEnumerable<TaskBreakdownLine> BreakdownLinesFor(TaskEstimate estimate, MayorSnapshot mayor)
        => KuudraTier > 0 ? [BreakdownLines.PerRunHour(estimate)] : [];
    /// <summary>Reputation with either Crimson Isle faction needed to start a tier (Basic needs none).</summary>
    private static readonly int[] ReputationPerTier = [0, 1_000, 3_000, 7_000, 12_000];

    /// <summary>
    /// Source: https://hypixelskyblock.minecraft.wiki/w/Kuudra. Kuudra is on the Crimson Isle (Combat 22). Each tier
    /// opens when the previous one is cleared; Hot, Burning, Fiery and Infernal also need 1,000 / 3,000 / 7,000 /
    /// 12,000 reputation in either faction (the higher of the two counts).
    /// </summary>
    protected override List<TaskRequirement> Requirements
    {
        get
        {
            var requirements = new List<TaskRequirement> { TaskRequirement.Skill("combat", 22) };
            if (KuudraTier > 1)
            {
                requirements.Add(TaskRequirement.KuudraTier(KuudraTier - 1));
                requirements.Add(TaskRequirement.KuudraReputation(ReputationPerTier[KuudraTier - 1]));
            }
            return requirements;
        }
    }
    // Current reward shards have named SHARD_* tags; no generic ATTRIBUTE_SHARD price/rate is meaningful.
    // A Kuudra tier zone ("Kuudra's Hollow (T1)".."(T5)") is a dedicated instance - it can only ever
    // mean that one tier, so a couple of essence/attribute shard items is already unambiguous
    // evidence, unlike a shared open-world zone. See DungeonTasks.BaseDungeonTask for the same idea.
    protected override int MinLocationOnlyItems => 1;
    // the paid chest's loot; its shard is a named SHARD_* tag of any kind, declared by family
    protected override HashSet<string> RareDrops => DeclaredLoot.KuudraChest;
    protected override bool DeclaresDropFamily(string tag) => tag.StartsWith("SHARD_", StringComparison.Ordinal);
    /// <summary>
    /// Consumables a run burns (production: 104 h of T5 periods consumed 47k Toxic Arrow Poison, Twilight Arrow Poison,
    /// Magma Arrow Bundles and Kismet Feathers for paid chest rerolls) and the Kuudra keys. How much depends on the
    /// player's class and bow, so they have no formula rate; a positive count of one is a supply, not loot (a key gained
    /// is bought or fished, see KuudraRewardAttribution). <see cref="PseudoItems.KUUDRA_PAID_CHEST"/> counts the confirmed
    /// paid chest opens for <see cref="ScaledFormulaCost"/>, worth nothing itself.
    /// </summary>
    protected override HashSet<string> ObservedCostItems =>
    [
        "TOXIC_ARROW_POISON", "TWILIGHT_ARROW_POISON", "ARROW_BUNDLE_MAGMA", "KISMET_FEATHER", PseudoItems.KUUDRA_PAID_CHEST,
        .. KuudraKeyCost.KeyTags
    ];
    /// <summary>
    /// Kuudra Teeth one paid chest gives on average (every tier has them, 0 for the tier-less claims task): the paid chest's
    /// guaranteed teeth plus the expected teeth of its rolled slots. A tier declares the paid chest's guaranteed loot in its
    /// <see cref="FormulaDrops"/> (<see cref="PaidChestFormulaDrops"/>) and charges the key in the formula baseline.
    /// <para>
    /// Every tooth comes from the paid chest: the free chest holds only Crimson Essence (wiki Kuudra loot tables), so the
    /// teeth of a claim count paid chests whether or not the free chest was looted too. 1 / 1 / 2 / 2 / 3 guaranteed (wiki
    /// Kuudra_Teeth, checked 2026-11-28; production 2026-11-21..28: the most common nonzero teeth of single armor piece
    /// claims are 1 / 1 / 2 / 2, n = 29 / 63 / 13 / 10) plus the rolled teeth (wiki Kuudra: Burning 5 at 6.87%, Fiery 5 at
    /// 5.7% and 25 at 0.57%).
    /// </para>
    /// </summary>
    protected virtual double TeethPerPaidChest => 0;
    /// <summary>
    /// Crimson Essence the paid chest guarantees, credited for the estimated chests whose essence the counts lack, see
    /// <see cref="UnseenGuaranteedLoot"/>. Sources (checked 2026-11-28): Phantom-Addons KuudraLootTables 80 / 200 / 400 /
    /// 1,000 / 2,000, LoliCatis sky-guide kuudra.txt 80 / 200 / 400 / 800 / 2,000, the wiki only Infernal's 2,000. Where they
    /// disagree the lower value counts (Fiery 800): the credit adds revenue nobody observed. Production showed 250 for one
    /// confirmed Hot open (an essence bonus, or a higher base); 200 stays the conservative value.
    /// </summary>
    protected virtual double PaidChestEssence => 0;
    /// <summary>
    /// Kraken Shards the paid chest guarantees: 1 per tier by both trackers, but Fiery 1.25 (1-2) by both, Infernal 1-2 by
    /// the wiki, 1.25 by Phantom-Addons, 1.5 by LoliCatis and 1 by vexo's INFERNAL_GUARANTEED_DROPS; 1 everywhere, the lower
    /// value. Never seen in the counts (0 SHARD_KRAKEN in 3,733 Kuudra tier periods, 2026-11-21..28), so an estimated
    /// chest's shard is always credited.
    /// </summary>
    private const double PaidChestKrakenShards = 1;

    /// <summary>
    /// Formula drops of one paid chest and one free chest (<paramref name="freeChestEssence"/>) per run. Teeth first: they
    /// are the cost reference.
    /// </summary>
    protected List<MethodDrop> PaidChestFormulaDrops(double freeChestEssence) =>
    [
        new("KUUDRA_TEETH", TeethPerPaidChest * ActionsPerHour),
        new("ESSENCE_CRIMSON", (PaidChestEssence + freeChestEssence) * ActionsPerHour),
        new("SHARD_KRAKEN", PaidChestKrakenShards * ActionsPerHour)
    ];
    /// <summary>
    /// The formula baseline's key, one per run. Observed data is charged per paid chest instead, see
    /// <see cref="ScaledFormulaCost"/>.
    /// </summary>
    protected override List<MethodDrop> FormulaCosts =>
        KuudraKeyCost.OfTier(KuudraTier) is { } key ? [new(key.Tag, ActionsPerHour)] : [];

    /// <summary>
    /// The keys of this tier's paid chests in <paramref name="itemCounts"/> (absolute counts over the window, or per hour
    /// rates with <paramref name="hours"/> = 1):
    /// <list type="bullet">
    /// <item>A chest whose key Hypixel bought on opening (<see cref="PseudoItems.KUUDRA_PAID_CHEST"/>, see
    /// DungeonRewardListener) booked its coins as <see cref="PseudoItems.DUNGEON_CHEST_COST"/>. While the caller values that
    /// cost (with <see cref="TaskRateOptions.FullValueRates"/>) only the chest's materials are charged here, otherwise also
    /// its booked coins.</item>
    /// <item>A key taken from the inventory (a negative key count) is charged in full: soulbound, it has no market price.</item>
    /// <item>The paid chests the teeth stand for (<see cref="TeethPerPaidChest"/>; teeth come with the claimed loot whether
    /// or not the open was confirmed) beyond those two are charged in full, less the guaranteed loot the counts lack for
    /// them (<see cref="UnseenGuaranteedLoot"/>). The result is negative when that loot is worth more than the keys.</item>
    /// </list>
    /// </summary>
    public override double ScaledFormulaCost(Dictionary<string, double> itemCounts, double hours, Func<string, double> priceOf)
        => FormulaCostLines(itemCounts, hours, priceOf).Sum(l => l.Value);

    /// <summary>
    /// The cost of <see cref="ScaledFormulaCost"/> by tag: the key line holds every key charged in full plus the confirmed
    /// opens' materials, less the unseen guaranteed loot credited (a line worth nothing is no cost); the booked coins are the
    /// chest cost pseudo tag.
    /// </summary>
    internal override List<CostLine> FormulaCostLines(Dictionary<string, double> itemCounts, double hours, Func<string, double> priceOf)
    {
        var key = KuudraKeyCost.OfTier(KuudraTier);
        if (key == null || hours <= 0 || itemCounts == null)
            return [];
        var confirmed = Math.Max(0, -itemCounts.GetValueOrDefault(PseudoItems.KUUDRA_PAID_CHEST));
        var fromInventory = Math.Max(0, -itemCounts.GetValueOrDefault(key.Tag));
        var unconfirmed = Math.Max(0, Math.Min(EstimatedPaidChests(itemCounts), MaxPaidChests(hours)) - confirmed - fromInventory);
        var materials = KuudraKeyCost.MaterialValue(key, priceOf);
        var fullKeys = (fromInventory + unconfirmed) * (key.Coins + materials);
        var unseenLoot = UnseenGuaranteedLoot(itemCounts, confirmed + fromInventory + unconfirmed, unconfirmed, priceOf);
        var booked = UnvaluedBookedCoins(itemCounts, key, confirmed, priceOf);
        return
        [
            new CostLine(key.Tag, fromInventory + unconfirmed + confirmed, fullKeys + confirmed * materials - unseenLoot),
            new CostLine(PseudoItems.DUNGEON_CHEST_COST, booked, booked)
        ];
    }

    /// <summary>
    /// Value of the guaranteed paid chest loot of the <paramref name="unconfirmed"/> chests that the counts lack. Essence goes
    /// to the essence storage and DungeonRewardListener books it only for an open it saw (a confirmed one, a key from the
    /// inventory, a "PAID CHEST REWARDS" line); the Kraken Shard never reaches the counts. All <paramref name="chests"/>
    /// should have booked their guaranteed amount: what is missing of it is credited, at most the unconfirmed chests'
    /// share, so a confirmed open's booked essence is never credited twice. Free chest essence in the counts lowers the
    /// credit too, which errs low. Priced like the key materials: an unpriced item adds nothing.
    /// </summary>
    private double UnseenGuaranteedLoot(Dictionary<string, double> itemCounts, double chests, double unconfirmed,
        Func<string, double> priceOf)
    {
        var essence = UnseenCount(itemCounts, "ESSENCE_CRIMSON", PaidChestEssence, chests, unconfirmed);
        var shards = UnseenCount(itemCounts, "SHARD_KRAKEN", PaidChestKrakenShards, chests, unconfirmed);
        return essence * KuudraKeyCost.PositivePrice(priceOf, "ESSENCE_CRIMSON")
            + shards * KuudraKeyCost.PositivePrice(priceOf, "SHARD_KRAKEN");
    }

    /// <summary>The guaranteed <paramref name="tag"/> of <paramref name="chests"/> not in the counts, at most the unconfirmed chests'.</summary>
    private static double UnseenCount(Dictionary<string, double> itemCounts, string tag, double perChest, double chests,
        double unconfirmed)
    {
        var booked = Math.Max(0, itemCounts.GetValueOrDefault(tag));
        return Math.Clamp(chests * perChest - booked, 0, unconfirmed * perChest);
    }

    /// <summary>
    /// The most paid chests <paramref name="hours"/> of a player's time can hold: one per run at twice the formula's run
    /// rate. Teeth also reach the counts without a paid chest open (2026-11-28: 2,000 teeth over 4.5 h of T5 charged 625
    /// keys, -190 M/h), so their estimate never charges more chests than runs.
    /// </summary>
    private double MaxPaidChests(double hours) => 2 * ActionsPerHour * hours;

    private double EstimatedPaidChests(Dictionary<string, double> itemCounts)
        => Math.Max(0, itemCounts.GetValueOrDefault("KUUDRA_TEETH")) / TeethPerPaidChest;

    /// <summary>
    /// The coins booked for the confirmed opens when the caller values the chest cost at 0 (rate mode off): at most the
    /// highest price a confirmed key may have cost, so a stray dungeon chest cost in the counts is not charged.
    /// </summary>
    private static double UnvaluedBookedCoins(Dictionary<string, double> itemCounts, KuudraKeyCost.KeyPrice key,
        double confirmed, Func<string, double> priceOf)
    {
        if (confirmed <= 0 || priceOf(PseudoItems.DUNGEON_CHEST_COST) > 0)
            return 0;
        var booked = Math.Max(0, -itemCounts.GetValueOrDefault(PseudoItems.DUNGEON_CHEST_COST));
        return Math.Min(booked, confirmed * key.MaxCoins);
    }
    /// <summary>The breakdowns price this tier's keys like the rate does, see <see cref="KuudraKeyCost"/>.</summary>
    protected override double CostPriceOf(string tag, Dictionary<string, float> prices)
        => KuudraKeyCost.WithKeyValues(t => prices.GetValueOrDefault(t, 0))(tag);
    protected override List<RequiredItem> RequiredItems => [
        new() { ItemTag = "AURORA_CHESTPLATE", Reason = "Mage armor for Hyperion clears; use Terror for bow damage" },
        new() { ItemTag = "HYPERION", Reason = "Weapon" }
    ];
    protected override List<DropEffect> Effects => [
        new() { Name = "Crimson Essence multiplier", Description = "Higher tier drops more essence per run", EstimatedMultiplier = 1.0 },
        new() { Name = "Party size", Description = "Full party of 4 speeds up runs significantly", EstimatedMultiplier = 1.5 }
    ];
}

// Bare "Kuudra"/"Kuudra's Hollow" deliberately removed from every tier below: neither ever occurs
// on the real scoreboard (verified against production logs), and the bare island-level name matched
// EVERY tier's periods via SkyblockZones.Matches' island fallback - the same "every floor matches
// every dungeon task" bug as DungeonTasks.cs. See SkyblockZones.cs for the real per-tier zone
// strings ("Kuudra's Hollow (T1)" etc.) each tier now matches instead.
public class KuudraT1Task : BaseKuudraTask
{
    protected override string MethodName => "Kuudra T1";
    protected override int KuudraTier => 1;
    protected override HashSet<string> Locations => ["Kuudra's Hollow (T1)"];
    /// <summary>Paid chest loot, see <see cref="BaseKuudraTask.TeethPerPaidChest"/>; free chest essence: wiki Kuudra, Basic 1 or 2 (average).</summary>
    protected override List<MethodDrop> FormulaDrops => PaidChestFormulaDrops(1.5);
    protected override double TeethPerPaidChest => 1;
    protected override double PaidChestEssence => 80;
    protected override double ActionsPerHour => 12;
    protected override string HowTo => "Have Elle take you to Kuudra Basic (T1) from the Forgotten Skull on the Crimson Isle. Fish up supply crates with a lava rod, build and fuel the ballista, then fire at Kuudra. A matching Kuudra Key opens the paid chest; compare its cost with the loot.";
}
public class KuudraT2Task : BaseKuudraTask
{
    protected override string MethodName => "Kuudra T2";
    protected override int KuudraTier => 2;
    protected override HashSet<string> Locations => ["Kuudra's Hollow (T2)"];
    /// <summary>Paid chest loot, see <see cref="BaseKuudraTask.TeethPerPaidChest"/>; free chest essence: wiki Kuudra, Hot 14, 18 or 22 (average).</summary>
    protected override List<MethodDrop> FormulaDrops => PaidChestFormulaDrops(18);
    protected override double TeethPerPaidChest => 1;
    protected override double PaidChestEssence => 200;
    protected override double ActionsPerHour => 10;
    protected override string HowTo => "Queue for Kuudra Hot (T2). Needs Basic cleared and 1,000 reputation; better gear than T1 is recommended, drops more Crimson Essence.";
}
public class KuudraT3Task : BaseKuudraTask
{
    protected override string MethodName => "Kuudra T3";
    protected override int KuudraTier => 3;
    protected override HashSet<string> Locations => ["Kuudra's Hollow (T3)"];
    /// <summary>Paid chest loot, see <see cref="BaseKuudraTask.TeethPerPaidChest"/>; free chest essence: wiki Kuudra, Burning 25 or 30 (average).</summary>
    protected override List<MethodDrop> FormulaDrops => PaidChestFormulaDrops(27.5);
    protected override double TeethPerPaidChest => 2.34; // 2 + 5 at 6.87%
    protected override double PaidChestEssence => 400;
    protected override double ActionsPerHour => 8;
    protected override string HowTo => "Queue for Kuudra Burning (T3). Needs Hot cleared and 3,000 reputation. Coordinate supplies, construction and the stun/damage phases with your party.";
}
public class KuudraT4Task : BaseKuudraTask
{
    protected override string MethodName => "Kuudra T4";
    protected override int KuudraTier => 4;
    protected override HashSet<string> Locations => ["Kuudra's Hollow (T4)"];
    /// <summary>Paid chest loot, see <see cref="BaseKuudraTask.TeethPerPaidChest"/>; free chest essence: wiki Kuudra, Fiery 80, 100 or 120 (average).</summary>
    protected override List<MethodDrop> FormulaDrops => PaidChestFormulaDrops(100);
    protected override double TeethPerPaidChest => 2.43; // 2 + 5 at 5.7% + 25 at 0.57%
    protected override double PaidChestEssence => 800;
    protected override double ActionsPerHour => 6;
    protected override string HowTo => "Queue for Kuudra Fiery (T4). Needs Burning cleared and 7,000 reputation. Coordinate supplies, construction and the stun/damage phases; bring gear appropriate to your role.";
}
public class KuudraT5Task : BaseKuudraTask
{
    protected override string MethodName => "Kuudra T5";
    protected override int KuudraTier => 5;
    protected override HashSet<string> Locations => ["Kuudra's Hollow (T5)"];
    /// <summary>
    /// Per run: 200 Crimson Essence from the free chest (wiki Kuudra loot table) plus the paid chest's guaranteed 2,000
    /// Crimson Essence, 3 Kuudra Teeth and a Kraken Shard (vexo KuudraProfitTracker INFERNAL_GUARANTEED_DROPS, Odin's
    /// tracker example shows the same "Crimson Essence x2000"; the wiki says 1-2 shards, 1 is the lower value), at 5
    /// runs/h. The rolled loot (armor, books, shards) is left to the rare pool.
    /// </summary>
    protected override List<MethodDrop> FormulaDrops => PaidChestFormulaDrops(200);
    protected override double PaidChestEssence => 2_000;
    /// <summary>
    /// 3 guaranteed plus the rolled slots' 25 (0.59%) and 100 (0.06%) teeth (vexo INFERNAL_SLOT tables): 3.2. Consistent
    /// with production (2026-11-27 audit, 104 h of T5): 2,900 teeth over 1,311 player runs (distinct player and server;
    /// party members share a server, the 817 distinct servers are no run count) are 2.2 per run, 2.9 per run for the 14
    /// players who claimed any loot, so 3.2 per chest stands for fewer chests than runs.
    /// </summary>
    protected override double TeethPerPaidChest => 3.2;
    protected override double ActionsPerHour => 5;
    protected override string HowTo => "Queue for Kuudra Infernal (T5). Needs Fiery cleared and 12,000 reputation. Bring an experienced party of 4 and gear for the final Kuudra damage phase. Compare paid chest loot with the Infernal Kuudra Key cost before claiming.";
}

/// <summary>
/// Kuudra loot is claimed outside the instance (Croesus in the Dungeon Hub, Forgotten Skull) so the
/// chest rewards land in a different zone than the Kuudra tier zones. Most claims are re-attributed
/// to the tier zone they belong to (see KuudraRewardAttribution); this task only receives claims whose
/// run tier is unknown. Periods that were already resolved to a Catacombs floor by
/// DungeonRewardAttribution are not affected. A claim takes seconds, so each period counts as one run.
/// </summary>
public class KuudraChestClaimsTask : BaseKuudraTask
{
    // claims whose Kuudra tier is unknown are not a method a player can choose, and a bulk claim of several
    // runs counts only one run's 7.5 minutes (same reasoning as the hidden "Dungeon Chest Claims")
    protected override bool Hidden => true;
    protected override string MethodName => "Kuudra Chest Claims";
    protected override HashSet<string> Locations => ["Dungeon Hub", "Forgotten Skull"];
    protected override HashSet<string> DetectionItems =>
    [
        "KUUDRA_TEETH", "KUUDRA_TENTACLE", "KUUDRA_MANDIBLE",
        .. new[] { "CRIMSON", "AURORA", "TERROR", "FERVOR", "HOLLOW" }
            .SelectMany(set => new[] { "HELMET", "CHESTPLATE", "LEGGINGS", "BOOTS" }.Select(piece => $"{set}_{piece}"))
    ];
    protected override List<MethodDrop> FormulaDrops => [new("KUUDRA_TEETH", 100)];
    protected override double ActionsPerHour => 8;
    // one run per claim: the claim period counts as the time one run takes (7.5 minutes)
    protected override TimeSpan MinimumPeriodDuration => TimeSpan.FromHours(1 / ActionsPerHour);
    protected override string HowTo => "Claim your Kuudra chest rewards after a run.";
    public override string Description =>
        "Claiming Kuudra chest loot (teeth, tentacles, mandibles, Kuudra armor) outside the instance when the run's tier is unknown.";
}
