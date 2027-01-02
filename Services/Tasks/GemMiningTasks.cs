using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

// ── Base Mining Task ──
public abstract class BaseMiningTask : MethodTask
{
    internal static readonly List<StatFactor> EndBlockMiningFactors =
    [
        new("stat:Mining Speed", 0.45, 4000),
        new("stat:Mining Spread", 0.35, 400),
        new("hotm:tier", 0.20, 10)
    ];
    public override List<StatFactor> StatFactors =>
    [
        new("hotm:tier", 0.30, 10),
        new("skill:Mining", 0.25, 60),
        new("gear:GAUNTLET", 0.20, 6),
        new("stat:Mining Speed", 0.15, 4000),
        new("stat:Mining Spread", 0.10, 400)
    ];
    protected override string Category => "Mining";
    protected override string ActionUnit => "mines";
    // a compactor (or a lucky treasure) turns the mined gems into Flawless and Perfect ones (audit 2026-11-27)
    protected override HashSet<string> RareDrops => UpgradedGems(DetectionItems.Concat(FormulaDrops.Select(d => d.ItemTag)));

    private static readonly System.Text.RegularExpressions.Regex GemTag = new(@"^(ROUGH|FLAWED|FINE)_([A-Z]+)_GEM$");

    /// <summary>FLAWLESS_ and PERFECT_ of every gemstone type among <paramref name="tags"/>.</summary>
    protected static HashSet<string> UpgradedGems(IEnumerable<string> tags)
        => tags.Select(tag => GemTag.Match(tag)).Where(m => m.Success).Select(m => m.Groups[2].Value)
            .SelectMany(gem => new[] { $"FLAWLESS_{gem}_GEM", $"PERFECT_{gem}_GEM" }).ToHashSet();
    protected override List<DropEffect> Effects => [
        new() { Name = "Mining Speed", Description = "Faster block breaking", EstimatedMultiplier = 1.3 },
        new() { Name = "Mining Fortune", Description = "More drops per block", EstimatedMultiplier = 1.5 }
    ];

    protected static List<TaskStep> GemstoneSteps(string gemName, string wikiUrl, string accessNote, int breakingPower = 7)
    {
        var steps = new List<TaskStep>();
        void Add(string text, string onClick = null) => steps.Add(new TaskStep { Number = steps.Count + 1, Text = text, OnClick = onClick });

        Add($"Use a pickaxe or drill with Breaking Power {breakingPower} or higher.",
            "https://hypixelskyblock.minecraft.wiki/w/Breaking_Power");
        Add(accessNote);
        Add($"Look for glowing {gemName} veins in the walls and mine them with your mining tool.", wikiUrl);
        Add($"You're doing it right when you collect: Rough, Flawed, and Fine {gemName} Gemstones. That's what we track for your coins/hour.");
        Add("Pristine can replace Rough drops with Flawed gemstones; a Personal Compactor can combine them into Fine gemstones.");
        Add($"Sell your {gemName} gemstones on the Bazaar.");
        Add("Check /cofl task again to see your real coins/hour.");
        return steps;
    }

    protected const string CrystalHollowsAccessNote =
        "Type /warp crystals to get close, then go into the Crystal Hollows - you need Heart of the "
        + "Mountain tier 4 and a Crystal Hollows Pass to get in.";
    protected const string GlaciteAccessNote =
        "Reach Heart of the Mountain tier 7, speak to Dulin in the Hanging Court, forge a Secret Railroad "
        + "Pass and give it to a Ticket Master to reach Dwarven Base Camp and the Glacite Tunnels. "
        + "Use /warp basecamp once you have consumed the Travel Scroll.";
}

public abstract class BaseGlaciteMiningTask : BaseMiningTask
{
    // https://hypixelskyblock.minecraft.wiki/w/Travel_Scroll_to_the_Dwarven_Base_Camp
    protected override string WarpCommand => "/warp basecamp";
}

/// <summary>
/// Hard Stone/treasure chest evidence shared by every powder mining task (2026-09 production log
/// finding: mining hard stone has about a 0.2% chance per block to uncover a treasure chest, which
/// gives powder plus loot like Treasurite/Wishing Compass/Pickonimbus - none of that was previously
/// part of any powder mining task's DetectionItems, so 17k+ periods of it went unclassified). Shared
/// by the four zone-specific powder mining tasks below AND the new island-wide
/// <see cref="CrystalHollowsPowderMiningTask"/> fallback.
/// </summary>
internal static class PowderMiningEvidence
{
    public static readonly HashSet<string> ChestLoot =
        ["HARD_STONE", "ENCHANTED_HARD_STONE", "TREASURITE", "WISHING_COMPASS", "PICKONIMBUS"];

    /// <summary>Mined stone and mithril in bulk: a fight with a few blocks next to it does not reach these hourly rates.</summary>
    public static readonly BulkItemRule MiningBulk = new(new Dictionary<string, int>
    {
        ["HARD_STONE"] = 600, ["ENCHANTED_HARD_STONE"] = 12, ["MITHRIL_ORE"] = 600, ["ENCHANTED_MITHRIL"] = 30
    });
}

// ── Gemstone Mining ──
public class ThystMiningTask : BaseMiningTask
{
    protected override string MethodName => "Thyst Mining";
    /// <summary>Lasso sessions in the Jungle (many Thyst shards per hour) belong to Thyst (Hunting), not to mining.</summary>
    protected override BulkItemRule BulkYield => ThystHuntingTask.ShardBulk;
    protected override HashSet<string> Locations => ["Crystal Hollows", "Mithril Deposits", "Precursor Remnants", "Magma Fields", "Goblin Holdout"];
    protected override HashSet<string> DetectionItems => ["FINE_AMETHYST_GEM", "FLAWED_AMETHYST_GEM", "ROUGH_AMETHYST_GEM"];
    protected override List<MethodDrop> FormulaDrops => [new("FINE_AMETHYST_GEM", 200), new("FLAWED_AMETHYST_GEM", 400)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Amethyst (Thyst) gemstone veins in the Crystal Hollows.";
    protected override double ActionsPerHour => 3200;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Amethyst (Thyst)", WikiUrl, CrystalHollowsAccessNote);
}
public class JasperMiningTask : BaseMiningTask
{
    protected override string MethodName => "Jasper Mining";
    protected override HashSet<string> Locations => ["Crystal Hollows", "Fairy Grotto"];
    protected override HashSet<string> DetectionItems => ["FINE_JASPER_GEM", "FLAWED_JASPER_GEM", "ROUGH_JASPER_GEM"];
    protected override List<MethodDrop> FormulaDrops => [new("FINE_JASPER_GEM", 180), new("FLAWED_JASPER_GEM", 360)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Jasper gemstone veins in the Crystal Hollows.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Jasper", WikiUrl, CrystalHollowsAccessNote, 9);
}
public class JadeMiningTask : BaseMiningTask
{
    protected override string MethodName => "Jade Mining";
    protected override HashSet<string> Locations => ["Crystal Hollows", "Mithril Deposits", "Goblin Holdout"];
    protected override HashSet<string> DetectionItems => ["FINE_JADE_GEM", "FLAWED_JADE_GEM", "ROUGH_JADE_GEM"];
    // reseeded 2026-12-08 from the live community medians (63 h, 71 contributors), per quality as the items are booked
    protected override List<MethodDrop> FormulaDrops => [new("FINE_JADE_GEM", 490), new("FLAWED_JADE_GEM", 5_500)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Jade gemstone veins in the Crystal Hollows.";
    protected override double ActionsPerHour => 2900;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Jade", WikiUrl, CrystalHollowsAccessNote);
}
public class AmberMiningTask : BaseMiningTask
{
    protected override string MethodName => "Amber Mining";
    protected override HashSet<string> Locations => ["Crystal Hollows", "Goblin Holdout"];
    protected override HashSet<string> DetectionItems => ["FINE_AMBER_GEM", "FLAWED_AMBER_GEM", "ROUGH_AMBER_GEM"];
    // reseeded 2026-12-08 from the live community medians (52 h, 69 contributors), per quality as the items are booked
    protected override List<MethodDrop> FormulaDrops => [new("FINE_AMBER_GEM", 560), new("FLAWED_AMBER_GEM", 6_000)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Amber gemstone veins in the Crystal Hollows.";
    protected override double ActionsPerHour => 2900;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Amber", WikiUrl, CrystalHollowsAccessNote);
}
public class SapphireMiningTask : BaseMiningTask
{
    protected override string MethodName => "Sapphire Mining";
    protected override HashSet<string> Locations => ["Crystal Hollows", "Precursor Remnants"];
    protected override HashSet<string> DetectionItems => ["FINE_SAPPHIRE_GEM", "FLAWED_SAPPHIRE_GEM", "ROUGH_SAPPHIRE_GEM"];
    // reseeded 2026-12-08 from the live community medians (30 h, 62 contributors), per quality as the items are booked
    protected override List<MethodDrop> FormulaDrops => [new("FINE_SAPPHIRE_GEM", 900), new("FLAWED_SAPPHIRE_GEM", 11_000)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Sapphire gemstone veins in the Crystal Hollows.";
    protected override double ActionsPerHour => 2800;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Sapphire", WikiUrl, CrystalHollowsAccessNote);
}
public class PeridotMiningTask : BaseGlaciteMiningTask
{
    protected override string MethodName => "Peridot Mining";
    protected override HashSet<string> Locations => ["Glacite Tunnels", "Great Glacite Lake"];
    protected override HashSet<string> DetectionItems => ["FINE_PERIDOT_GEM", "FLAWED_PERIDOT_GEM", "ROUGH_PERIDOT_GEM"];
    // reseeded 2026-12-08 from the live community medians (91 h, 223 contributors), per quality as the items are booked
    protected override List<MethodDrop> FormulaDrops => [new("FINE_PERIDOT_GEM", 260), new("FLAWED_PERIDOT_GEM", 11_000)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Peridot gemstone veins in the Glacite Tunnels.";
    protected override double ActionsPerHour => 2800;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Peridot", WikiUrl, GlaciteAccessNote, 9);
}

// ── Ore Mining ──
public class CoalMiningTask : BaseMiningTask
{
    protected override string MethodName => "Coal Mining";
    // Crystal Hollows is left out: coal there is lava fishing/powder mining junk. Only the Magma Fields route is back.
    // "Golemforge" (SkyBlock 0.28) replaced the Gold Mine island: coal is one of its resources (wiki Golemforge, 2026-12-08)
    protected override HashSet<string> Locations => ["Dwarven Mines", "Coal Mine", "Golemforge", "Magma Fields"];
    // coal ore in the Glacite Tunnels is mined along with the tunnel ores: those sessions are tunnel mining
    protected override HashSet<string> ExcludedZones => [.. SkyblockZones.GlaciteTunnelZones];
    protected override HashSet<string> DetectionItems => ["COAL", "ENCHANTED_COAL", "ENCHANTED_COAL_BLOCK"];
    // Lava fishing junk (coal included) stays with Magma Core Fishing, worm membranes with Scatha tunnel mining and Yog
    // kills (coal lands in those periods too) with Yog and Bal.
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems => new()
    {
        ["Magma Fields"] = [.. MagmaCoreFishingTask.MagmaFieldsLavaCatches, "WORM_MEMBRANE", "YOGGIE", "SHARD_BAL", "PET_BAL"]
    };
    // Enchanted Coal reseeded 2026-12-08 from 500: live median 24,650/h over 73.9 h, 20,000 keeps the seed below the live rate.
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_COAL", 20_000), new("ENCHANTED_COAL_BLOCK", 30)];
    protected override string Where => "Magma Fields";
    protected override string HowTo =>
        "Mine coal in the Magma Fields in the Crystal Hollows, on a long route of instamined coal and hard stone, "
        + "and sell the Enchanted Coal on the Bazaar. Coal ore in the Dwarven Mines works too.";
    protected override double ActionsPerHour => 4000;
}
public class DiamondMiningTask : BaseMiningTask
{
    protected override string MethodName => "Diamond Mining";
    protected override HashSet<string> Locations => ["Dwarven Mines", "Deep Caverns", "Diamond Reserve"];
    protected override HashSet<string> DetectionItems => ["DIAMOND", "ENCHANTED_DIAMOND", "ENCHANTED_DIAMOND_BLOCK"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_DIAMOND", 300), new("ENCHANTED_DIAMOND_BLOCK", 15)];
    protected override string Where => "Royal Mines";
    protected override string HowTo => "Mine diamond ore in the Royal Mines of the Dwarven Mines, or in the Diamond Reserve in the Deep Caverns, with a pickaxe.";
    protected override double ActionsPerHour => 3500;
}
public class RedstoneMiningTask : BaseMiningTask
{
    protected override string MethodName => "Redstone Mining";
    // SkyBlock 0.28 renamed the redstone layer to the Redstone Caverns with the Piglin's Den; "Pigmen's Den" is still reported
    protected override HashSet<string> Locations => ["Dwarven Mines", "Deep Caverns", "Redstone Caverns", "Piglin's Den", "Pigmen's Den"];
    protected override HashSet<string> DetectionItems => ["REDSTONE", "ENCHANTED_REDSTONE", "ENCHANTED_REDSTONE_BLOCK"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_REDSTONE", 400), new("ENCHANTED_REDSTONE_BLOCK", 20)];
    protected override string Where => "Redstone Caverns";
    protected override string HowTo => "Mine redstone ore blocks in the Redstone Caverns (with the Piglin's Den) of the Deep Caverns with a pickaxe.";
    protected override double ActionsPerHour => 3800;
}
public class CobblestoneMiningTask : BaseMiningTask
{
    protected override string MethodName => "Cobblestone Mining";
    // the Golemforge island (SkyBlock 0.28) replaced the Gold Mine: live periods of thousands of cobblestone come from its
    // Golemheart Mine and town (2026-12-08)
    protected override HashSet<string> Locations => ["Golemforge", "Deep Caverns", "Coal Mine"];
    protected override HashSet<string> DetectionItems => ["COBBLESTONE", "ENCHANTED_COBBLESTONE"];
    // the Golemforge veins sit in stone: a period with their ore is that ore's task even while the raw ore has no price
    // (RAW_COPPER/RAW_IRON/RAW_GOLD had none on 2026-12-08) and the cobblestone would out-value it
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems => new()
    {
        ["Golemforge"] = [.. CopperMiningTask.Ores, .. IronMiningTask.Ores, .. GoldMiningTask.Ores]
    };
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_COBBLESTONE", 600)];
    protected override string HowTo => "Mine cobblestone on the Golemforge (/warp golem) or in the Coal Mine of the Hub with a pickaxe.";
    protected override double ActionsPerHour => 5000;
}
public class ObsidianMiningTask : BaseMiningTask
{
    protected override string MethodName => "Obsidian Mining";
    // Block mining in The End: production showed two tiers (25-60k vs 200-350 Enchanted Obsidian/h) split by drill speed
    // and Mining Spread (several blocks per swing), so those two dominate. The Max values are first guesses, tune them
    // once ExtractedInfo.PlayerStats data exists.
    public override List<StatFactor> StatFactors => EndBlockMiningFactors;
    protected override HashSet<string> Locations => ["Obsidian Sanctuary", "Deep Caverns", "The End"];
    protected override HashSet<string> DetectionItems => ["OBSIDIAN", "ENCHANTED_OBSIDIAN"];
    // Endermen drop the obsidian they hold and Obsidian Defenders drop it too (450 periods 2026-10-10), so at The
    // End obsidian next to any enemy drop is grinding, which the pricier obsidian would otherwise outrank.
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems => new()
    {
        ["The End"] = [.. EndEnemyDrops]
    };
    /// <summary>
    /// What the enemies and the Ender Nodes of The End drop (Mite Gel comes from the Nest Endermites of a node, the Ender
    /// Gauntlet from the node itself); a period holding any of them is grinding or node mining, not block mining.
    /// </summary>
    internal static readonly string[] EndEnemyDrops =
    [
        "ENDER_PEARL", "ENCHANTED_ENDER_PEARL", "SUMMONING_EYE", "CRYSTAL_FRAGMENT", "MITE_GEL", "NULL_SPHERE",
        "ENDER_GAUNTLET", "ENDER_BELT", "ENDER_NECKLACE", "ENDER_CLOAK"
    ];
    // Ender Nodes sit in the End Stone and Obsidian, so a bulk miner breaks some of them on the way (Mite Gel, gauntlets).
    // ObsidianBulk's 30 Enchanted Obsidian/h is low enough that a node mining period (nodes give ~40/h) is a bulk candidate
    // of Obsidian Mining too; it stays Ender Nodes because its Mite Gel and bottles outvalue the obsidian.
    private static readonly HashSet<string> FightMarkers =
        EndEnemyDrops.Except(["ENDER_PEARL", "ENCHANTED_ENDER_PEARL", "MITE_GEL", "ENDER_GAUNTLET"]).ToHashSet();
    /// <summary>
    /// Mined obsidian of The End in bulk (mining runs ~32k/h, a zealot fight holds ~1.9k/h of it). Such a period belongs to
    /// Obsidian Mining even with pearls or node loot in it (Endermen drop pearls while the player mines). Every other enemy
    /// drop (eyes, Null Sphere...) still marks a fight.
    /// </summary>
    internal static readonly BulkItemRule ObsidianBulk = new(
        new Dictionary<string, int> { ["OBSIDIAN"] = 8000, ["ENCHANTED_OBSIDIAN"] = 30 }, FightMarkers);
    /// <summary>The same for the end stone blocks (thousands an hour, where a zealot or Enderman fight holds a handful).</summary>
    internal static readonly BulkItemRule EndStoneBulk = new(
        new Dictionary<string, int> { ["ENDER_STONE"] = 1800, ["ENCHANTED_ENDSTONE"] = 600 }, FightMarkers);
    /// <summary>Either kind of block mining; the zealot task yields such a period.</summary>
    internal static readonly BulkItemRule EndBlockBulk = BulkItemRule.Combine(ObsidianBulk, EndStoneBulk);
    protected override BulkItemRule BulkClaim => ObsidianBulk;
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_OBSIDIAN", 200)];
    // production (2026-10): obsidian is mined in The End (Dragon's Nest), essentially none in the Obsidian Sanctuary
    protected override string Where => "The End";
    protected override string HowTo =>
        "Mine obsidian on The End island, for example around the Dragon's Nest, with a fast drill with high mining speed. "
        + "Obsidian needs Breaking Power 4, and Enchanted Obsidian takes 160 obsidian.";
    protected override double ActionsPerHour => 2000;
}
public class EndStoneMiningTask : BaseMiningTask
{
    protected override string MethodName => "End Stone Mining";
    // Block mining in The End: production showed two tiers (25-60k vs 200-350 Enchanted Obsidian/h) split by drill speed
    // and Mining Spread (several blocks per swing), so those two dominate. The Max values are first guesses, tune them
    // once ExtractedInfo.PlayerStats data exists.
    public override List<StatFactor> StatFactors => EndBlockMiningFactors;
    // island, covers the Dragon's Nest where 7 players mined it (27 periods, 2026-10-11)
    protected override HashSet<string> Locations => ["The End"];
    // production tags; there is no ENCHANTED_END_STONE
    protected override HashSet<string> DetectionItems => ["ENCHANTED_ENDSTONE"];
    // Zealot and Enderman periods hold a few raw end stone too (production 2026-10-10), so it only adds value next to the
    // compacted form instead of detecting the task alone (unpriced, such a period would tie and sort by name).
    protected override HashSet<string> EvidenceItems => ["ENDER_STONE"];
    // Grinding periods hold a few Enchanted End Stone too (next to Mite Gel and Endstone Roses), which outvalue the pearls
    // of a short period (46 Zealot periods with 1-56 of it 2026-10-11): next to any enemy drop it is not mining.
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems => new() { ["The End"] = [.. ObsidianMiningTask.EndEnemyDrops] };
    // raw end stone has no bazaar buy orders (sell price 0), so a period of only raw blocks needs the volume to be seen
    protected override BulkItemRule BulkClaim => ObsidianMiningTask.EndStoneBulk;
    // median ~2,270 Enchanted End Stone per period through a personal compactor; reseeded 2026-12-08 from the live community
    // median (3,667/h over 41 contributors, the seed was 9,000)
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_ENDSTONE", 3_700)];
    // end stone breaks instantly with any decent pickaxe, no gauntlet involved
    protected override List<RequiredItem> RequiredItems => [];
    protected override string HowTo => "Mine End Stone around the Dragon's Nest in The End; a personal compactor turns it into Enchanted End Stone.";
    protected override double ActionsPerHour => 4000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/End_Stone";
}
public class TungstenMiningTask : BaseGlaciteMiningTask
{
    protected override string MethodName => "Tungsten Mining";
    // "Dwarven Base Camp" added: it's the entry hub of the Glacite Tunnels and the scoreboard still
    // shows it while players mine at the tunnel entrance.
    protected override HashSet<string> Locations => ["Glacite Tunnels", "Great Glacite Lake", "Dwarven Base Camp"];
    protected override HashSet<string> DetectionItems => ["TUNGSTEN", "ENCHANTED_TUNGSTEN"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_TUNGSTEN", 200)];
    protected override string HowTo =>
        "Mine tungsten ore in the Glacite Tunnels with a tool that has Breaking Power 9 or higher. "
        + GlaciteAccessNote + " "
        + "It also occurs inside Glacite Mineshafts, which open from the tunnels.";
    protected override double ActionsPerHour => 2500;
}
public class UmberMiningTask : BaseGlaciteMiningTask
{
    protected override string MethodName => "Umber Mining";
    // "Dwarven Base Camp" added - see TungstenMiningTask's comment.
    protected override HashSet<string> Locations => ["Glacite Tunnels", "Great Glacite Lake", "Dwarven Base Camp"];
    protected override HashSet<string> DetectionItems => ["UMBER", "ENCHANTED_UMBER"];
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_UMBER", 200)];
    protected override string HowTo =>
        "Mine umber ore in the Glacite Tunnels with a tool that has Breaking Power 9 or higher. "
        + GlaciteAccessNote + " "
        + "It also occurs inside Glacite Mineshafts, which open from the tunnels.";
    protected override double ActionsPerHour => 2500;
}

// ── Special Mining ──
public class NucleusMiningTask : BaseMiningTask
{
    /// <summary>The method name, also the DetectedTask of the merged run periods (<see cref="NucleusRunRouter"/>).</summary>
    public const string TaskName = "Crystal Nucleus";
    private const double RunsPerHour = 6;
    private const double HourlyRollsPerWeight = RunsPerHour * 17 / 307212;
    private static readonly string[] GoblinEggs =
        ["GOBLIN_EGG", "GOBLIN_EGG_GREEN", "GOBLIN_EGG_YELLOW", "GOBLIN_EGG_RED", "GOBLIN_EGG_BLUE"];
    private static readonly string[] AutomatonParts =
        ["CONTROL_SWITCH", "ELECTRON_TRANSMITTER", "FTX_3070", "ROBOTRON_REFLECTOR", "SUPERLITE_MOTOR", "SYNTHETIC_HEART"];

    /// <summary>
    /// Items only the nucleus loot bundle gives. A missed Alloy claim made Yog and Bal 55.8M/h
    /// (production 2026-11-10: one 1.7B Alloy was 99% of its rare pool after 2.3 tracked hours).
    /// https://hypixelskyblock.minecraft.wiki/w/Crystal_Nucleus#Loot
    /// </summary>
    internal static readonly IReadOnlySet<string> BundleOnlyLoot = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "DIVAN_FRAGMENT", "DIVAN_ALLOY", "PET_ITEM_QUICK_CLAW", "JADERALD", "PRECIOUS_PEARL"
    };

    protected override string MethodName => TaskName;
    // A run is the hunt for the five crystals across the whole Crystal Hollows, ended by the loot bundle claim. Its periods
    // are built from chat run evidence only (NucleusRunTracker, NucleusRunRouter): the run's Hollows sessions are merged
    // into one period carrying NUCLEUS_RUN, a tag no raw fragment ever has. Detecting on loot instead (the Divan
    // Fragment, a 1.96% roll of the bundle) selected only the lucky runs: 46M/h (production 2026-11-10).
    // TODO: unhide once real runs in the logs ("Crystal Nucleus run of ...", CollectionListener.LogNucleusRun) match live
    // chat, together with TaskDataResets.CrystalNucleusCutoff. Hidden only stops publishing: run periods still fold here.
    protected override bool Hidden => true;
    protected override HashSet<string> Locations => ["Crystal Hollows"];
    protected override HashSet<string> DetectionItems => [PseudoItems.NUCLEUS_RUN];
    // part of the loot bundle; a Forge output, so it needs to be named here to count as this task's loot
    protected override HashSet<string> RareDrops => ["GEMSTONE_MIXTURE"];
    protected override HashSet<string> ObservedCostItems => [.. GoblinEggs, .. AutomatonParts];
    // A claim without a known start is merged with the open session only (at most 30 minutes, often just the minute or
    // two at the nucleus); a run takes 6-20 minutes (real chat log: first crystal to bundle in 6.5 minutes, the next run
    // 10 minutes later), so it counts for at least 10.
    protected override TimeSpan MinimumPeriodDuration => TimeSpan.FromMinutes(10);
    // Six prepared runs per hour, consistent with the tracked 6–20 minute runs and player guide timing.
    // https://hypixel.net/threads/is-nucleus-running-worth-it.4577412/
    // Each bundle guarantees seven Fine gems and averages 17 rolls of total weight 307,212, before RNG Meter and bonuses.
    // https://hypixelskyblock.minecraft.wiki/w/Crystal_Nucleus#Loot
    protected override List<MethodDrop> FormulaDrops =>
    [
        new(PseudoItems.NUCLEUS_RUN, RunsPerHour),
        new("DIVAN_ALLOY", 17 * HourlyRollsPerWeight), new("PET_ITEM_QUICK_CLAW", 50 * HourlyRollsPerWeight),
        new("JADERALD", 1450 * HourlyRollsPerWeight), new("GEMSTONE_MIXTURE", 700 * HourlyRollsPerWeight),
        new("DIVAN_FRAGMENT", 6000 * HourlyRollsPerWeight), new("TREASURITE", 12000 * HourlyRollsPerWeight),
        new("PICKONIMBUS", 10000 * HourlyRollsPerWeight), new("BOB_OMB", 200000 * HourlyRollsPerWeight),
        new("HELIX", 4000 * HourlyRollsPerWeight), new("PRECIOUS_PEARL", 500 * HourlyRollsPerWeight),
        new("CLAW_FOSSIL", 500 * HourlyRollsPerWeight), new("RECALL_POTION", 250 * HourlyRollsPerWeight),
        .. new[] { "RUBY", "AMETHYST", "JADE", "AMBER", "SAPPHIRE", "TOPAZ", "JASPER" }.SelectMany(GemRates)
    ];

    private static IEnumerable<MethodDrop> GemRates(string type)
    {
        var jasper = type == "JASPER";
        yield return new($"FINE_{type}_GEM", RunsPerHour + (jasper ? 200 : 900) * HourlyRollsPerWeight);
        yield return new($"FLAWED_{type}_GEM", (jasper ? 190400 : 440000) * HourlyRollsPerWeight);
        yield return new($"FLAWLESS_{type}_GEM", (jasper ? 5 : 15) * HourlyRollsPerWeight);
    }

    // One key, one egg of any color and either one apparatus or one of each automaton part per run.
    // https://hypixelskyblock.minecraft.wiki/w/Gemstone_Crystals
    protected override List<MethodDrop> FormulaCosts =>
        [new("JUNGLE_KEY", RunsPerHour), new("GOBLIN_EGG", RunsPerHour), new("PRECURSOR_APPARATUS", RunsPerHour)];

    // Only a run marker scales the inputs: loot without a confirmed run charges nothing.
    protected override double UnobservedCount(MethodDrop cost, Dictionary<string, double> counts, double scaledHours)
        => counts.ContainsKey(PseudoItems.NUCLEUS_RUN) ? base.UnobservedCount(cost, counts, scaledHours) : 0;

    // An egg of any color pays the egg; a full set of the six automaton parts pays for the apparatus.
    protected override double ObservedSpend(MethodDrop cost, Dictionary<string, double> counts)
        => cost.ItemTag switch
        {
            "GOBLIN_EGG" => GoblinEggs.Sum(tag => SpentCount(tag, counts)),
            "PRECURSOR_APPARATUS" => SpentCount(cost.ItemTag, counts) + AutomatonParts.Average(tag => SpentCount(tag, counts)),
            _ => SpentCount(cost.ItemTag, counts)
        };

    protected override string Where => "Crystal Nucleus";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Crystal_Nucleus";
    protected override string HowTo =>
        "Bring a Jungle Key, a Goblin Egg and a Precursor Apparatus or all six Automaton Parts. "
        + "Collect Amethyst from the Jungle Temple, Amber from the Goblin Queen's Den after visiting King Yolkar, "
        + "Jade by returning the four tools in the Mines of Divan, Sapphire from Professor Robot and Topaz after fighting Bal. "
        + "Place all five crystals at the Crystal Nucleus and pick up the loot near the vault. "
        + "If you unlocked the Crystal Nucleus Travel Scroll, use /warp nucleus to return to the vault.";
    protected override string ActionUnit => "runs";
    protected override double ActionsPerHour => RunsPerHour;
    public override List<StatFactor> StatFactors => [];
    protected override List<DropEffect> Effects => [];
}
public class SludgeMiningTask : BaseMiningTask
{
    protected override string MethodName => "Sludge Mining";
    // Sludge Juice (~3% chance) drops from mining Hard Stone (or killing Sludge mobs) in the
    // Jungle sub-zone of the Crystal Hollows with a Jungle Pickaxe - not a Crystal-Hollows-wide
    // drop, and not the Dwarven Mines. See https://hypixelskyblock.minecraft.wiki/w/Sludge_Juice.
    protected override HashSet<string> Locations => ["Jungle", "Jungle Temple"];
    protected override HashSet<string> DetectionItems => ["SLUDGE_JUICE"];
    protected override List<MethodDrop> FormulaDrops => [new("SLUDGE_JUICE", 2000), new("HARD_STONE", 500)];
    protected override List<RequiredItem> RequiredItems =>
        [new() { ItemTag = "JUNGLE_PICKAXE", Reason = "Only pickaxe with a chance to drop Sludge Juice while mining Hard Stone in the Jungle" }];
    protected override string HowTo =>
        "Mine Hard Stone (or kill Sludge mobs) in the Jungle sub-zone of the Crystal Hollows with a "
        + "Jungle Pickaxe (bought from Odawa for 200 Sludge Juice) for a chance at Sludge Juice.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Sludge_Juice";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Get into the Crystal Hollows: you need Heart of the Mountain tier 4 and a Crystal Hollows Pass." },
        new() { Number = 2, Text = "Type /warp crystals to get close.", OnClick = "/warp crystals" },
        new() { Number = 3, Text = "Walk to the Jungle area inside the Crystal Hollows.", OnClick = WhereWikiUrl },
        new() { Number = 4, Text = "The first time, buy a Jungle Pickaxe from Odawa (an NPC standing in the Jungle) for 200 Sludge Juice - it drops Sludge Juice directly while mining Hard Stone.", OnClick = "https://hypixelskyblock.minecraft.wiki/w/Jungle_Pickaxe" },
        new() { Number = 5, Text = "Mine the grey Hard Stone blocks with your Jungle Pickaxe. Each block has a 3% chance to drop Sludge Juice directly." },
        new() { Number = 6, Text = "You're doing it right when you collect: Sludge Juice. That's what we track for your coins/hour.", OnClick = WikiUrl },
        new() { Number = 7, Text = "Sell Sludge Juice on the Bazaar." },
        new() { Number = 8, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}
public class SludgeMiningGemMixtureTask : BaseMiningTask
{
    protected override string MethodName => "Sludge Mining (Gem Mixture)";
    protected override HashSet<string> Locations => ["Jungle", "Jungle Temple"];
    protected override HashSet<string> DetectionItems => ["SLUDGE_JUICE", "GEMSTONE_MIXTURE"];
    // Gemstone Mixture is NOT a drop - it is a Forge recipe (320 Sludge Juice + 4 Fine Jade +
    // 4 Fine Amber + 4 Fine Amethyst + 4 Fine Sapphire, 4h forge time). Model the conversion
    // honestly instead of double counting raw juice AND mixtures: assume every mined Sludge
    // Juice is fed into the forge, net the 16 fine gems it costs per mixture via FormulaCosts.
    // The Forge itself - not gathering speed - is almost always the bottleneck: assuming 5 Forge
    // slots at 4h/craft caps real throughput at 5/4 = 1.25 mixtures/h, far below the raw
    // juice/320 conversion rate, so the cap (not the gathering rate) drives the estimate. Juice
    // beyond what the capped forge rate consumes is not wasted - it is valued as a raw
    // SLUDGE_JUICE drop instead (sold directly rather than fed into a queued Forge slot).
    private const double SludgeJuicePerHour = 2000;
    private const double SludgeJuicePerMixture = 320;
    private const double AssumedForgeSlots = 5;
    private const double ForgeHoursPerMixture = 4;
    /// <summary>Real Forge throughput assuming 5 concurrent slots at 4h/craft each.</summary>
    private const double ForgeCapPerHour = AssumedForgeSlots / ForgeHoursPerMixture; // 1.25/h
    private const double UncappedMixtureRate = SludgeJuicePerHour / SludgeJuicePerMixture; // 6.25/h
    private const double MixtureRate = UncappedMixtureRate > ForgeCapPerHour ? ForgeCapPerHour : UncappedMixtureRate;
    private const double JuiceConsumedByForge = MixtureRate * SludgeJuicePerMixture;
    private const double LeftoverJuicePerHour = SludgeJuicePerHour - JuiceConsumedByForge;
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("GEMSTONE_MIXTURE", MixtureRate), new("HARD_STONE", 500),
        new("SLUDGE_JUICE", LeftoverJuicePerHour)
    ];
    protected override List<MethodDrop> FormulaCosts =>
    [
        new("FINE_JADE_GEM", MixtureRate * 4), new("FINE_AMBER_GEM", MixtureRate * 4),
        new("FINE_AMETHYST_GEM", MixtureRate * 4), new("FINE_SAPPHIRE_GEM", MixtureRate * 4)
    ];
    protected override List<RequiredItem> RequiredItems =>
        [new() { ItemTag = "JUNGLE_PICKAXE", Reason = "Only pickaxe with a chance to drop Sludge Juice while mining Hard Stone in the Jungle" }];
    protected override string HowTo =>
        "Mine Sludge Juice in the Jungle (Crystal Hollows) with a Jungle Pickaxe, then Forge it into "
        + "Gemstone Mixture (320 Sludge Juice + 4 Fine Jade/Amber/Amethyst/Sapphire gems each, 4h per craft). "
        + "Assuming 5 Forge slots running at once, the Forge caps real throughput at 5 crafts / 4h = 1.25 "
        + "mixtures/h - far below how fast Sludge Juice is gathered, so the Forge (not mining speed) is the "
        + "bottleneck. Sell the juice you can't queue into the Forge yet as raw Sludge Juice instead.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone_Mixture";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Get into the Crystal Hollows: you need Heart of the Mountain tier 4 and a Crystal Hollows Pass." },
        new() { Number = 2, Text = "Type /warp crystals to get close.", OnClick = "/warp crystals" },
        new() { Number = 3, Text = "Walk to the Jungle area inside the Crystal Hollows and buy a Jungle Pickaxe from Odawa (200 Sludge Juice, one time only).", OnClick = "https://hypixelskyblock.minecraft.wiki/w/Jungle_Pickaxe" },
        new() { Number = 4, Text = "Mine Hard Stone blocks with your Jungle Pickaxe to collect Sludge Juice. This step is exactly the same as Sludge Mining, so it counts for both." },
        new() { Number = 5, Text = "When you have a lot of Sludge Juice, type /warp forge to go to the Forge in the Dwarven Mines.", OnClick = "/warp forge" },
        new() { Number = 6, Text = "Craft Gemstone Mixture: 320 Sludge Juice + 4 Fine Jade + 4 Fine Amber + 4 Fine Amethyst + 4 Fine Sapphire Gemstones. It takes 4 hours to finish.", OnClick = WikiUrl },
        new() { Number = 7, Text = "With 5 Forge slots and 4 hours per craft, you can finish 1.25 Gemstone Mixtures per hour. Sell extra Sludge Juice directly while the slots are occupied." },
        new() { Number = 8, Text = "Sell your Gemstone Mixture and any leftover Sludge Juice on the Bazaar or Auction House." },
        new() { Number = 9, Text = "Check /cofl task again to see your real coins/hour." },
    ];
    // Shares "Sludge Mining"'s detection: Gemstone Mixture only ever comes out of the Forge (at
    // /warp forge, Dwarven Mines), never the Jungle where the juice is mined, so requiring this
    // task's own DetectionItems to show up there would mean it (and its "doing this now" doers)
    // never gets detected - see TaskClassifier.GetDerivedTaskNames / TaskPeriodFolder.FoldDerivedTasks.
    protected override string DerivedFrom => "Sludge Mining";
    protected override Dictionary<string, double> ConvertDerivedCounts(Dictionary<string, double> primaryItemCounts, double hours)
    {
        if (hours <= 0)
            return null;
        var juice = primaryItemCounts.GetValueOrDefault("SLUDGE_JUICE");
        if (juice <= 0)
            return null;
        var juicePerHour = juice / hours;
        var mixturesPerHour = Math.Min(juicePerHour / SludgeJuicePerMixture, ForgeCapPerHour);
        if (mixturesPerHour <= 0)
            return null;
        var leftoverJuicePerHour = Math.Max(0, juicePerHour - mixturesPerHour * SludgeJuicePerMixture);
        return new Dictionary<string, double>
        {
            ["GEMSTONE_MIXTURE"] = mixturesPerHour * hours,
            ["SLUDGE_JUICE"] = leftoverJuicePerHour * hours
        };
    }
}
// Kept as a class only (never registered, see TaskCatalog.IntentionallyUnregistered): there is no
// known "sludge -> coal" drop variant. Coal ore does not spawn in the Jungle sub-zone where Sludge
// Juice is mined, so this task's premise (mining sludge yields bonus Coal) is fabricated.
public class SludgeMiningCoalTask : BaseMiningTask
{
    protected override string MethodName => "Sludge Mining (Coal)";
    protected override HashSet<string> Locations => ["Jungle", "Jungle Temple"];
    protected override HashSet<string> DetectionItems => ["SLUDGE_JUICE", "ENCHANTED_COAL"];
    protected override List<MethodDrop> FormulaDrops => [new("SLUDGE_JUICE", 2000), new("ENCHANTED_COAL", 200)];
    protected override string HowTo => "Not a real method - Coal does not spawn in the Jungle sub-zone sludge is mined in.";
    protected override double ActionsPerHour => 3000;
}
public class ScathaMiningTask : BaseMiningTask
{
    protected override string MethodName => "Scatha Mining";
    // Stoneworms and Scathas spawn from Hard Stone tunnels in the Crystal Hollows; both drop Worm Membranes.
    protected override HashSet<string> Locations => ["Crystal Hollows"];
    // Worms drop membranes while tunnel mining, so they count even without the lucky pet. A Stoneworm (80%) or Scatha (20%)
    // spawns from 0.167% of the Hard Stone broken in the tunnels (wiki Stoneworm): the same activity, the shards count too.
    protected override HashSet<string> DetectionItems => ["PET_SCATHA", "WORM_MEMBRANE", "SHARD_STONEWORM", "SHARD_SCATHA"];
    protected override List<MethodDrop> FormulaDrops => [new("FINE_TOPAZ_GEM", 15), new("FINE_AMETHYST_GEM", 6), new("ROUGH_TOPAZ_GEM", 50), new("FINE_JADE_GEM", 3)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Scatha";
    protected override string HowTo => "Mine Hard Stone tunnels in the Crystal Hollows to spawn Stoneworms and Scathas. "
        + "Kill them for Worm Membranes and gemstones; Scathas can also drop a rare Scatha Pet.";
    protected override double ActionsPerHour => 1500;
}

// ── Powder Mining ──
public class PrecursorCityPowderMiningTask : BaseMiningTask
{
    protected override string MethodName => "Precursor City Powder Mining";
    protected override HashSet<string> Locations => ["Precursor Remnants", "Lost Precursor City"];
    protected override HashSet<string> DetectionItems =>
        new(PowderMiningEvidence.ChestLoot) { "MITHRIL_ORE", "ENCHANTED_MITHRIL", "ROUGH_SAPPHIRE_GEM" };
    // The profit driver here is Sapphire gemstones + Automaton robot parts, not just mithril.
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("ROUGH_SAPPHIRE_GEM", 2000), new("SYNTHETIC_HEART", 0.5), new("CONTROL_SWITCH", 0.5),
        new("SUPERLITE_MOTOR", 0.5), new("ROBOTRON_REFLECTOR", 0.5), new("FTX_3070", 0.5),
        new("ELECTRON_TRANSMITTER", 0.5), new("ENCHANTED_MITHRIL", 200)
    ];
    protected override string HowTo => "Mine mithril and hardstone in the Precursor City area for powder and mithril drops.";
    protected override double ActionsPerHour => 3500;
}
public class JunglePowderMiningTask : BaseMiningTask
{
    protected override string MethodName => "Jungle Powder Mining";
    protected override HashSet<string> Locations => ["Jungle", "Jungle Temple"];
    protected override HashSet<string> DetectionItems => new(PowderMiningEvidence.ChestLoot) { "MITHRIL_ORE", "ENCHANTED_MITHRIL" };
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_MITHRIL", 180), new("HARD_STONE", 500)];
    protected override string HowTo => "Mine mithril and hardstone in the Jungle area for powder and mithril drops.";
    protected override double ActionsPerHour => 3200;
}
public class MithrilDepositsPowderMiningTask : BaseMiningTask
{
    protected override string MethodName => "Mithril Deposits Powder Mining";
    // Restricted to its own zone (was island-wide "Crystal Hollows" before) - the new
    // CrystalHollowsPowderMiningTask below is the island-wide fallback for hard-stone/chest loot
    // found outside this specific zone.
    protected override HashSet<string> Locations => ["Mithril Deposits"];
    protected override HashSet<string> DetectionItems => new(PowderMiningEvidence.ChestLoot) { "MITHRIL_ORE", "ENCHANTED_MITHRIL" };
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_MITHRIL", 200)];
    protected override string HowTo => "Mine mithril ore in the Mithril Deposits (Crystal Hollows) for powder and mithril drops.";
    protected override double ActionsPerHour => 3500;
}
public class GoblinHoldoutPowderMiningTask : BaseMiningTask
{
    protected override string MethodName => "Goblin Holdout Powder Mining";
    // the rare blue goblin egg (audit 2026-11-27: 30 players)
    protected override HashSet<string> RareDrops => [.. base.RareDrops, "GOBLIN_EGG_BLUE"];
    protected override HashSet<string> Locations => ["Goblin Holdout", "Goblin Queen's Den"];
    protected override HashSet<string> DetectionItems => new(PowderMiningEvidence.ChestLoot) { "MITHRIL_ORE", "ENCHANTED_MITHRIL" };
    // Treasure chests spawned while mining hardstone here drop Goblin Eggs (the real profit driver).
    protected override List<MethodDrop> FormulaDrops => [new("GOBLIN_EGG", 200), new("ENCHANTED_MITHRIL", 180)];
    protected override string HowTo => "Mine mithril ore in the Goblin Holdout for powder and mithril drops.";
    protected override double ActionsPerHour => 3200;
}

/// <summary>
/// Island-wide fallback for Crystal Hollows hard-stone/treasure-chest mining that doesn't happen to
/// be in one of the four zone-specific powder mining tasks' own zones (2026-09 production log
/// finding: e.g. Mines of Divan, Khazad-dûm, Magma Fields, Crystal Nucleus all showed the same
/// HARD_STONE/chest-loot pattern). Lower <see cref="Priority"/> than the zone-specific tasks so they
/// win in their own zones; this only wins where none of them apply.
/// </summary>
public class CrystalHollowsPowderMiningTask : BaseMiningTask
{
    protected override string MethodName => "Crystal Hollows Powder Mining";
    // Treasure chests give Flawless gemstones.
    protected override HashSet<string> RareDrops =>
        UpgradedGems(new[] { "SAPPHIRE", "JASPER", "TOPAZ", "JADE", "AMBER", "AMETHYST", "RUBY" }.Select(g => $"FINE_{g}_GEM"));
    protected override HashSet<string> Locations => ["Crystal Hollows"];
    protected override HashSet<string> DetectionItems => PowderMiningEvidence.ChestLoot;
    protected override int Priority => -1;
    // Same HARD_STONE/h as the other powder mining tasks (JunglePowderMiningTask/SludgeMiningTask) -
    // no separate seed given for this island-wide fallback specifically.
    protected override List<MethodDrop> FormulaDrops => [new("HARD_STONE", 500)];
    protected override string HowTo =>
        "Mine Hard Stone anywhere in the Crystal Hollows (needs Mining 12 and a Crystal Hollows Pass "
        + "from Heart of the Mountain tier 4) - about 1 in 500 blocks uncovers a treasure chest with "
        + "powder and loot (Treasurite, Wishing Compass, Pickonimbus, ...). Mining Speed determines the "
        + "rate; Pristine does not help here.";
    protected override double ActionsPerHour => 3000;
}

// ── Ore mining - discovered from unclassified production revenue 2026-09-27 ──
public class MithrilMiningTask : BaseMiningTask
{
    protected override string MethodName => "Mithril Mining";
    protected override HashSet<string> Locations =>
        ["Rampart's Quarry", "Royal Mines", "Cliffside Veins", "Lava Springs", "Upper Mines", "Divan's Gateway", "Dwarven Mines"];
    // the island includes the Glacite Tunnels and The Forge: there Mithril and Titanium out-valued the Glacite
    // tasks and pulled tunnel and corpse loot into this task
    protected override HashSet<string> ExcludedZones => [.. SkyblockZones.GlaciteAndForgeZones];
    // TITANIUM_ORE/ENCHANTED_TITANIUM: Titanium is a chance replacement of Mithril blocks (needs
    // Breaking Power 5), boosted by the Titanium Insanium perk - not a separate mining method.
    protected override HashSet<string> DetectionItems => ["MITHRIL_ORE", "ENCHANTED_MITHRIL", "TITANIUM_ORE", "ENCHANTED_TITANIUM"];
    // 300/h assumed the Titanium Insanium perk (production median 95/period); 200/h is the
    // conservative seed for players without it.
    protected override List<MethodDrop> FormulaDrops => [new("MITHRIL_ORE", 3000), new("TITANIUM_ORE", 200)];
    // TITANIUM_DRILL_1 is the Titanium Drill DR-X355 (Breaking Power 7, NEU items/TITANIUM_DRILL_1.json),
    // the cheapest drill that mines both Mithril and Titanium fast.
    protected override List<RequiredItem> RequiredItems =>
        [new() { ItemTag = "TITANIUM_DRILL_1", Name = "Titanium Drill DR-X355", Reason = "Breaking Power 7 drill - mines Mithril and Titanium fast" }];
    protected override string HowTo =>
        "Mine Mithril ore (the Dwarven Mines need the Heart of the Mountain from Deep Caverns Chapter IV, and Breaking Power 4+) in the "
        + "Rampart's Quarry, Royal Mines, Cliffside Veins, Lava Springs or Upper Mines - each ore drops "
        + "1-5 Mithril and Mithril Powder, and Titanium veins spawn alongside the Mithril.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Mithril_Ore";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Unlock the Heart of the Mountain (Deep Caverns Chapter IV) - you need it (plus a pickaxe with Breaking Power 4+) to get into the Dwarven Mines." },
        new() { Number = 2, Text = "Get a Titanium Drill DR-X355 (Breaking Power 7 drill - mines Mithril and Titanium fast)." },
        new() { Number = 3, Text = "Type /warp mines to get close.", OnClick = "/warp mines" },
        new() { Number = 4, Text = "Go to Rampart's Quarry, Cliffside Veins, Upper Mines or Lava Springs and look for the light-blue/blue Mithril veins.", OnClick = WikiUrl },
        new() { Number = 5, Text = "Mine the Mithril veins - Titanium veins spawn alongside them, mine those too." },
        new() { Number = 6, Text = $"You're doing it right when you collect: {TaskItemNames.ReadableList(["MITHRIL_ORE", "TITANIUM_ORE"])}. That's what we track for your coins/hour." },
        new() { Number = 7, Text = "Sell Enchanted Mithril on the Bazaar." },
        new() { Number = 8, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}
public class GlaciteMiningTask : BaseGlaciteMiningTask
{
    protected override string MethodName => "Glacite Mining";
    // "Dwarven Base Camp" added - see TungstenMiningTask's comment.
    protected override HashSet<string> Locations => ["Glacite Tunnels", "Great Glacite Lake", "Dwarven Base Camp"];
    protected override HashSet<string> DetectionItems => ["GLACITE", "ENCHANTED_GLACITE"];
    // 349 Enchanted Glacite-equivalent/h per player (median, 32 players in tunnel/lake-only replay sessions, Nov 27–29).
    // Packed ice veins drop Glacite, which compacts 160:1: https://hypixelskyblock.minecraft.wiki/w/Glacite#Obtaining
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_GLACITE", 350)];
    // Glacite needs Breaking Power 9 (block strength 6000): the Mithril Mining drill (DR-X355, Breaking Power 7)
    // can't mine it. TITANIUM_DRILL_3 is the Titanium Drill DR-X555 (Breaking Power 9, NEU items/TITANIUM_DRILL_3.json).
    protected override List<RequiredItem> RequiredItems =>
        [new() { ItemTag = "TITANIUM_DRILL_3", Name = "Titanium Drill DR-X555", Reason = "Breaking Power 9 drill - Glacite has 6000 block strength" }];
    protected override string HowTo =>
        "Mine Glacite in the Glacite Tunnels, which need Heart of the Mountain tier VII (Secret Railroad "
        + "Pass) to enter. Glacite Mineshafts, which open from the tunnels, hold Glacite too. "
        + "Watch the Cold hazard - it reaches 100 and kills you, so warm up regularly.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Glacite";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Level Heart of the Mountain to tier VII and get the Secret Railroad Pass - both are needed to enter the Glacite Tunnels." },
        new() { Number = 2, Text = "Get a Titanium Drill DR-X555 (Breaking Power 9 drill - Glacite has 6000 block strength)." },
        new() { Number = 3, Text = GlaciteAccessNote },
        new() { Number = 4, Text = "Mine the Glacite ore veins in the Glacite Tunnels (Glacite Mineshafts, which open from the tunnels, hold Glacite too). Keep an eye on the Cold hazard meter - it reaches 100 and kills you, so warm up at a fire or heat source regularly.", OnClick = WikiUrl },
        new() { Number = 5, Text = $"You're doing it right when you collect: {TaskItemNames.ReadableList(["GLACITE", "ENCHANTED_GLACITE"])}. That's what we track for your coins/hour." },
        new() { Number = 6, Text = "Sell Glacite on the Bazaar." },
        new() { Number = 7, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}
// Mineshafts open randomly while mining in the Glacite Tunnels. Their corpse loot (scrap, jewels, goblin eggs,
// Ice Cold books, Shattered Locket) used to be booked into ordinary tunnel mining by whichever ore was mined
// (production 2026-10-10: 150 corpse-only periods unclassified). The zone belongs to this task alone.
public class GlaciteMineshaftTask : BaseGlaciteMiningTask
{
    private static readonly string[] Gems = ["AQUAMARINE", "CITRINE", "ONYX", "PERIDOT"];
    private static readonly string[] OtherShaftGems = ["AMBER", "AMETHYST", "JADE", "JASPER", "OPAL", "RUBY", "SAPPHIRE", "TOPAZ"];
    private static readonly string[] GemQualities = ["ROUGH", "FLAWED", "FINE", "FLAWLESS"];

    /// <summary>Frozen corpse loot, also what a period at the Base Camp must hold to count as a shaft run.</summary>
    private static readonly string[] CorpseLoot =
    [
        "GLACITE_JEWEL", "SUSPICIOUS_SCRAP", "GOBLIN_EGG", "GOBLIN_EGG_RED", "GOBLIN_EGG_YELLOW", "GOBLIN_EGG_GREEN",
        "GOBLIN_EGG_BLUE", "BEJEWELED_HANDLE", "GLACITE_AMALGAMATION", "ENCHANTMENT_ICE_COLD_1",
        "DWARVEN_OS_METALLIC_MINIS", "SHATTERED_PENDANT", "FROZEN_SCUTE"
    ];
    private static readonly string[] MithrilAndTitanium =
        ["MITHRIL_ORE", "ENCHANTED_MITHRIL", "TITANIUM_ORE", "ENCHANTED_TITANIUM"];

    protected override string MethodName => "Glacite Mineshafts";
    // Tunnel routes can include hard stone, mithril and titanium. In the Nov 27–29 replay, 77 of 80 unclassified
    // tunnel/lake mithril or titanium periods were within an hour of the same player's shafting.
    protected override HashSet<string> Locations => ["Glacite Mineshafts", "Dwarven Base Camp", "Glacite Tunnels", "Great Glacite Lake"];
    // Beats any other task that matches the zone through the Dwarven Mines island (Mithril Mining excludes it now).
    protected override int Priority => 1;
    protected override HashSet<string> DetectionItems =>
    [
        .. CorpseLoot,
        // forged from corpse keys/loot and also dropped by the corpses
        "UMBER_KEY", "TUNGSTEN_KEY", "SKELETON_KEY", "REFINED_UMBER", "REFINED_TUNGSTEN", "REFINED_MITHRIL", "REFINED_TITANIUM",
        "UMBER_PLATE", "TUNGSTEN_PLATE", "MITHRIL_PLATE",
        // mined in a shaft
        "GLACITE", "ENCHANTED_GLACITE", "TUNGSTEN", "ENCHANTED_TUNGSTEN", "UMBER", "ENCHANTED_UMBER",
        .. MithrilAndTitanium, "HARD_STONE", "ENCHANTED_HARD_STONE",
        // the item text ties it to gemstones during Mayor Cole's term; in production it mostly shows up in periods without
        // any gem, next to hard stone (2026-10-11)
        "GLOSSY_GEMSTONE",
        .. Gems.Concat(OtherShaftGems).SelectMany(g => GemQualities.Select(q => $"{q}_{g}_GEM")),
        "GLACITE_SHARD", "SHARD_LITTLEFOOT", "LITTLEFOOT_FLUFF", "DYE_FROSTBITTEN"
    ];
    // Loot is often booked right after leaving the shaft, but keys/refined/plates are forged at the camp too and
    // ore there is plain tunnel mining (Glacite/Tungsten/Umber Mining keep it). The tunnels can also spawn shafts
    // from mithril and titanium: https://hypixelskyblock.minecraft.wiki/w/Glacite_Tunnels#Glacite_Mineshafts
    // When an ore or gem already has its own tunnel task, that task keeps its tunnel periods.
    private static readonly string[] TunnelOwned =
    [
        "GLACITE", "ENCHANTED_GLACITE", "TUNGSTEN", "ENCHANTED_TUNGSTEN", "UMBER", "ENCHANTED_UMBER",
        .. Gems.SelectMany(g => GemQualities.Select(q => $"{q}_{g}_GEM"))
    ];
    private static readonly string[] TunnelRouteLoot = ["HARD_STONE", "ENCHANTED_HARD_STONE", "GLOSSY_GEMSTONE", .. MithrilAndTitanium];
    protected override Dictionary<string, HashSet<string>> ZoneDetectionItems => new()
    {
        ["Dwarven Base Camp"] = [.. CorpseLoot],
        ["Glacite Tunnels"] = [.. TunnelRouteLoot],
        ["Great Glacite Lake"] = [.. TunnelRouteLoot]
    };
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems => new()
    {
        ["Dwarven Base Camp"] = ["GLACITE", "ENCHANTED_GLACITE", "TUNGSTEN", "ENCHANTED_TUNGSTEN", "UMBER", "ENCHANTED_UMBER"],
        ["Glacite Tunnels"] = [.. TunnelOwned],
        ["Great Glacite Lake"] = [.. TunnelOwned]
    };
    // Measured per hour inside a shaft over 55 h from 130 players (2026-10-10).
    // https://hypixelskyblock.minecraft.wiki/w/Glacite_Mineshafts
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("UMBER", 12200), new("TUNGSTEN", 11200), new("HARD_STONE", 54700), new("TITANIUM_ORE", 1050),
        new("ENCHANTED_UMBER", 280), new("ENCHANTED_GLACITE", 254), new("ENCHANTED_TUNGSTEN", 160),
        new("SUSPICIOUS_SCRAP", 25), new("GLACITE_JEWEL", 16), new("GOBLIN_EGG_YELLOW", 8.3),
        new("GLACITE_AMALGAMATION", 1.06), new("BEJEWELED_HANDLE", 1.04), new("REFINED_UMBER", 0.73), new("REFINED_TUNGSTEN", 0.62),
        new("FLAWLESS_AQUAMARINE_GEM", 0.6), new("FLAWLESS_ONYX_GEM", 0.6), new("FLAWLESS_CITRINE_GEM", 0.58),
        new("FLAWLESS_PERIDOT_GEM", 0.55), new("ENCHANTMENT_ICE_COLD_1", 0.49)
    ];
    // Opening a corpse consumes its key, so keys show as negative counts.
    // https://hypixelskyblock.minecraft.wiki/w/Frozen_Corpses
    protected override List<MethodDrop> FormulaCosts => [new("UMBER_KEY", 1.24), new("TUNGSTEN_KEY", 1.27)];
    protected override IEnumerable<TaskBreakdownLine> BreakdownLinesFor(TaskEstimate estimate, MayorSnapshot mayor)
        => [BreakdownLines.MineshaftKeys(estimate)];
    // A Vanguard corpse consumes a Skeleton Key (forged, ~28M); no measured rate, so it only counts when observed, and only
    // with full value rates, which net observed costs into the rate.
    protected override HashSet<string> FullValueCostItems => ["SKELETON_KEY"];
    // Frozen corpses also drop these Forge items (wiki "Frozen Corpse": keys 0.67% from Lapis, plates 0.4-0.8% and Skeleton
    // Keys 0.34% from Umber/Tungsten, up to 13.9% keys, 10.6% Mithril Plates, 5.4% plates, 1.8% Skeleton Keys from
    // Vanguard). No corpses-per-hour rate to turn that into a formula drop, so they are only marked as loot here.
    protected override HashSet<string> RareDrops =>
    [
        "UMBER_KEY", "TUNGSTEN_KEY", "SKELETON_KEY", "MITHRIL_PLATE", "UMBER_PLATE", "TUNGSTEN_PLATE",
        "LITTLEFOOT_FLUFF", "DYE_FROSTBITTEN"
    ];
    // The pickaxe or drill is the player's choice; nothing here is required beyond the zone's own access.
    protected override List<RequiredItem> RequiredItems => [];
    protected override string HowTo =>
        "Mine in the Glacite Tunnels until a Glacite Mineshaft opens (Heart of the Mountain tier VII); gemstones fill the "
        + "shaft counter fastest and hard stone not at all. Loot the frozen "
        + "corpses inside (Lapis needs no key, Umber/Tungsten/Vanguard corpses need an Umber/Tungsten/Skeleton Key) "
        + "and mine the shaft's veins.";
    protected override double ActionsPerHour => 3000;
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Level Heart of the Mountain to tier VII - the Glacite Tunnels, and with them the mineshafts, need it." },
        new() { Number = 2, Text = GlaciteAccessNote },
        new() { Number = 3, Text = "Keep mining ore in the Glacite Tunnels - a Glacite Mineshaft opens at random and you can enter it from there." },
        new() { Number = 4, Text = "Loot the frozen corpses inside. Lapis corpses open without a key, Umber, Tungsten and Vanguard corpses need an Umber, Tungsten or Skeleton Key." },
        new() { Number = 5, Text = "Mine the ore veins of the shaft on the way." },
        new() { Number = 6, Text = "You're doing it right when you collect: Suspicious Scrap, Glacite Jewel, Goblin Eggs. That's what we track for your coins/hour." },
        new() { Number = 7, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}
public class FlintMiningTask : BaseMiningTask
{
    protected override string MethodName => "Flint Mining";
    protected override HashSet<string> Locations => ["Gravel Mines"];
    protected override HashSet<string> DetectionItems => ["FLINT", "ENCHANTED_FLINT"];
    protected override List<MethodDrop> FormulaDrops => [new("FLINT", 3000)];
    protected override List<RequiredItem> RequiredItems =>
        [new() { ItemTag = "FLINT_SHOVEL", Name = "Flint Shovel", Reason = "Guarantees Flint from every Gravel block" }];
    // Early-game grind - no HotM tier or Gemstone Gauntlet involved, just skill and speed.
    public override List<StatFactor> StatFactors =>
    [
        new("skill:Mining", 0.7, 60), new("stat:Mining Speed", 0.3, 4000)
    ];
    protected override string HowTo =>
        "Craft a Flint Shovel (10 Flint + 2 Sticks, needs Gravel Collection II) and dig up Gravel blocks in "
        + "the Gravel Mines for guaranteed Flint.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Flint";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Type /warp spider to get close.", OnClick = "/warp spider" },
        new() { Number = 2, Text = "Go to the Gravel Mines.", OnClick = WhereWikiUrl },
        new() { Number = 3, Text = "Craft a Flint Shovel (10 Flint + 2 Sticks, needs Gravel Collection II) - it guarantees a Flint drop from every Gravel block you dig.", OnClick = WikiUrl },
        new() { Number = 4, Text = "Dig up the Gravel blocks with your Flint Shovel." },
        new() { Number = 5, Text = $"You're doing it right when you collect: {TaskItemNames.ReadableList(["FLINT", "ENCHANTED_FLINT"])}. That's what we track for your coins/hour." },
        new() { Number = 6, Text = "Sell Flint and Enchanted Flint on the Bazaar." },
        new() { Number = 7, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}

// Discovered from 24 h of production periods (2026-10-02/03, per-hour medians). No Opal task: production
// has no Opal period in a real zone.
public class RubyMiningTask : BaseMiningTask
{
    protected override string MethodName => "Ruby Mining";
    protected override HashSet<string> Locations => ["Crystal Hollows", "Jungle", "Mithril Deposits", "Precursor Remnants", "Magma Fields", "Goblin Holdout", "Mines of Divan", "Crystal Nucleus"];
    protected override HashSet<string> DetectionItems => ["FINE_RUBY_GEM", "FLAWED_RUBY_GEM", "ROUGH_RUBY_GEM"];
    // reseeded 2026-12-08 from the live community medians (35 h, 60 contributors), per quality as the items are booked; Rough
    // Ruby (375k/h) is left out, it is nearly worthless and above the plausible drop rate cap
    protected override List<MethodDrop> FormulaDrops => [new("FLAWED_RUBY_GEM", 80_000), new("FINE_RUBY_GEM", 220)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Ruby gemstone veins in the Crystal Hollows.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Ruby", WikiUrl, CrystalHollowsAccessNote, 6);
}
public class TopazMiningTask : BaseMiningTask
{
    protected override string MethodName => "Topaz Mining";
    protected override HashSet<string> Locations => ["Crystal Hollows", "Magma Fields", "Khazad-dûm"];
    protected override HashSet<string> DetectionItems => ["FINE_TOPAZ_GEM", "FLAWED_TOPAZ_GEM", "ROUGH_TOPAZ_GEM"];
    // reseeded 2026-12-08 from the live community medians (75 h, 88 contributors), per quality as the items are booked; Rough
    // Topaz (317k/h) is left out, it is nearly worthless and above the plausible drop rate cap
    protected override List<MethodDrop> FormulaDrops => [new("FLAWED_TOPAZ_GEM", 29_000), new("FINE_TOPAZ_GEM", 600)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Topaz gemstone veins in the Crystal Hollows.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Topaz", WikiUrl, CrystalHollowsAccessNote, 8);
}
public class AquamarineMiningTask : BaseGlaciteMiningTask
{
    protected override string MethodName => "Aquamarine Mining";
    protected override HashSet<string> Locations => ["Glacite Tunnels", "Great Glacite Lake", "Dwarven Base Camp"];
    protected override HashSet<string> DetectionItems => ["FINE_AQUAMARINE_GEM", "FLAWED_AQUAMARINE_GEM", "ROUGH_AQUAMARINE_GEM"];
    // reseeded 2026-12-08 from the live community medians (51 h, 207 contributors), per quality as the items are booked
    protected override List<MethodDrop> FormulaDrops => [new("FLAWED_AQUAMARINE_GEM", 5_600), new("FINE_AQUAMARINE_GEM", 180)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Aquamarine gemstone veins in the Glacite Tunnels.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Aquamarine", WikiUrl, GlaciteAccessNote, 9);
}
public class CitrineMiningTask : BaseGlaciteMiningTask
{
    protected override string MethodName => "Citrine Mining";
    protected override HashSet<string> Locations => ["Glacite Tunnels", "Great Glacite Lake", "Dwarven Base Camp"];
    protected override HashSet<string> DetectionItems => ["FINE_CITRINE_GEM", "FLAWED_CITRINE_GEM", "ROUGH_CITRINE_GEM"];
    // reseeded 2026-12-08 from the live community medians (55 h, 189 contributors), per quality as the items are booked
    protected override List<MethodDrop> FormulaDrops => [new("FLAWED_CITRINE_GEM", 6_200), new("FINE_CITRINE_GEM", 175)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Citrine gemstone veins in the Glacite Tunnels.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Citrine", WikiUrl, GlaciteAccessNote, 9);
}
public class OnyxMiningTask : BaseGlaciteMiningTask
{
    protected override string MethodName => "Onyx Mining";
    protected override HashSet<string> Locations => ["Glacite Tunnels", "Great Glacite Lake", "Dwarven Base Camp"];
    protected override HashSet<string> DetectionItems => ["FINE_ONYX_GEM", "FLAWED_ONYX_GEM", "ROUGH_ONYX_GEM"];
    // reseeded 2026-12-08 from the live community medians (61 h, 198 contributors), per quality as the items are booked
    protected override List<MethodDrop> FormulaDrops => [new("FLAWED_ONYX_GEM", 11_000), new("FINE_ONYX_GEM", 130)];
    protected override string HowTo => "Use a mining tool with sufficient Breaking Power to mine Onyx gemstone veins in the Glacite Tunnels.";
    protected override double ActionsPerHour => 3000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Gemstone";
    protected override List<TaskStep> Steps => GemstoneSteps("Onyx", WikiUrl, GlaciteAccessNote, 9);
}

// Fossil Excavation: Suspicious Scrap is spent at the Fossil Research Center and yields the fossils.
// The scrap itself is a mining by-product (production 2026-10-03: 250 Glacite/Umber/Tungsten periods held
// one), so only the fossils prove the excavation.
public class FossilExcavationTask : BaseGlaciteMiningTask
{
    protected override string MethodName => "Fossil Excavation";
    protected override HashSet<string> Locations => ["Fossil Research Center", "Dwarven Base Camp", "Glacite Tunnels", "Great Glacite Lake"];
    protected override HashSet<string> DetectionItems =>
    [
        "FOSSIL_THE_FISH", "CLUBBED_FOSSIL", "FOOTPRINT_FOSSIL", "TUSK_FOSSIL",
        "WEBBED_FOSSIL", "SPINE_FOSSIL", "UGLY_FOSSIL", "CLAW_FOSSIL",
        // credited from the excavation summary in chat, it never passes the inventory
        "ESSENCE_FOSSIL"
    ];
    // The excavator pays out mostly ore and gems, so at the research center any of them proves the excavation too
    // (20 of 47 periods there had spent scrap but no fossil, 2026-10-11). Elsewhere only the fossils do. The flawed gems are
    // the excavator's most common gem payout; no gem mining task is done in the research center (they list the tunnels), so
    // this zone scoped list takes no mining period from them.
    protected override Dictionary<string, HashSet<string>> ZoneDetectionItems => new()
    {
        ["Fossil Research Center"] =
        [
            .. DetectionItems, "ENCHANTED_UMBER", "ENCHANTED_TUNGSTEN", "ENCHANTED_GLACITE", .. ExcavatedGemTags,
            "ENCHANTMENT_PALEONTOLOGIST_1"
        ]
    };
    private static readonly string[] ExcavatedGems = ["PERIDOT", "AQUAMARINE", "ONYX", "CITRINE"];
    private static IEnumerable<string> ExcavatedGemTags
        => ExcavatedGems.SelectMany(gem => new[] { $"FLAWED_{gem}_GEM", $"FINE_{gem}_GEM" });
    // Spent scrap is a negative count: it classifies a period whose loot was booked elsewhere and survives folding as a cost.
    protected override HashSet<string> EvidenceItems => ["SUSPICIOUS_SCRAP"];
    // A Dwarven Base Camp period that only holds spent scrap ties with Glacite Mineshafts (Priority 1, scrap is corpse
    // loot there) on value and must go to the excavation.
    protected override int Priority => 2;
    /// <summary>Excavations (scraps spent) an hour the formula is written for.</summary>
    internal const double ScrapsPerHour = 120;
    /// <summary>
    /// Fossil Essence per excavation: the community aggregate of 2026-10-26..11-28 (35 h, 120 players, 8,414 scraps) paid 33.6,
    /// Loki 47.5 per paying summary line. The wiki base without chisel gemstones is 21.3 (11.5 rolls); Peridot and Onyx in the
    /// chisel raise it. The old seed of 21 made the withheld essence bound below take a third of the observed essence.
    /// </summary>
    internal const double EssencePerScrap = 33.3;
    /// <summary>
    /// Fossil Essence per excavation with the best chisel: a Perfect Chisel with Peridot gems gives +200% essence (wiki, Fossil
    /// Research Center), 21.3 x 3 = 64, and the Perfect Chisel players in production got about 66 (Loki, 2026-10-20). Only the
    /// withheld essence bound uses it: an observed scrap may have bought this much essence.
    /// </summary>
    internal const double BestChiselEssencePerScrap = 66;
    protected override double ObservedSpendYieldBound => BestChiselEssencePerScrap / EssencePerScrap;
    private static MethodDrop PerScrap(string tag, double perScrap) => new(tag, perScrap * ScrapsPerHour);

    /// <summary>
    /// The share of the excavator's drop table a player uncovers: the table (Fossil Excavator wiki page, 11.5 rolls, one row per
    /// ore and per gem type) gives 2.49 of each enchanted ore per excavation, the community aggregate 0.82-0.94 (mean 0.87,
    /// 8,414 scraps). The gems, unobserved before the sack gem fix e347ff6, get the same share.
    /// </summary>
    private const double UncoveredShare = 0.87 / 2.49;
    private static MethodDrop Uncovered(string tag, double perScrapInTable) => PerScrap(tag, perScrapInTable * UncoveredShare);

    // Per scrap: the ores as observed, the gems as the table's 37.3 Flawed and 0.53 Fine per type times the uncovered share,
    // the fossils from the community aggregate. Claw and Helix fossils left the excavator on 2026-04-30.
    protected override List<MethodDrop> FormulaDrops =>
    [
        PerScrap("ESSENCE_FOSSIL", EssencePerScrap),
        PerScrap("ENCHANTED_UMBER", 0.83), PerScrap("ENCHANTED_TUNGSTEN", 0.83), PerScrap("ENCHANTED_GLACITE", 0.83), PerScrap("GLACITE", 0.7),
        .. ExcavatedGems.Select(gem => Uncovered($"FLAWED_{gem}_GEM", 37.3)),
        .. ExcavatedGems.Select(gem => Uncovered($"FINE_{gem}_GEM", 0.53)),
        PerScrap("ENCHANTMENT_PALEONTOLOGIST_1", 0.033), PerScrap("FOSSIL_THE_FISH", 0.016),
        PerScrap("TUSK_FOSSIL", 0.0098), PerScrap("FOOTPRINT_FOSSIL", 0.0089), PerScrap("CLUBBED_FOSSIL", 0.0086),
        PerScrap("WEBBED_FOSSIL", 0.0085), PerScrap("SPINE_FOSSIL", 0.0079), PerScrap("UGLY_FOSSIL", 0.006)
    ];
    protected override List<MethodDrop> FormulaCosts => [new("SUSPICIOUS_SCRAP", ScrapsPerHour)];
    // The reference drop ESSENCE_FOSSIL is credited from chat and was observed at 7.2x its old 2,520 seed (2026-11-12), which
    // scaled the scrap cost to 864 scraps an hour and the task to -19M/h. No double count of the essence could be proven in the
    // listener (one credit per summary line, never through inventory or sacks), so the bound holds on both sides: the scrap
    // cost never exceeds the seeded 120 scraps an hour, and the essence beyond 1x its seed is not counted as revenue
    // either (MethodTask.WithheldReferenceValue). Spent scrap that was actually observed is a negative count and replaces
    // that much of this estimate, and it pays for as much essence as the best chisel would have bought with it
    // (BestChiselEssencePerScrap each).
    protected override double MaxCostScale => 1.0;
    // no gauntlet needed: the excavator is an NPC machine
    protected override List<RequiredItem> RequiredItems => [];
    protected override string HowTo =>
        "Bring Suspicious Scrap (found while mining in the Glacite Mineshafts) to the Fossil Research Center "
        + "in the Dwarven Base Camp and excavate it for fossils; the main payout is Fossil Essence, which sells on the "
        + "Bazaar, and Peridot gems in the chisel raise it.";
    protected override double ActionsPerHour => 120;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Fossil_Research_Center";
}

// ── Pure ores (production 2026-10-02/03) ──
public class GoldMiningTask : BaseMiningTask
{
    protected override string MethodName => "Gold Mining";
    // "Golemforge" (SkyBlock 0.28) covers its Gold Mine zone; without a Smelting Talisman the veins drop Raw Gold (wiki
    // Golemforge, items API RAW_GOLD, 2026-12-08)
    protected override HashSet<string> Locations => ["Golemforge", "Gunpowder Mines", "Royal Mines", "Mines of Divan"];
    internal static readonly string[] Ores = ["GOLD_INGOT", "GOLD_ORE", "RAW_GOLD", "ENCHANTED_GOLD", "ENCHANTED_GOLD_BLOCK"];
    protected override HashSet<string> DetectionItems => [.. Ores];
    protected override List<MethodDrop> FormulaDrops => [new("GOLD_INGOT", 800)];
    // Mines of Divan (Crystal Hollows) is where the gold is actually mined; the Gold Mine and the others stay detected.
    protected override string Where => "Mines of Divan";
    protected override string HowTo =>
        "Mine gold ore in the Mines of Divan in the Crystal Hollows with a pickaxe. "
        + "The Gold Mine of the Golemforge (after Golemforge Chapter II), the Gunpowder Mines and the Royal Mines work too.";
    protected override double ActionsPerHour => 800;
}
public class IronMiningTask : BaseMiningTask
{
    protected override string MethodName => "Iron Mining";
    // SkyBlock 0.28: the Iron Mine of the Golemforge (Chapter I) is "the primary source of Iron Ingots"; without a Smelting
    // Talisman its veins drop Raw Iron (wiki Golemforge, items API RAW_IRON, 2026-12-08). The island key covers the zone.
    protected override HashSet<string> Locations => ["Golemforge", "Gunpowder Mines", "Royal Mines"];
    internal static readonly string[] Ores = ["IRON_INGOT", "IRON_ORE", "RAW_IRON", "ENCHANTED_IRON", "ENCHANTED_IRON_BLOCK"];
    protected override HashSet<string> DetectionItems => [.. Ores];
    protected override List<MethodDrop> FormulaDrops => [new("IRON_INGOT", 450)];
    protected override string Where => "Iron Mine";
    protected override string HowTo =>
        "Mine the iron veins in the Iron Mine of the Golemforge (/warp golem, opens with Golemforge Chapter I) with a pickaxe; "
        + "a Smelting Talisman turns the Raw Iron into Iron Ingots. The Gunpowder Mines and Royal Mines work too.";
    protected override double ActionsPerHour => 450;
}
public class LapisMiningTask : BaseMiningTask
{
    protected override string MethodName => "Lapis Mining";
    protected override HashSet<string> Locations => ["Lapis Quarry"];
    // Lapis Zombies drop the armor and the shard: 93% of this task's value was zombie loot (audit 2026-12-08), so such a
    // period is Lapis Zombie (Hunting).
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems => new() { ["Lapis Quarry"] = LapisZombieLoot };
    internal static readonly HashSet<string> LapisZombieLoot =
    [
        "LAPIS_ARMOR_HELMET", "LAPIS_ARMOR_CHESTPLATE", "LAPIS_ARMOR_LEGGINGS", "LAPIS_ARMOR_BOOTS", "SHARD_LAPIS_ZOMBIE"
    ];
    // ...but a single zombie drop must not veto real mining: a period with lapis volume (half the 6,400/h seed, or its
    // compacted form) is Lapis Mining whatever dropped next to it (a stray armor piece is ~1M of a 30 minute period)
    protected override BulkItemRule BulkClaim => LapisBulk;
    internal static readonly BulkItemRule LapisBulk = new(
        new Dictionary<string, int> { ["INK_SACK:4"] = 3200, ["ENCHANTED_LAPIS_LAZULI"] = 20 });
    protected override HashSet<string> DetectionItems => ["INK_SACK:4", "ENCHANTED_LAPIS_LAZULI", "ENCHANTED_LAPIS_LAZULI_BLOCK"];
    protected override List<MethodDrop> FormulaDrops => [new("INK_SACK:4", 6400)];
    protected override string HowTo => "Mine lapis ore in the Lapis Quarry with a pickaxe.";
    protected override double ActionsPerHour => 6400;
}
public class EmeraldMiningTask : BaseMiningTask
{
    protected override string MethodName => "Emerald Mining";
    protected override HashSet<string> Locations => ["Slimehill"];
    protected override HashSet<string> DetectionItems => ["EMERALD", "ENCHANTED_EMERALD", "ENCHANTED_EMERALD_BLOCK"];
    protected override List<MethodDrop> FormulaDrops => [new("EMERALD", 1300)];
    protected override string HowTo => "Mine emerald ore in Slimehill with a pickaxe.";
    protected override double ActionsPerHour => 1300;
}

// ── Golemforge (SkyBlock 0.28 "Mining Remastered", 2026-12-08) ──
/// <summary>
/// Copper from the Golemforge, the first mining island since SkyBlock 0.28 (items API: new COPPER_INGOT collection, RAW_COPPER,
/// COPPER_ORE, ENCHANTED_COPPER_INGOT/_BLOCK). The Copper Mine is open by default and "the primary source of Copper Ingots";
/// its veins drop Raw Copper unless a Smelting Talisman is held (wiki Copper_Mine/Golemforge, 2026-12-08). Live periods of
/// the release day hold copper at the Copper Mine (up to 55k ingots) and a few ingots in the town (Golemforge).
/// No formula seed: neither the wiki nor the patch notes give a rate, so the estimate waits for community data.
/// A negative Raw Copper count (smelted at a furnace) is no mining evidence. The veins sit in stone: Cobblestone Mining is
/// vetoed on the Golemforge for a period holding copper (see CobblestoneMiningTask.ZoneExcludedItems), so a copper period
/// is Copper Mining even while Raw Copper has no price, and a cobblestone period without copper stays Cobblestone Mining.
/// </summary>
public class CopperMiningTask : BaseMiningTask
{
    protected override string MethodName => "Copper Mining";
    /// <summary>The stone broken next to the Golemforge's ores (see GolemheartMiningTask).</summary>
    internal static readonly string[] GolemforgeCobblestone = ["COBBLESTONE", "ENCHANTED_COBBLESTONE"];
    internal static readonly string[] Ores =
        ["COPPER_INGOT", "RAW_COPPER", "COPPER_ORE", "COPPER_BLOCK", "ENCHANTED_COPPER_INGOT", "ENCHANTED_COPPER_BLOCK"];
    protected override HashSet<string> Locations => ["Golemforge"];
    protected override HashSet<string> DetectionItems => [.. Ores];
    protected override string Where => "Copper Mine";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Copper_Mine";
    protected override string HowTo =>
        "Use /warp golem (Mining I) and mine the copper veins in the Copper Mine with a pickaxe. Without a Smelting Talisman "
        + "they drop Raw Copper, with one Copper Ingots. Compact them into Enchanted Copper Ingots and sell them on the Bazaar, "
        + "or spend them at Golemsmith Gertrude on Copper Engines.";
}

/// <summary>
/// Golemheart Chambers from the Golemheart Mine of the Golemforge: connect magma to a Golemheart with a pickaxe, then trace its
/// pattern with a Golemheart Ripper (was the Rookie Pickaxe, ROOKIE_PICKAXE) or Golemheart Extractor (was the Lapis Pickaxe,
/// LAPIS_PICKAXE); 9 chambers make a Reassembled Golemheart (GOLEMHEART), which Golemsmith Gertrude takes for engines and
/// the Copper Golem pet (wiki Golemheart_Mine, items API, 2026-12-08). The miner breaks cobblestone on the way, so in the
/// Golemheart Mine cobblestone detects this task too and the priority wins the tie with Cobblestone Mining: a session that
/// found no chamber must count here, or the rate would only come from the lucky ones (selection on outcome, see the
/// Crystal Nucleus reset in TaskDataResets). No formula seed (no rate published yet).
/// </summary>
public class GolemheartMiningTask : BaseMiningTask
{
    protected override string MethodName => "Golemheart Mining";
    protected override HashSet<string> Locations => ["Golemheart Mine"];
    protected override HashSet<string> DetectionItems => ["GOLEMHEART_CHAMBER", "GOLEMHEART", .. CopperMiningTask.GolemforgeCobblestone];
    protected override int Priority => 1;
    protected override string Where => "Golemheart Mine";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Golemheart_Mine";
    protected override string HowTo =>
        "Use /warp golem (Mining I) and go to the Golemheart Mine. Connect the magma to a Golemheart with your pickaxe, then "
        + "trace the pattern on it with a Golemheart Ripper or Golemheart Extractor to extract a Golemheart Chamber. "
        + "Nine chambers make a Reassembled Golemheart; sell either on the Bazaar or spend them at Golemsmith Gertrude.";
}
