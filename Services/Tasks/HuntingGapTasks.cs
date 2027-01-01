using System;
using System.Collections.Generic;
using System.Linq;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

// ── Per-shard and per-method hunting tasks that used to hide inside broader tasks ──
// Every task here is keyed by its shard tags. A shard period always beats a location-only task of the same zone, and
// against another item-matched task the matched coin value decides, so these only take periods whose shards outweigh
// what the neighbouring task matched. Where a period must never move, ZoneExcludedItems vetoes it. Pinned in
// HuntingGapTasks.Tests.cs.

/// <summary>
/// A hunt that is not a weapon fight: the shard is lassoed, netted, clicked or fed, so the weapon ladder, Looting and
/// Combat level of <see cref="BaseHuntingTask"/> do not apply (same shape as <see cref="TikiHuntingTask"/>). The tool of the
/// hunt (see <see cref="HuntingGear"/>) is declared per task as <see cref="CatchGear"/>.
/// </summary>
public abstract class CritterHuntingTask : BaseHuntingTask
{
    public override List<StatFactor> StatFactors => [new("skill:Hunting", 1, 50)];
    /// <summary>The lasso, net or trap of the hunt; empty for a hunt that needs no tool.</summary>
    protected virtual List<RequiredItem> CatchGear => [];
    protected override List<RequiredItem> RequiredItems => CatchGear;
    protected override string ActionUnit => "catches";
    protected override List<DropEffect> Effects =>
    [
        new() { Name = "Hunting Fortune", Description = "Increases the amount of shards per capture", EstimatedMultiplier = 1.2 }
    ];
}

// Each protected tree takes one pot. Estimate a circuit of 12 trees every 30 minutes using Family-Sized pots.
// The 48h export recorded ~20 qualifying shards per nominal tracked hour on each of the Moonglade methods.
// https://hypixelskyblock.minecraft.wiki/w/Pots_of_Honeycomb
// https://hypixel.net/threads/august-24-skyblock-patch-notes.6142558/
public abstract class HoneyLatheringTask : CritterHuntingTask
{
    private const string FamilyPot = "FAMILY_SIZED_POT_OF_HONEYCOMB";
    private const double PotsPerHour = 24;
    private const double HoneycombPerHour = 12 * 1 + 8 * 2 + 4 * 3;

    protected override HashSet<string> ObservedCostItems =>
        ["FUN_SIZED_POT_OF_HONEYCOMB", FamilyPot, "JUMBO_POT_OF_HONEYCOMB", "BEHEMOTH_POT_OF_HONEYCOMB"];
    protected override List<MethodDrop> FormulaCosts => [new(FamilyPot, PotsPerHour)];
    protected override double ActionsPerHour => PotsPerHour;

    // 12 common, 8 uncommon and 4 rare spawns. Each gives one shard, an average of 3/6/12 enchanted logs,
    // and 1/2/3 enchanted honeycomb; the rare critter has a 15% chance to drop the local special resource.
    // https://hypixelskyblock.minecraft.wiki/w/Pots_of_Honeycomb
    // https://hypixel.net/threads/hypixel-skyblock-0-27-3-magic-find-rework-accessory-bag-revamp-and-more.6169127/
    protected static List<MethodDrop> LatheringDrops(string common, string uncommon, string rare, string logs, string special) =>
    [
        new("ENCHANTED_HONEYCOMB", HoneycombPerHour),
        new(common, 12), new(uncommon, 8), new(rare, 4),
        new(logs, 12 * 3 + 8 * 6 + 4 * 12), new(special, 4 * 0.15)
    ];

    // Observed pots are already subtracted by the caller. All four sizes count toward the pot requirement.
    protected override IEnumerable<string> AlternativesTo(string itemTag) => itemTag == FamilyPot ? ObservedCostItems : [];

    // Honeycomb avoids scaling the cost by the player's Hunting Fortune, which multiplies shards.
    protected override double UnobservedCount(MethodDrop cost, Dictionary<string, double> counts, double scaledHours)
        => counts.ContainsKey("ENCHANTED_HONEYCOMB") ? base.UnobservedCount(cost, counts, scaledHours) : 0;
}

// ── Honey lathering ──

public class MangroveHoneyLatheringTask : HoneyLatheringTask
{
    internal static readonly HashSet<string> LatheringShards = ["SHARD_MURKBAT", "SHARD_WOODLOUSE", "SHARD_STAG_BEETLE"];
    protected override string MethodName => "Mangrove Honey Lathering";
    protected override List<RequiredItem> CatchGear => HuntingGear.LassoOnly();
    // Island key, same as MangroveForagingTask
    protected override HashSet<string> Locations => ["Moonglade"];
    protected override string Where => "Murkwater Loch";
    protected override HashSet<string> DetectionItems => LatheringShards;
    // https://hypixelskyblock.minecraft.wiki/w/Murkbat
    protected override List<MethodDrop> FormulaDrops =>
        LatheringDrops("SHARD_STAG_BEETLE", "SHARD_WOODLOUSE", "SHARD_MURKBAT", "ENCHANTED_MANGROVE_LOG", "MANGCORE");
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Murkbat";
    protected override string HowTo => HuntingText.Steps(
        "Buy Pots of Honeycomb on the bazaar; Fun-Sized, Family-Sized, Jumbo and Behemoth pots all work.",
        "Go to Moonglade and find a Mangrove Tree that has a Tree Protection Order.",
        "Use one pot per protected tree and rotate between trees. A Family-Sized pot takes 30 minutes to attract a critter.",
        "Lasso it: a Murkbat drags you upward, so keep the lasso attached until it is caught; a Stag Beetle breaks free if it touches you.",
        "Sell the shards on the bazaar and keep the honeycomb and logs.");
    public override string Description =>
        "Apply Pots of Honeycomb to protected Mangrove Trees on Moonglade to spawn critters, then catch them for their shards. Each pot spawns a Murkbat (1 in 6), a Woodlouse (1 in 3) or a Stag Beetle (1 in 2). Every catch also drops Enchanted Honeycomb and Enchanted Mangrove Logs, and the Murkbat sometimes a Mangcore. You need a Lasso and pots from the bazaar.";
}

public class FigHoneyLatheringTask : HoneyLatheringTask
{
    protected override string MethodName => "Fig Honey Lathering";
    protected override List<RequiredItem> CatchGear => HuntingGear.LassoOnly();
    protected override HashSet<string> Locations => ["Moonglade"];
    protected override string Where => "Moonglade Marsh";
    protected override HashSet<string> DetectionItems => ["SHARD_HEWVER", "SHARD_HONEYMITE", "SHARD_HONEYHOG"];
    // https://hypixelskyblock.minecraft.wiki/w/Hewver
    protected override List<MethodDrop> FormulaDrops =>
        LatheringDrops("SHARD_HONEYHOG", "SHARD_HONEYMITE", "SHARD_HEWVER", "ENCHANTED_FIG_LOG", "FIGSTONE");
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Hewver";
    protected override string HowTo => HuntingText.Steps(
        "Buy Pots of Honeycomb on the bazaar.",
        "Go to Moonglade and use one pot per Fig Tree with a Tree Protection Order. Rotate between trees while the pots attract critters.",
        "Lasso a Hewver and reel it in before it reaches you; its snout breaks your lasso on contact.",
        "Lasso a Honeyhog the same way, since it charges you and breaks free on contact; capture a Honeymite with a Huntaxe and a Pocket Black Hole.",
        "Sell the shards on the bazaar.");
    public override string Description =>
        "Apply Pots of Honeycomb to protected Fig Trees on Moonglade to spawn a Hewver (1 in 6), a Honeymite (1 in 3) or a Honeyhog (1 in 2), and catch it for its shard. Every catch also drops Enchanted Honeycomb and Enchanted Fig Logs, and the Hewver sometimes a Figstone. You need a Lasso, plus a Huntaxe and a Pocket Black Hole for Honeymites.";
}

public class HelixHoneyLatheringTask : HoneyLatheringTask
{
    internal static readonly HashSet<string> LatheringShards = ["SHARD_HIVETHIEF", "SHARD_PARCHED", "SHARD_POLLENDART"];
    protected override string MethodName => "Helix Honey Lathering";
    protected override List<RequiredItem> CatchGear => HuntingGear.LassoOnly();
    // The Torrhus zones without the Safari, like Helix Foraging
    protected override HashSet<string> Locations => [.. TorrhusLandZones.WithoutSafari];
    protected override string Where => "Torrhus Canyon";
    protected override HashSet<string> DetectionItems => LatheringShards;
    // https://hypixelskyblock.minecraft.wiki/w/Hivethief
    protected override List<MethodDrop> FormulaDrops =>
        LatheringDrops("SHARD_POLLENDART", "SHARD_PARCHED", "SHARD_HIVETHIEF", "ENCHANTED_HELIX_LOG", "HELIXIS");
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Hivethief";
    protected override string HowTo => HuntingText.Steps(
        "Buy Pots of Honeycomb on the bazaar and warp to Torrhus.",
        "Use one pot per Helix Tree with a Tree Protection Order and rotate between trees while the pots attract critters.",
        "Lasso a Hivethief and hold on while it drags you up; lasso a Pollendart as it dives.",
        "A Parched is a mob that only axes hurt; capture it with a Huntaxe and a Pocket Black Hole, and note it can heal once.");
    public override string Description =>
        "Apply Pots of Honeycomb to protected Helix Trees on Torrhus to spawn a Hivethief (1 in 6), a Parched (1 in 3) or a Pollendart (1 in 2), and catch it for its shard. Every catch also drops Enchanted Honeycomb and Enchanted Helix Logs, and the Hivethief sometimes a Helixis. You need a Lasso, plus a Huntaxe and a Pocket Black Hole for the Parched.";
}

// ── Lotus Atoll critters ──

public class LotusLilyPadCrittersTask : CritterHuntingTask
{
    // https://hypixelskyblock.minecraft.wiki/w/Lotus_Atoll
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 10)];
    protected override string MethodName => "Lotus Lily Pad Critters";
    protected override List<RequiredItem> CatchGear => [HuntingGear.MediumNet("Catch the Flipflopper and Seashine")];
    // Island key, same as LotusAtollTask. The explosion's Lotus stays with Lotus Atoll when no critter shard dropped.
    protected override HashSet<string> Locations => ["Lotus Atoll"];
    protected override HashSet<string> DetectionItems => ["SHARD_SEA_SHINE", "SHARD_FLIP_FLOPPER"];
    // Site defaults: Flipflopper 17 and Seashine 7 per 5 minutes (the 50%:25% spawn odds), Flipflopper drops 32 Lotus and
    // 20% Silver Lotus, Seashine 1 Silver Lotus (wiki). Both calculators of the site are treated as one explosion stream.
    protected override List<MethodDrop> FormulaDrops =>
        [new("SHARD_FLIP_FLOPPER", 204), new("SHARD_SEA_SHINE", 84), new("LOTUS", 6528), new("LOTUS_SILVER", 125)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Lotus_Atoll";
    protected override string HowTo => HuntingText.Steps(
        "Travel to Lotus Atoll through the Ship Navigator on Backwater Bayou.",
        "Punch the loose lily pads into each other; the bigger pad absorbs the smaller one.",
        "When a pad reaches size 8 it floats up and explodes; everyone within 30 blocks who touched it gets the rewards.",
        "Net the Flipflopper (it knocks you back hard) and the Seashine (it teleports away and blinds you for 2 seconds when hit).",
        "More Tracking raises the spawn chances, and sea creatures also spawn from the explosion, so be ready to fight.");
    public override string Description =>
        "Push the floating lily pads on Lotus Atoll together until one reaches size 8 and explodes. Each explosion has a 50% chance to spawn a Flipflopper and a 25% chance to spawn a Seashine; net them for their shards, Lotus and Silver Lotus. You need Fishing 10 to reach Lotus Atoll and a Medium Fishing Net or better.";
}

public class TewtilHuntingTask : CritterHuntingTask
{
    // https://hypixelskyblock.minecraft.wiki/w/Lotus_Atoll
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 10)];
    protected override string MethodName => "Tewtil (Hunting)";
    protected override HashSet<string> Locations => ["Lotus Atoll"];
    protected override string Where => "Tewtil Tunnel";
    protected override HashSet<string> DetectionItems => ["SHARD_TEWTIL"];
    // The frogs fed are a negative count. Gold and Diamond frogs are refused by Tewtils.
    protected override HashSet<string> ObservedCostItems =>
        LotusAtollTask.FrogSpecies.SelectMany(f => new[] { "BRONZE", "SILVER" }.Select(t => $"{f}_{t}")).ToHashSet();
    // No FormulaDrops: the site default (25 Tewtils per 5 minutes, 900 frogs an hour) looks too high to seed the estimate,
    // the tracked data of players replaces it.
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Tewtil";
    protected override string HowTo => HuntingText.Steps(
        "Fish up Trophy Frogs on Lotus Atoll; Tewtils refuse Gold and Diamond frogs.",
        "Go to the Tewtil Tunnel or Lotus Eater's Cave, where most Tewtils swim.",
        "Feed one Tewtil three frogs; it grows with each one and explodes on the third.",
        "Collect the shard and the Lotus, then find the next Tewtil.");
    public override string Description =>
        "Feed Trophy Frogs to Tewtils on Lotus Atoll until they explode into a Tewtil shard. Tewtils cannot be damaged; three Bronze or Silver frogs make one explode, giving the shard and 8 Lotus. You need Fishing 10 and a supply of Trophy Frogs.";
}

public class LotumHuntingTask : CritterHuntingTask
{
    // https://hypixelskyblock.minecraft.wiki/w/Lotus_Atoll
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 10)];
    protected override string MethodName => "Lotum (Hunting)";
    protected override HashSet<string> Locations => ["Lotus Atoll"];
    protected override HashSet<string> DetectionItems => ["SHARD_LOTUM"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_LOTUM", 240), new("LOTUS", 1920)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Lotum";
    protected override string HowTo => HuntingText.Steps(
        "Travel to Lotus Atoll.",
        "Click a Lotum; it glows and jumps to the next lotus flower.",
        "Follow it and click again until it drops the shard (three jumps with the Frog Legs attribute instead of four).");
    public override string Description =>
        "Click Lotums around the water on Lotus Atoll until they give up their shard. Each click makes one jump to a nearby lotus flower, and after the fourth jump it drops its shard and 8 Lotus. No tool is needed, only Fishing 10 to reach the island.";
}

// ── Critter Safari biomes ──

/// <summary>
/// Unregistered 2026-12-08 (see <see cref="TaskCatalog.IntentionallyUnregistered"/>): a loot share run is no task of its own,
/// its shards are split by biome among the <see cref="CritterSafariBiomeTask"/>s (<see cref="CritterSafariLootShare"/>).
/// </summary>
public class CritterSafariPartyTask : MethodTask
{
    // Keep the historical task name/key; the chat marker proves a shared catch, not party membership.
    protected override string MethodName => "Critter Safari Party (Loot Share)";
    protected override string Category => "Hunting";
    protected override string ActionUnit => "catches";
    protected override HashSet<string> Locations => ["Critter Safari"];
    protected override HashSet<string> DetectionItems => [PseudoItems.SAFARI_LOOT_SHARE];
    protected override int MinLocationOnlyItems => 1;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Critter_Safari";
    protected override string HowTo => HuntingText.Steps(
        "Reach Hunting 15 and obtain a Safari Ticket from Miria's contests.",
        "Enter the Critter Safari through the Safari Manager in Torrhus Canyon; party membership is not required for shared catches.",
        "Spread out across the biomes and throw Critter Capsules at valuable critters; every player in the Safari receives shards from successful catches.",
        "Collect floor drops along the way and sell your shared shards on the bazaar.");
    public override string Description =>
        "Collect shared shards from other players' catches across the four Critter Safari biomes. Every player in the same Safari instance receives shards from a successful catch; the loot-share message does not establish party membership. You need Hunting 15 and a Safari Ticket, then enter through the Safari Manager in Torrhus Canyon.";
}

/// <summary>
/// The critters of each Critter Safari biome, keyed by the biome's task. Wiki Critter_Safari (checked 2026-12-08): 10 Haunted
/// and 9 in each other biome, no critter lives in two biomes, so a shard's biome is deterministic. Tags from
/// Coflnet.Sky.Core.Constants.ShardNames (each name maps to its upper-cased tag, "Mantis Shrimp" to MANTIS_SHRIMP).
/// </summary>
internal static class CritterSafariBiomes
{
    public const string Haunted = "Critter Safari: Haunted";
    public const string Forest = "Critter Safari: Forest";
    public const string Cavern = "Critter Safari: Cavern";
    public const string Icy = "Critter Safari: Icy";

    public static readonly IReadOnlyDictionary<string, HashSet<string>> ShardsByTask = new Dictionary<string, HashSet<string>>
    {
        [Haunted] =
        [
            "SHARD_HIDEONWALL", "SHARD_DOOMSPIRAL", "SHARD_GAZER", "SHARD_GIMMIEGOLD", "SHARD_HIDEYHO",
            "SHARD_DUPLICO", "SHARD_LITTERBUG", "SHARD_BLOODBAT", "SHARD_AREITA", "SHARD_SOLSNATCHER"
        ],
        [Forest] =
        [
            "SHARD_HIDEONFLOOR", "SHARD_FLUFFLING", "SHARD_MACAW", "SHARD_PARAKEET", "SHARD_BLUEBIRD",
            "SHARD_TREEFROG", "SHARD_WOODCHUCKER", "SHARD_FOXTROT", "SHARD_HONEYBUG"
        ],
        [Cavern] =
        [
            "SHARD_SNOOZLE", "SHARD_CHUCKWALLA", "SHARD_GEMZIE", "SHARD_SCRAPPY", "SHARD_ROCKMITE",
            "SHARD_FLITTER", "SHARD_DRIFTLING", "SHARD_SHYWORM", "SHARD_CAVERNFISH"
        ],
        [Icy] =
        [
            "SHARD_WUMPA", "SHARD_MANTIS_SHRIMP", "SHARD_BILLYGOAT", "SHARD_TROODON", "SHARD_NOZZLENOSE",
            "SHARD_POLARIS", "SHARD_STRONGARM", "SHARD_SHUDDERSQUID", "SHARD_TEPID"
        ]
    };

    /// <summary>The biome task whose critter drops <paramref name="tag"/>, null for any other item.</summary>
    public static string TaskOf(string tag)
        => ShardsByTask.FirstOrDefault(biome => biome.Value.Contains(tag)).Key;
}

/// <summary>
/// User decision 2026-12-08: "in a loot share party all biomes are covered just by different people, technically the loot
/// share should be attributed to the biome the shard is from (which is deterministic) and split across the biome tasks the
/// party is then the sum of all of them and there is no separate critter safari task". Every catch in the Safari gives every
/// player in it the shard (wiki Critter_Safari), so a run with the loot share marker (<see cref="PseudoItems.SAFARI_LOOT_SHARE"/>,
/// booked per shared shard) is split into one part per biome whose shards it holds: each part keeps that biome's shards and
/// the run's full time, as a party member covering that biome would have spent it. A biome task's rate is then the rate of
/// one biome, and a party's total is the sum of the biome rates. Everything that is no biome shard (floor drops, Safari
/// Essence, the marker, costs) stays with the run's classified biome. The parts' coin values add up to the run's (realized
/// value, zone value); their time does not, it is the run's time once per biome.
/// <para>
/// A run without the marker (solo, or recorded before the marker existed) is not split: it can not be told apart from a
/// player walking between biomes, and a time split would drop parts under the fold's two minute minimum.
/// </para>
/// </summary>
internal static class CritterSafariLootShare
{
    public static bool IsLootShare(Period period) => period.ItemsCollected?.GetValueOrDefault(PseudoItems.SAFARI_LOOT_SHARE) > 0;

    /// <summary>The parts of a loot share run with the shards of two or more biomes, else just <paramref name="period"/>.</summary>
    public static IReadOnlyList<Period> Parts(Period period, Func<string, double> unitValue)
    {
        if (!IsLootShare(period))
            return [period];
        var biomes = BiomesOf(period.ItemsCollected);
        if (biomes.Count < 2)
            return [period];
        var home = HomeBiome(period.DetectedTask, biomes, period.ItemsCollected, unitValue);
        var totalValue = PositiveValue(period.ItemsCollected, unitValue);
        return biomes.Select(biome => Part(period, biome, biome == home, totalValue, unitValue))
            .ToList();
    }

    /// <summary>A loot share run holding shards of a biome: the biome tasks count it, not the location-only fallback.</summary>
    public static bool BelongsToBiomes(Period period) => IsLootShare(period) && BiomesOf(period.ItemsCollected).Count > 0;

    /// <summary>
    /// A loot share session whose leading biome changes is still one run: every biome is covered by a party member, the
    /// split happens when it is folded. Flushing on the change would chop the run into pieces with partial time.
    /// </summary>
    public static bool IsSameRun(string sessionTask, string newTask, IReadOnlyDictionary<string, int> items)
        => items.GetValueOrDefault(PseudoItems.SAFARI_LOOT_SHARE) > 0
            && CritterSafariBiomes.ShardsByTask.ContainsKey(sessionTask ?? "")
            && CritterSafariBiomes.ShardsByTask.ContainsKey(newTask ?? "");

    /// <summary>The part of <paramref name="period"/> that <paramref name="biomeTask"/> counts (the whole period when it is not split).</summary>
    public static Period PartFor(Period period, string biomeTask, Func<string, double> unitValue)
        => Parts(period, unitValue).FirstOrDefault(part => part.DetectedTask == biomeTask) ?? period;

    private static List<string> BiomesOf(Dictionary<string, int> items)
        => items.Where(item => item.Value > 0).Select(item => CritterSafariBiomes.TaskOf(item.Key))
            .Where(biome => biome != null).Distinct().OrderBy(biome => biome, StringComparer.Ordinal).ToList();

    /// <summary>The biome that keeps the run's other items: the classified one, else the one with the most valuable shards.</summary>
    private static string HomeBiome(string detectedTask, List<string> biomes, Dictionary<string, int> items, Func<string, double> unitValue)
        => biomes.Contains(detectedTask)
            ? detectedTask
            : biomes.OrderByDescending(biome => PositiveValue(ItemsOf(items, biome, false), unitValue)).First();

    private static Dictionary<string, int> ItemsOf(Dictionary<string, int> items, string biome, bool withOtherItems)
        => items.Where(item => CritterSafariBiomes.TaskOf(item.Key) is { } owner ? owner == biome : withOtherItems)
            .ToDictionary(item => item.Key, item => item.Value);

    private static double PositiveValue(Dictionary<string, int> items, Func<string, double> unitValue)
        => items.Where(item => item.Value > 0).Sum(item => item.Value * unitValue(item.Key));

    private static Period Part(Period period, string biome, bool isHome, double totalValue, Func<string, double> unitValue)
    {
        var items = ItemsOf(period.ItemsCollected, biome, isHome);
        // a run of unpriced shards: its value stays whole with the home biome instead of vanishing
        var share = totalValue > 0 ? PositiveValue(items, unitValue) / totalValue : isHome ? 1 : 0;
        return new Period
        {
            PlayerUuid = period.PlayerUuid, Server = period.Server, Location = period.Location,
            StartTime = period.StartTime, EndTime = period.EndTime,
            Profit = (long)Math.Round(period.Profit * share),
            ItemsCollected = items, DetectedTask = biome,
            ZoneSeconds = period.ZoneSeconds == null ? null : new(period.ZoneSeconds),
            ZoneValue = period.ZoneValue?.ToDictionary(zone => zone.Key, zone => zone.Value * share),
            Gear = period.Gear, GearChanged = period.GearChanged,
            StatSums = period.StatSums, StatSamples = period.StatSamples, LastStatSampleAt = period.LastStatSampleAt
        };
    }
}

/// <summary>
/// One biome of the Critter Safari. The scoreboard only reports "Critter Safari", so the biome is told apart by the
/// shards that were caught (the biomes have disjoint critter lists, wiki Critter_Safari); the biome with the most
/// valuable matched shards wins. A run is bounded by capsules, not time, so there is no hourly formula. Not a
/// <see cref="BaseHuntingTask"/>: the weapon ladder is meaningless here, capsules do the catching.
/// A loot share run is split among the biome tasks by the biome of each shard (<see cref="CritterSafariLootShare"/>), each
/// with the run's full time, so "time" here is time spent covering one biome.
/// </summary>
public abstract class CritterSafariBiomeTask : MethodTask
{
    // https://hypixelskyblock.minecraft.wiki/w/Critter_Safari
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("hunting", 15)];
    protected override string Category => "Hunting";
    protected override string ActionUnit => "catches";
    protected override HashSet<string> Locations => ["Critter Safari"];
    protected override HashSet<string> DetectionItems => CritterSafariBiomes.ShardsByTask[MethodName];
    // a dedicated minigame instance: even a single shard is unambiguous
    protected override int MinLocationOnlyItems => 1;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Critter_Safari";
    protected override string HowTo => HuntingText.Steps(
        "Win a Safari Ticket in Miria's contest; better brackets give tickets with 40, 48 or 56 capsules instead of 32.",
        "Talk to the Safari Manager in Torrhus Canyon to enter, then walk to the biome.",
        "Throw Critter Capsules at the most valuable critters: commons are always caught, uncommons 75%, rares 50%, epics 25% and legendaries 5% of the time, and the 20th throw at a legendary is guaranteed.",
        "Pick up floor drops (marked by string) for Safari Essence, Hunting XP, shards or quest items.",
        "Sell the shards on the bazaar; every critter anyone catches also gives you its shard.",
        "In a loot share party each member covers a biome: every shard counts for the biome it comes from, so the party earns the sum of the biome rates.");

    internal override IReadOnlyList<Period> FoldParts(Period period, Func<string, double> unitValue)
        => CritterSafariLootShare.Parts(period, unitValue);

    protected override List<Period> OwnParts(List<Period> matched, TaskParams parameters)
    {
        if (!matched.Any(CritterSafariLootShare.IsLootShare))
            return matched;
        var prices = parameters.GetPrices();
        double UnitValue(string tag) => CoinValueRegistry.NonMarketValueOrNull(tag) ?? prices.GetValueOrDefault(tag);
        return matched.Select(period => CritterSafariLootShare.PartFor(period, MethodName, UnitValue)).ToList();
    }
}

public class CritterSafariHauntedTask : CritterSafariBiomeTask
{
    protected override string MethodName => CritterSafariBiomes.Haunted;
    public override string Description =>
        "Use your Critter Capsules in the Haunted biome of the Critter Safari, a haunted mansion with a small cave where the Doomspiral spawns. Hideonwall and Doomspiral are its most valuable critters; the Hideyho is found by playing hide and seek. You need Hunting 15 and a Safari Ticket from Miria's contests.";
}

public class CritterSafariForestTask : CritterSafariBiomeTask
{
    protected override string MethodName => CritterSafariBiomes.Forest;
    public override string Description =>
        "Use your Critter Capsules in the Forest biome of the Critter Safari, a network of trees with a small cave below. Hideonfloor and Fluffling are its most valuable critters, and the Birdfeeder summons a Bluebird, Parakeet or Macaw if you bring it food from floor drops. You need Hunting 15 and a Safari Ticket.";
}

public class CritterSafariCavernTask : CritterSafariBiomeTask
{
    protected override string MethodName => CritterSafariBiomes.Cavern;
    public override string Description =>
        "Use your Critter Capsules in the Cavern biome of the Critter Safari, a mine with raw gold veins and ore carts. Snoozle, Chuckwalla and Gemzie are its most valuable critters. You need Hunting 15 and a Safari Ticket.";
}

public class CritterSafariIcyTask : CritterSafariBiomeTask
{
    protected override string MethodName => CritterSafariBiomes.Icy;
    public override string Description =>
        "Use your Critter Capsules in the Icy biome of the Critter Safari. Wumpa is its most valuable critter. The biome has the Glacite Tunnels cold meter, so stay near campfires and out of the water. You need Hunting 15 and a Safari Ticket.";
}

// ── Torrhus ──

/// <summary>Torrhus sea creatures fished from the springs; their shards are charmed with a Salt. Island key: the shards only come from these creatures.</summary>
public class TorrhusSeaCreaturesHuntingTask : CritterHuntingTask
{
    protected override bool ScaleCostsByOutput => false;
    protected override IEnumerable<string> AlternativesTo(string itemTag) => FishingEvidence.ConsumableAlternatives(itemTag);
    internal static readonly HashSet<string> CreatureShards =
        ["SHARD_TORRID", "SHARD_SPRAWL", "SHARD_GIANT_ISOPOD", "SHARD_BRINELING", "SHARD_SILKBREEZE", "SHARD_HAGGARD"];
    protected override string MethodName => "Torrhus Sea Creatures (Hunting)";
    // The island key would include the Critter Safari, whose own shards stay with Critter Safari (like Helix Honey Lathering)
    protected override HashSet<string> Locations => [.. TorrhusLandZones.WithoutSafari];
    protected override string Where => "Spring Shallows";
    protected override HashSet<string> DetectionItems => CreatureShards;
    // A sea-creature shard qualifies the period; the drops and the logs it brings help it win over tree cutting.
    protected override HashSet<string> EvidenceItems =>
        [.. TorrhusFishingTask.CreatureLoot, .. TorrhusFishingTask.CatchByproducts];
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items)
        => HelixHoneyLatheringTask.LatheringShards.Any(tag => items.GetValueOrDefault(tag) > 0)
            || (!TorrhusFishingTask.CreatureLoot.Any(tag => items.GetValueOrDefault(tag) > 0)
                && (items.GetValueOrDefault("CHUM") <= 0 && TorrhusFishingTask.TreeGiftEvidence.Any(tag => items.GetValueOrDefault(tag) > 0)
                    || FishingEvidence.BulkLogsWithOneShard(items, "HELIX_LOG", "ENCHANTED_HELIX_LOG", CreatureShards)));
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 15)];
    // Rounded down from 54 replay sessions / 5.98h, representing fishing with a party. Hunt catches, shared
    // loot and rare material drops all contribute. The four rare drops (Veilshroom Bunch, Water Hyacinth, Helixis, Torrid
    // shard) were about 12.6M of the 24.3M/h gross at the 2026-11-29 prices, but production pooled only 2.47, 1.79, 4.26 and
    // 6.06 an hour of them, with a median of 0 over 12 players and 4.46h: a few lucky sessions carry them. They are seeded
    // at about a third of the pooled rates, which keeps the formula (about 15.1M/h net) below the live community rate of
    // 15.9M/h instead of 22.6M/h above it. Creature pools verified against:
    // https://hypixelskyblock.minecraft.wiki/w/Torrhus_Canyon#Sea_Creatures
    // https://hypixelskyblock.minecraft.wiki/w/Torrid https://hypixelskyblock.minecraft.wiki/w/Silkbreeze
    // https://hypixelskyblock.minecraft.wiki/w/Giant_Isopod https://hypixelskyblock.minecraft.wiki/w/Charm_Chance
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("ENCHANTED_HELIX_LOG", 600), new("ENCHANTED_RUBY_VEILSHROOM", 175),
        new("VEILSHROOM_BUNCH", 0.8), new("WATER_HYACINTH", 0.6), new("HELIXIS", 1.4), new("SUBLIME_SILK", 9),
        new("SHARD_TORRID", 2), new("SHARD_GIANT_ISOPOD", 20), new("SHARD_BRINELING", 35),
        new("SHARD_SPRAWL", 16), new("SHARD_HAGGARD", 55), new("SHARD_SILKBREEZE", 40)
    ];
    // https://hypixelskyblock.minecraft.wiki/w/Whale_Bait and https://hypixelskyblock.minecraft.wiki/w/Exalted_Lushlilac_Bonbon
    protected override List<MethodDrop> FormulaCosts => [new("WHALE_BAIT", 200), new("EXALTED_LUSHLILAC_BONBON", 1d / 24)];
    protected override HashSet<string> ObservedCostItems => [.. FishingEvidence.Baits, .. FishingEvidence.Salts];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Torrhus_Springs";
    protected override string HowTo => HuntingText.Steps(
        "Warp to Torrhus and fish in the Torrhus Springs, for example the Spring Shallows.",
        "Use a Salt before you kill a sea creature; your Charm Chance decides whether you get its shard.",
        "A Giant Isopod always appears at the top of the springs and dives to the Desert Temple once it is at half health, so follow it down.",
        "Sell the shards on the bazaar; Sublime Silk and Isopod Husk are rare bonus drops.");
    public override string Description =>
        "Fish in the water on Torrhus and kill the sea creatures with a Salt active to charm their shards. Haggard and Brineling are most of the catches; Sprawl, Torrid, Silkbreeze and Giant Isopod are rarer and their shards are worth more. They also drop Helix Logs and Ruby Veilshroom. Torrid needs Fishing 15, and Torrhus needs Foraging XII and Heart of the Forest tier 4.";
}

public class SepialotGoldolotHuntingTask : CritterHuntingTask
{
    protected override string MethodName => "Sepialot and Goldolot (Hunting)";
    protected override HashSet<string> Locations => ["Spring Depths", "Spring Path"];
    protected override string Where => "Spring Depths";
    protected override HashSet<string> DetectionItems => ["SHARD_GOLDOLOT", "SHARD_SEPIALOT"];
    // a Helix foraging period on the Spring Path that picked up one Goldolot stays with Helix Foraging
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems =>
        new() { ["Spring Path"] = ["HELIX_LOG", "ENCHANTED_HELIX_LOG"] };
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Sepialot";
    protected override string HowTo => HuntingText.Steps(
        "Go to the Spring Depths (underwater) or the Spring Path on Torrhus.",
        "Walk up to a Sepialot until a red warning sign appears over it.",
        "Stand still: after 5 seconds the sign turns yellow, and after 3 more seconds it disappears.",
        "Only then throw your net or lasso; throwing early scares it away.");
    public override string Description =>
        "Net Sepialots in the Spring Depths and on the Spring Path of Torrhus; one in five of them is a Goldolot, whose shard is worth far more. Each catch also drops Ruby Veilshroom. You need a Fishing Net or a Lasso and some patience.";
}

public class AntHuntingTask : CritterHuntingTask
{
    protected override List<RequiredItem> RequiredItems =>
        [HuntingGear.SkyMartVacuum("A vacuum is required to damage Ants")];
    protected override string MethodName => "Ant (Hunting)";
    protected override HashSet<string> Locations => ["Ant's Cave"];
    protected override HashSet<string> DetectionItems => ["SHARD_ANT", "SHARD_QUEEN_ANT"];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Ant";
    protected override string HowTo => HuntingText.Steps(
        "Swim down the Spring Depths on Torrhus and take the path to the Ant's Cave.",
        "Break Ant Hills and kill the Ants with a Vacuum while a Salt is active.",
        "Kill the Ants around a Queen Ant first; she cannot be damaged until they are dead.",
        "Leave a Huntrap in the cave for passive shards.");
    public override string Description =>
        "Kill Ants in the Ant's Cave on Torrhus with a Salt active to charm their shards. Ants are pests, so only a Vacuum damages them, and breaking an Ant Hill spawns 2-4 more. Huntraps in the cave catch Ant and Queen Ant shards.";
}

// ── Crystal Hollows, The Park, Crimson Isle ──

public class ThystHuntingTask : CritterHuntingTask
{
    protected override string MethodName => "Thyst (Hunting)";
    protected override List<RequiredItem> CatchGear => HuntingGear.LassoOnly();
    protected override HashSet<string> Locations => ["Crystal Hollows"];
    protected override string Where => "Jungle";
    protected override HashSet<string> DetectionItems => ["SHARD_THYST"];
    // live 2026-12-08: 38.6 Thyst shards/h (the 36 per 5 minutes site default, 432/h, was far above what players get)
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_THYST", 39)];
    /// <summary>
    /// Shards per hour from which a period is this task and no longer Thyst Mining (live: 38.6/h here against 1.6/h among
    /// the miners, so 12/h splits the two). Thyst Mining must use it as its BulkYield.
    /// </summary>
    internal static readonly BulkItemRule ShardBulk = new(new Dictionary<string, int> { ["SHARD_THYST"] = 12 });
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Thyst";
    protected override string HowTo => HuntingText.Steps(
        "Go to the Jungle in the Crystal Hollows and mine Amethyst.",
        "When a Thyst spawns, it leaps at you and hits for 250 damage.",
        "Lasso it (or kill it with a Salt active) to get the shard.",
        "Keep mining; the Armadillo pet's Tunneler ability also spawns Thysts.");
    public override string Description =>
        "Mine Amethyst in the Crystal Hollows and lasso the Thysts it spawns. Every Amethyst block you break has a 20% chance to spawn one, so you earn shards on top of your gemstones. You need a Lasso; a Salt also works.";
}

/// <summary>
/// Soul of the Alpha in the caves of The Park. Fallback for the same reason as Howling Spirit: the Sven Slayer task lists
/// these zones and a period with a Sven drop must stay with it. A weapon hunt (Huntaxe and Pocket Black Hole).
/// </summary>
public class SoulOfTheAlphaHuntingTask : BaseHuntingTask
{
    protected override string MethodName => "Soul of the Alpha (Hunting)";
    protected override string ActionUnit => "catches";
    protected override HashSet<string> Locations => ["Soul Cave", "Howling Cave", "Spirit Cave"];
    protected override string Where => "Howling Cave";
    protected override HashSet<string> DetectionItems => ["SHARD_SOUL_OF_THE_ALPHA"];
    protected override bool Fallback => true;
    // site default: 48 per 5 minutes
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_SOUL_OF_THE_ALPHA", 576)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Soul_of_the_Alpha";
    protected override string HowTo => HuntingText.Steps(
        "Go to the Howling Cave in The Park.",
        "Bring a Soul of the Alpha to low health with a Huntaxe and place a Pocket Black Hole to capture it.",
        "Place a Huntrap in the Howling Cave for extra shards while you are away.");
    public override string Description =>
        "Capture Souls of the Alpha in the caves of The Park for their shard. They spawn in the Soul Cave, Howling Cave and Spirit Cave. You need a Huntaxe and a Pocket Black Hole, or a Salt.";
}

public class DiveGhastHuntingTask : CritterHuntingTask
{
    protected override string MethodName => "Dive Ghast (Hunting)";
    protected override List<RequiredItem> CatchGear => HuntingGear.LassoOnly();
    // The ghasts fly over the Wasteland, where the scoreboard often shows the bare zone "Crimson Isle" (6 of 11 shard
    // periods 2026-11-30..12-07 were booked there and went to Crimson Isle Mobs or no task). Listing that zone means the
    // island key, so every other named zone is excluded: there a shard is a Hunting Box withdrawal, a trade or a missed
    // purchase, and its 141k value would take a lava fishing or mob period away from its task.
    protected override HashSet<string> Locations => ["Crimson Isle"];
    protected override HashSet<string> ExcludedZones =>
        [.. SkyblockZones.ZonesOf("Crimson Isle").Where(zone => zone is not ("Crimson Isle" or "The Wasteland" or "Forgotten Skull"))];
    protected override string Where => "The Wasteland";
    protected override HashSet<string> DetectionItems => ["SHARD_DIVE_GHAST"];
    // Production 2026-11-30..12-07: 8 players caught 26 shards in about 31 minutes of hunting (~50/h, night only; the
    // daytime wait is idle and not tracked). Seeded a bit lower, the community rate replaces it once 3 players are tracked.
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_DIVE_GHAST", 40)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Dive_Ghast";
    protected override string HowTo => HuntingText.Steps(
        "Go to the Wasteland near the Forgotten Skull at night. Use /warp skull if you have unlocked that travel scroll.",
        "Wear a Netherrack-Looking Sunshade to make them passive, or dodge their dives.",
        "Lasso one (or kill it with a Salt active) for the shard.");
    public override string Description =>
        "Lasso Dive Ghasts in the Wasteland on the Crimson Isle at night for their shard. They only spawn near the Forgotten Skull between 7 PM and 6 AM SkyBlock time, and they dive at you and explode instead of shooting fireballs. They also drop Ghast Tears.";
}

/// <summary>
/// Cinderbat on the Crimson Isle (caves under the Blazing Volcano). The old CinderbatTask (Galatea ember zones, still
/// unregistered) was wrong about the place; the shard tag is confirmed on the bazaar.
/// </summary>
public class CinderbatHuntingTask : CritterHuntingTask
{
    protected override string MethodName => "Cinderbat (Hunting)";
    protected override List<RequiredItem> CatchGear => HuntingGear.LassoOnly();
    protected override HashSet<string> Locations => ["Crimson Isle"];
    protected override string Where => "Blazing Volcano";
    protected override HashSet<string> DetectionItems => ["SHARD_CINDER_BAT"];
    // site default: 23 per 5 minutes
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_CINDER_BAT", 276)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Cinderbat";
    protected override string HowTo => HuntingText.Steps(
        "Search the caves under the Blazing Volcano for fire particles on the ceiling.",
        "Throw your Lasso before it flies off; Spider's Boots help you get closer.",
        "Check the bazaar before selling: buy orders for this shard are much lower than sell offers.");
    public override string Description =>
        "Catch Cinderbats in the caves under the Blazing Volcano on the Crimson Isle for their legendary shard. They hang from blocks without a nametag, surrounded by fire particles, and fly around fast once disturbed; they never attack. You need a Lasso, or a Huntaxe and a Pocket Black Hole, or a Salt.";
}
