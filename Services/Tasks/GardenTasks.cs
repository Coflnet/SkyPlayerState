using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Real Garden pest drop tags, shared by <see cref="PestTask"/> and <see cref="PestHuntingTask"/>
/// (HuntingTasks.cs). Replaces the old fabricated PEST_KILL/PESTERMINATOR "detection tags", which
/// never occur in production - see the 2026-09 production log finding. The 13 tags are Pest Vinyls
/// (a rare cosmetic drop, one per pest species); the rest are rarer pest-specific items. Every pest
/// kill also gives the plot's crop as an enchanted item, but that is shared with plain crop farming
/// (BaseGardenCropTask) and is not distinguishing evidence for "this was a pest kill" by itself, so
/// it is deliberately not part of this set - crop farming tasks winning by item value on a mixed
/// window is expected (see the class-level comment on BaseGardenCropTask).
/// </summary>
internal static class PestEvidence
{
    // These Sprayonator materials can also come from visitor attributes:
    // https://hypixelskyblock.minecraft.wiki/w/Attributes (Visitor Dung, Honey, Compost, Cheese, Plant and Jelly).
    private static readonly HashSet<string> VisitorMaterials = ["COMPOST", "HONEY_JAR", "DUNG", "PLANT_MATTER", "CHEESE_FUEL", "JELLY"];

    public static bool IsVisitorReward(IReadOnlyDictionary<string, int> items) =>
        items.GetValueOrDefault(PseudoItems.COPPER) > 0 && !items.Any(kv => kv.Value > 0 &&
            (Crops.Contains(kv.Key) || Items.Contains(kv.Key) && !VisitorMaterials.Contains(kv.Key)));

    public static readonly HashSet<string> Items =
    [
        "VINYL_BEETLE", "VINYL_BUZZIN_BEATS", "VINYL_CICADA_SYMPHONY", "VINYL_CRICKET_CHOIR", "VINYL_DYNAMITES",
        "VINYL_EARTHWORM_ENSEMBLE", "VINYL_FIREFLY", "VINYL_IMAGINE_DRAGONFLIES", "VINYL_PRAY_FOR_ME",
        "VINYL_PRETTY_FLY", "VINYL_RODENT_REVOLUTION", "VINYL_SLOW_AND_GROOVY", "VINYL_WINGS_OF_HARMONY",
        "LOCUST_LARVA", "BEADY_EYES", "CLIPPED_WINGS", "WRIGGLING_LARVA", "MANTID_CLAW", "CHIRPING_STEREO", "ATMOSPHERIC_FILTER",
        // common drops (10% each; every pest but Field Mouse drops one of them, Field Mouse all six -
        // hypixelskyblock.minecraft.wiki/w/Pests) - tags seen at the Garden in production 2026-10-01.
        // CHEESE_FUEL is Tasty Cheese. Production breaks ties by coin value, so a crop farming period
        // that killed one pest still stays with the crop task.
        .. VisitorMaterials,
        // Dragonfly rare drop
        "VERMIN_VAPORIZER_GARDEN_CHIP",
        // Pesterminator book, Slug pet and Field Mouse mousemat (rare drops seen in production 2026-10-10)
        "ENCHANTMENT_PESTERMINATOR_1", "PET_SLUG", "SQUEAKY_MOUSEMAT"
    ];

    /// <summary>
    /// Pest shards. With Hunting a garden period holding only these is a pest hunt, so only
    /// <see cref="PestHuntingTask"/> detects them (<see cref="PestTask"/> excludes shard periods).
    /// </summary>
    public static readonly HashSet<string> Shards =
    [
        "SHARD_CRICKET", "SHARD_LOCUST", "SHARD_MOTH", "SHARD_KEELED_SLUG", "SHARD_RAT", "SHARD_MITE", "SHARD_TERMITE",
        "SHARD_CROPEETLE", "SHARD_FLY", "SHARD_PRAYING_MANTIS", "SHARD_MOSQUITO", "SHARD_DRAGONFLY",
        "SHARD_PEST", "SHARD_FIREFLY"
    ];

    /// <summary>
    /// The crop forms pests drop (https://hypixelskyblock.minecraft.wiki/w/Pests): each pest drops the enchanted form of its
    /// own crop and rarely the next tier (Fly wheat, Cricket carrot, Locust potato, Rat pumpkin, Mosquito sugar cane,
    /// Earthworm melon, Mite cactus, Moth cocoa, Slug mushrooms, Beetle nether wart, Dragonfly sunflower, Firefly
    /// moonflower, Praying Mantis wild rose). Never a raw crop.
    /// </summary>
    public static readonly HashSet<string> CropDrops =
    [
        "ENCHANTED_WHEAT", "ENCHANTED_HAY_BALE", "ENCHANTED_CARROT", "ENCHANTED_GOLDEN_CARROT",
        "ENCHANTED_POTATO", "ENCHANTED_BAKED_POTATO", "ENCHANTED_PUMPKIN", "POLISHED_PUMPKIN",
        "ENCHANTED_SUGAR", "ENCHANTED_SUGAR_CANE", "ENCHANTED_MELON", "ENCHANTED_MELON_BLOCK",
        "ENCHANTED_CACTUS_GREEN", "ENCHANTED_CACTUS", "ENCHANTED_COCOA", "ENCHANTED_COOKIE",
        "ENCHANTED_RED_MUSHROOM", "ENCHANTED_BROWN_MUSHROOM", "ENCHANTED_HUGE_MUSHROOM_1", "ENCHANTED_HUGE_MUSHROOM_2",
        "ENCHANTED_NETHER_STALK", "MUTANT_NETHER_STALK", "ENCHANTED_SUNFLOWER", "COMPACTED_SUNFLOWER",
        "ENCHANTED_MOONFLOWER", "COMPACTED_MOONFLOWER", "ENCHANTED_WILD_ROSE", "COMPACTED_WILD_ROSE"
    ];

    /// <summary>
    /// A pest's crop drop on the crop task farming <paramref name="ownCropForms"/>: a crop form pests drop that is not one
    /// of the task's own (those are indistinguishable from the farmed crop and stay in it).
    /// </summary>
    public static bool IsOtherCropDrop(string tag, IReadOnlySet<string> ownCropForms)
        => CropDrops.Contains(tag) && !ownCropForms.Contains(tag);

    /// <summary>
    /// Everything the garden crop tasks detect. Pests spawn while farming and a pest shard is worth
    /// more than a period's crops (Cricket ~43k vs 150 Enchanted Carrot ~70k for three shards), so a
    /// period with crops is farming, whatever the shards are worth - replay 2026-10-10: without this
    /// 1,450 crop periods moved to <see cref="PestHuntingTask"/>.
    /// </summary>
    public static readonly HashSet<string> Crops =
    [
        "WHEAT", "ENCHANTED_WHEAT", "SEEDS", "ENCHANTED_SEEDS", "ENCHANTED_HAY_BLOCK",
        "CARROT_ITEM", "ENCHANTED_CARROT", "ENCHANTED_GOLDEN_CARROT",
        "POTATO_ITEM", "ENCHANTED_POTATO", "ENCHANTED_BAKED_POTATO",
        "PUMPKIN", "ENCHANTED_PUMPKIN", "MELON", "ENCHANTED_MELON", "ENCHANTED_MELON_BLOCK",
        "SUGAR_CANE", "ENCHANTED_SUGAR", "ENCHANTED_SUGAR_CANE", "NETHER_STALK", "ENCHANTED_NETHER_STALK",
        "CACTUS", "BUILDER_CACTUS", "ENCHANTED_CACTUS_GREEN", "ENCHANTED_CACTUS",
        "BROWN_MUSHROOM", "BUILDER_BROWN_MUSHROOM", "ENCHANTED_BROWN_MUSHROOM",
        "RED_MUSHROOM", "ENCHANTED_RED_MUSHROOM",
        "INK_SACK:3", "ENCHANTED_COCOA", "DOUBLE_PLANT", "ENCHANTED_SUNFLOWER", "COMPACTED_SUNFLOWER",
        "MOONFLOWER", "ENCHANTED_MOONFLOWER", "WILD_ROSE", "ENCHANTED_WILD_ROSE",
        // top compacted forms players with a personal compactor receive (2026-10-11)
        "ENCHANTED_HAY_BALE", "TIGHTLY_TIED_HAY_BALE", "POLISHED_PUMPKIN", "MUTANT_NETHER_STALK",
        "ENCHANTED_HUGE_MUSHROOM_1", "ENCHANTED_HUGE_MUSHROOM_2", "ENCHANTED_COOKIE", "COMPACTED_MOONFLOWER", "COMPACTED_WILD_ROSE"
    ];
}

public class PestTask : MethodTask
{
    protected override string MethodName => "Pest";
    // Island key - real Garden zones are "The Garden" (with a per-visit pest count suffix) and
    // free-text "Plot - <player's name>" strings, both collapsed by SkyblockZones.Canonical - same
    // fix as BaseGardenCropTask below.
    protected override HashSet<string> Locations => ["Garden"];
    // Island keys are never zones themselves (see SkyblockZones.cs) - name a real zone so Where/
    // Island/WikiUrl/Warp still resolve (same fix as BaseGardenCropTask below).
    protected override string Where => "The Garden";
    protected override HashSet<string> DetectionItems => PestEvidence.Items;
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items) => PestEvidence.IsVisitorReward(items);
    protected override bool ExcludeShardItems => true;
    protected override string Category => "Garden";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Pests";
    protected override string HowTo => "At Garden level V, claim a SkyMart Vacuum from Pesthunter Phillip or buy one at SkyMart. "
        + "Left-click with a vacuum to locate pests on your plots, then hold right-click near them to kill them. Pests can only be damaged by vacuums. "
        + "For more frequent spawns, the optional Pest Vest cloak reduces the pest cooldown by 15%. Talbot sells it for 250 Pelts. "
        + "When vacuuming, a level 100 Legendary Hedgehog doubles damage to pests and gives +35 Overbloom for their rare drops. Pesthunter Phillip sells it for 500 Pests.";
    protected override List<TaskRequirement> Requirements => [TaskRequirement.GardenLevel(5)];
    protected override List<RequiredItem> RequiredItems => [
        HuntingGear.SkyMartVacuum("A vacuum is required to damage pests; upgrades work too")
    ];
    protected override List<DropEffect> Effects => [
        new() { Name = "Farming Fortune", Description = "Increases the quantity of crop drops from pest kills", EstimatedMultiplier = 1.3 },
        new() { Name = "Bonus Pest Chance", Description = "Increases the number of pests that spawn together", EstimatedMultiplier = 1.2 }
    ];
}

// GardenFarmingTask (discovered from unclassified production revenue 2026-09) used to lump every
// Garden crop into one bucket. Split 2026-09 into one task per crop: production data shows a
// Garden period is nearly always a single crop (one plot = one crop), so per-crop detection
// classifies cleanly instead of falling back to a "most common crop" flat seed. PestTask shares
// the same location - the classifier tells them apart by DetectionItems (crop items here vs.
// pest-specific loot there).
public abstract class BaseGardenCropTask : MethodTask
{
    protected override string MethodName => $"{CropName} Farming";
    protected override IEnumerable<TaskBreakdownLine> BreakdownLinesFor(TaskEstimate estimate, MayorSnapshot mayor)
        => [BreakdownLines.Pests(estimate, mayor, OwnCropForms)];
    /// <summary>Crop forms this task farms itself; other crop forms a pest drops count as pest loot (<see cref="BreakdownLines.Pests"/>).</summary>
    protected virtual IReadOnlySet<string> OwnCropForms => DetectionItems;
    protected override string Category => "Farming";
    protected override string ActionUnit => "crops";
    // Island key - real Garden zones are "The Garden" (with a per-visit pest count suffix) and
    // free-text "Plot - <player's name>" strings, both collapsed by SkyblockZones.Canonical.
    protected override HashSet<string> Locations => ["Garden"];
    protected override string Where => "The Garden";
    public override List<StatFactor> StatFactors => [new("skill:Farming", 1.0, 60)];
    protected override double ActionsPerHour => 30000;

    /// <summary>Crop display name, e.g. "Wheat" or "Sugar Cane" - MethodName becomes "{CropName} Farming".</summary>
    protected abstract string CropName { get; }
    /// <summary>
    /// Garden level that unlocks the crop on the Garden, the only place these tasks run. Values: crop table of
    /// https://hypixelskyblock.minecraft.wiki/w/The_Garden (2027-01-02).
    /// </summary>
    protected abstract int GardenLevel { get; }
    protected override List<TaskRequirement> Requirements => [TaskRequirement.GardenLevel(GardenLevel)];
    protected virtual string FarmingInstruction => $"Plant/farm {CropName} on one of your plots.";
    /// <summary>Community wiki page slug under https://hypixelskyblock.minecraft.wiki/w/.</summary>
    protected abstract string WikiPage { get; }
    /// <summary>Item tag of the crop's dedicated Farming Fortune tool, or null if the crop has no dedicated tool.</summary>
    protected abstract string? ToolTag { get; }
    /// <summary>Display name of <see cref="ToolTag"/>, or null if the crop has no dedicated tool.</summary>
    protected abstract string? ToolName { get; }

    protected override string WikiUrl => $"https://hypixelskyblock.minecraft.wiki/w/{WikiPage}";

    protected override List<RequiredItem> RequiredItems => ToolTag == null ? [] :
        [new() { ItemTag = ToolTag, Name = ToolName!, Reason = "Farming tool with the crop's Farming Fortune" }];

    protected override List<DropEffect> Effects =>
    [
        new() { Name = "Farming Fortune", Description = "More crops per block broken", EstimatedMultiplier = 1.5 },
        new() { Name = "Speed", Description = "Tune movement speed to break crops continuously along your farm rows", EstimatedMultiplier = 1.2 }
    ];

    protected override string HowTo => ToolTag == null
        ? $"Type /warp garden. {FarmingInstruction} Sell what you collect on the Bazaar."
        : $"Type /warp garden. {FarmingInstruction} Use your {ToolName} for the best Farming Fortune. Sell what you collect on the Bazaar.";

    protected override List<TaskStep> Steps
    {
        get
        {
            var steps = new List<TaskStep>();
            void Add(string text, string onClick = null) => steps.Add(new TaskStep { Number = steps.Count + 1, Text = text, OnClick = onClick });
            Add("Type /warp garden to get close.", "/warp garden");
            Add(FarmingInstruction);
            if (ToolTag != null)
                Add($"Use your {ToolName} for the best Farming Fortune.", WikiUrl);
            Add($"You're doing it right when you start collecting: {TaskItemNames.ReadableList(DetectionItems.OrderBy(tag => tag, System.StringComparer.Ordinal).Take(4))}. That's what we track for your coins/hour.");
            Add("Sell on the Bazaar.");
            Add("Check /cofl task again to see your real coins/hour.");
            return steps;
        }
    }
}

public class WheatFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Wheat";
    protected override int GardenLevel => 1;
    protected override string WikiPage => "Wheat";
    protected override string ToolTag => "THEORETICAL_HOE_WHEAT_1";
    protected override string ToolName => "Euclid's Wheat Hoe";
    // BOX_OF_SEEDS is left out although seeds compact into it: it is composter fuel that players buy and burn, and a
    // burned box would classify as farming (89 periods with a negative count 2026-10-11).
    protected override HashSet<string> DetectionItems => ["WHEAT", "ENCHANTED_WHEAT", "SEEDS", "ENCHANTED_SEEDS", "ENCHANTED_HAY_BLOCK", "ENCHANTED_HAY_BALE", "TIGHTLY_TIED_HAY_BALE"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_WHEAT", 1700), new("ENCHANTED_SEEDS", 2300)];
}

public class CarrotFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Carrot";
    protected override int GardenLevel => 2;
    protected override string WikiPage => "Carrot";
    protected override string ToolTag => "THEORETICAL_HOE_CARROT_1";
    protected override string ToolName => "Gauss Carrot Hoe";
    protected override HashSet<string> DetectionItems => ["CARROT_ITEM", "ENCHANTED_CARROT", "ENCHANTED_GOLDEN_CARROT"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_CARROT", 2300)];
}

public class PotatoFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Potato";
    protected override int GardenLevel => 3;
    protected override string WikiPage => "Potato";
    protected override string ToolTag => "THEORETICAL_HOE_POTATO_1";
    protected override string ToolName => "Pythagorean Potato Hoe";
    protected override HashSet<string> DetectionItems => ["POTATO_ITEM", "ENCHANTED_POTATO", "ENCHANTED_BAKED_POTATO"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_POTATO", 3200)];
}

public class PumpkinFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Pumpkin";
    protected override int GardenLevel => 4;
    protected override string WikiPage => "Pumpkin";
    protected override string ToolTag => "PUMPKIN_DICER";
    protected override string ToolName => "Pumpkin Dicer";
    protected override HashSet<string> DetectionItems => ["PUMPKIN", "ENCHANTED_PUMPKIN", "POLISHED_PUMPKIN"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_PUMPKIN", 1200)];
}

public class MelonFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Melon";
    protected override int GardenLevel => 6;
    protected override string WikiPage => "Melon";
    protected override string ToolTag => "MELON_DICER";
    protected override string ToolName => "Melon Dicer";
    protected override HashSet<string> DetectionItems => ["MELON", "ENCHANTED_MELON", "ENCHANTED_MELON_BLOCK"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_MELON", 1900)];
}

public class SugarCaneFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Sugar Cane";
    protected override int GardenLevel => 5;
    protected override string WikiPage => "Sugar_Cane";
    protected override string ToolTag => "THEORETICAL_HOE_CANE_1";
    protected override string ToolName => "Turing Sugar Cane Hoe";
    protected override HashSet<string> DetectionItems => ["SUGAR_CANE", "ENCHANTED_SUGAR", "ENCHANTED_SUGAR_CANE"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_SUGAR", 1900)];
}

public class NetherWartFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Nether Wart";
    protected override int GardenLevel => 10;
    protected override string WikiPage => "Nether_Wart";
    protected override string ToolTag => "THEORETICAL_HOE_WARTS_1";
    protected override string ToolName => "Newton Nether Warts Hoe";
    protected override HashSet<string> DetectionItems => ["NETHER_STALK", "ENCHANTED_NETHER_STALK", "MUTANT_NETHER_STALK"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_NETHER_STALK", 2900)];
}

public class CactusFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Cactus";
    protected override int GardenLevel => 7;
    protected override string WikiPage => "Cactus";
    protected override string ToolTag => "CACTUS_KNIFE";
    protected override string ToolName => "Cactus Knife";
    // Production tags the raw cactus drop as BUILDER_CACTUS, not the vanilla CACTUS item id.
    protected override HashSet<string> DetectionItems => ["CACTUS", "BUILDER_CACTUS", "ENCHANTED_CACTUS_GREEN", "ENCHANTED_CACTUS"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_CACTUS_GREEN", 1100)];
}

public class MushroomFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Mushroom";
    protected override int GardenLevel => 9;
    protected override string WikiPage => "Mushroom";
    protected override string ToolTag => "FUNGI_CUTTER";
    protected override string ToolName => "Fungi Cutter";
    protected override HashSet<string> DetectionItems =>
        ["RED_MUSHROOM", "BROWN_MUSHROOM", "BUILDER_BROWN_MUSHROOM", "ENCHANTED_RED_MUSHROOM", "ENCHANTED_BROWN_MUSHROOM", "ENCHANTED_HUGE_MUSHROOM_1", "ENCHANTED_HUGE_MUSHROOM_2"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_RED_MUSHROOM", 700), new("ENCHANTED_BROWN_MUSHROOM", 400)];
}

public class CocoaBeansFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Cocoa Beans";
    protected override int GardenLevel => 8;
    protected override string WikiPage => "Cocoa_Beans";
    protected override string ToolTag => "COCO_CHOPPER";
    protected override string ToolName => "Cocoa Chopper";
    protected override HashSet<string> DetectionItems => ["INK_SACK:3", "ENCHANTED_COCOA", "ENCHANTED_COOKIE"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_COCOA", 1900)];
}

public class SunflowerFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Sunflower";
    protected override int GardenLevel => 11;
    protected override string FarmingInstruction => "Farm Sunflower on a Garden plot during the day; at night it drops Moonflower instead.";
    protected override string WikiPage => "Sunflower";
    // No dedicated farming tool for Sunflower.
    protected override string ToolTag => null;
    protected override string ToolName => null;
    protected override HashSet<string> DetectionItems => ["DOUBLE_PLANT", "ENCHANTED_SUNFLOWER", "COMPACTED_SUNFLOWER"];
    // the same plant drops Moonflower at night, so that is farmed here too, not pest loot
    protected override IReadOnlySet<string> OwnCropForms => SunAndMoonflower;
    internal static readonly HashSet<string> SunAndMoonflower =
        ["DOUBLE_PLANT", "ENCHANTED_SUNFLOWER", "COMPACTED_SUNFLOWER", "MOONFLOWER", "ENCHANTED_MOONFLOWER", "COMPACTED_MOONFLOWER"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_SUNFLOWER", 1900)];
}

public class MoonflowerFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Moonflower";
    protected override int GardenLevel => 11;
    protected override string FarmingInstruction => "Farm Sunflower on a Garden plot at night to collect Moonflower; during the day it drops Sunflower instead.";
    protected override string WikiPage => "Moonflower";
    // No dedicated farming tool for Moonflower.
    protected override string ToolTag => null;
    protected override string ToolName => null;
    protected override HashSet<string> DetectionItems => ["MOONFLOWER", "ENCHANTED_MOONFLOWER", "COMPACTED_MOONFLOWER"];
    // the same plant drops Sunflower by day, so that is farmed here too, not pest loot
    protected override IReadOnlySet<string> OwnCropForms => SunflowerFarmingTask.SunAndMoonflower;
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_MOONFLOWER", 3300)];
}

public class WildRoseFarmingTask : BaseGardenCropTask
{
    protected override string CropName => "Wild Rose";
    protected override int GardenLevel => 12;
    protected override string WikiPage => "Wild_Rose";
    // No dedicated farming tool for Wild Rose.
    protected override string ToolTag => null;
    protected override string ToolName => null;
    protected override HashSet<string> DetectionItems => ["WILD_ROSE", "ENCHANTED_WILD_ROSE", "COMPACTED_WILD_ROSE"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_WILD_ROSE", 2300)];
}

/// <summary>
/// Garden visitor rewards (Overclocker 3000, tickets, Garden chips, ...) collected on the Garden
/// island without crops. Low priority so a crop or Pest task with the same matched value wins.
/// </summary>
public class GardenVisitorsTask : MethodTask
{
    protected override string MethodName => "Garden Visitors";
    protected override HashSet<string> Locations => ["Garden"];
    protected override string Where => "The Garden";
    protected override HashSet<string> DetectionItems =>
    [
        "OVERCLOCKER_3000", "SQUEAKY_TOY", "JACOBS_TICKET", "CARNIVAL_TICKET", "FEAST_FLASK", "BOOKWORM_BOOK",
        "QUICKDRAW_GARDEN_CHIP", "SYNTHESIS_GARDEN_CHIP", "EVERGREEN_GARDEN_CHIP", "FLOWERING_BOUQUET",
        "OVERGROWN_GRASS", "GREEN_BANDANA", "DCTR_SPACE_HELM", "FRUIT_BOWL",
        // copper comes from serving visitors and, at the Underground Lab, the Crop Analyzer (CropAnalyzerTask);
        // booked from the scoreboard, see CollectionListener.TrackCopper
        PseudoItems.COPPER
    ];
    protected override bool ExcludeShardItems => true;
    protected override int Priority => -1;
    // the crops and items handed in to a visitor pay for its rewards; they were dropped as unexplained negatives
    // (counted with full value rates only, see MethodTask.FullValueCostItems)
    protected override bool ConsumedItemsAreCosts => true;
    protected override string Category => "Garden";
    protected override string ActionUnit => "visitors";
    // a new visitor arrives roughly every 15 minutes (faster while farming, approximate): a period of
    // serving visitors stands for at least one spawn interval, not the seconds spent claiming rewards
    protected override TimeSpan MinimumPeriodDuration => TimeSpan.FromMinutes(15);
    protected override List<MethodDrop> FormulaDrops => [new("JACOBS_TICKET", 5)];
    // the rare visitor reward books worth more than the rare threshold (wiki Garden Visitors rewards)
    protected override HashSet<string> RareDrops =>
        ["ENCHANTMENT_DEDICATION_4", "ENCHANTMENT_CULTIVATING_1", "ENCHANTMENT_GREEN_THUMB_1", "ENCHANTMENT_DELICATE_5",
            // a visitor reward potion (audit 2026-11-27: 31 players)
            "POTION_harvest_harbinger"];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Garden_Visitors";
    protected override string HowTo => "Talk to a visitor at your Garden, review the requested items and rewards, then accept the offer with those items in your inventory or sacks. The requested items are consumed.";
    public override string Description =>
        "Rewards from serving Garden visitors (Garden chips, tickets, Overclocker 3000, ...).";
}

/// <summary>
/// Mutation items analysed (consumed) at the Crop Analyzer in the Garden's Underground Lab. Tags seen in
/// production Underground Lab periods 2026-10; the wiki names more mutations whose tags are unverified
/// and therefore left out (hypixelskyblock.minecraft.wiki/w/Crop_Analyzer).
/// </summary>
internal static class CropAnalyzerEvidence
{
    public static readonly HashSet<string> Mutations =
    [
        "CHLORONITE", "CINDERSHADE", "LONELILY", "VEILSHROOM", "FLESHTRAP", "CHOCOBERRY", "DUSKBLOOM",
        "PHANTOMLEAF", "CHOCONUT", "DUSTGRAIN", "ZOMBUD", "COALROOT", "WITHERBLOOM", "TURTLELLINI",
        "SOGGYBUD", "THUNDERLING", "SHADEVINE", "SCOURROOT", "GLOOMGOURD", "ETHEREAL_VINE"
    ];
}

/// <summary>
/// Hidden accounting task: mutations are analysed for copper at the Underground Lab. The coin cost of an
/// analysis is not tracked, so this must never show as a profitable method. Matches the literal zone
/// (SkyblockZones.Matches checks the exact zone string first), so Garden Visitors (island "Garden") cannot win it.
/// </summary>
public class CropAnalyzerTask : MethodTask
{
    protected override bool Hidden => true;
    protected override string MethodName => "Crop Analyzer";
    protected override string Category => "Garden";
    protected override HashSet<string> Locations => ["Underground Lab"];
    protected override HashSet<string> DetectionItems => [PseudoItems.COPPER, .. CropAnalyzerEvidence.Mutations];
    // consumed mutations (negative counts) are the signal and cost of an analysis
    protected override HashSet<string> ObservedCostItems => CropAnalyzerEvidence.Mutations;
    protected override TaskType TaskType => TaskType.Passive;
    public override string Description =>
        "Hidden accounting task: mutations analysed for copper at the Crop Analyzer in the Underground Lab. "
        + "The coin cost is not tracked, so it is never shown to players.";
}
