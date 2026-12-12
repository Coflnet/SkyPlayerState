using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Real fishing evidence tags, split by water body - see the 2026-09 production log finding that
/// location-only fishing tasks (no DetectionItems) act as catch-alls for whole islands: "Water
/// Fishing" absorbed Hub Auction House/Bazaar Alley purchases, zombie slayer at Crypts/Graveyard and
/// farming at Farm; "Water Worm Fishing" absorbed Crystal Hollows hard-stone/powder mining; "Spooky
/// Fishing" absorbed wolf slayer at Soul Cave; "Crimson Fishing" absorbed spider/mage-outlaw/magma-cube
/// drops; "Oasis Fishing" absorbed rabbit/sheep drops. Every fishing task that isn't tied to its own
/// dedicated sea creature (Lotus Atoll, Magma Core, Flaming Worm, ...) now requires one of these tags
/// instead of matching on location + a generic 5-item floor.
/// </summary>
internal static class FishingEvidence
{
    /// <summary>Overworld/freshwater fishing drops - used by every non-lava, non-Bayou/Squid/Galatea/Lotus fishing task.</summary>
    public static readonly HashSet<string> Water =
    [
        "RAW_FISH", "RAW_FISH:1", "RAW_FISH:2", "RAW_FISH:3",
        "ENCHANTED_RAW_FISH", "ENCHANTED_RAW_SALMON", "ENCHANTED_CLOWNFISH", "ENCHANTED_PUFFERFISH",
        "PRISMARINE_SHARD", "PRISMARINE_CRYSTALS", "ENCHANTED_PRISMARINE_SHARD", "ENCHANTED_PRISMARINE_CRYSTALS",
        "SPONGE", "CLAY_BALL", "ENCHANTED_CLAY_BALL",
        "WATER_LILY", "ENCHANTED_WATER_LILY",
        "INK_SACK", "ENCHANTED_INK_SACK"
    ];

    /// <summary>Trophy Fish species (verified production tags) - crossed with <see cref="Tiers"/> below to build the 72 <c>SPECIES_TIER</c> tags in <see cref="Lava"/>.</summary>
    private static readonly string[] TrophyFishSpecies =
    [
        "BLOBFISH", "FLYFISH", "GOLDEN_FISH", "GUSHER", "KARATE_FISH", "LAVA_HORSE", "MANA_RAY", "MOLDFIN",
        "OBFUSCATED_FISH_1", "OBFUSCATED_FISH_2", "OBFUSCATED_FISH_3", "SKELETON_FISH", "SLUGFISH", "SOUL_FISH",
        "STEAMING_HOT_FLOUNDER", "SULPHUR_SKITTER", "VANILLE", "VOLCANIC_STONEFISH"
    ];
    private static readonly string[] Tiers = ["BRONZE", "SILVER", "GOLD", "DIAMOND"];

    private static readonly string[] LavaBaseDrops =
    [
        "MAGMA_FISH", "MAGMA_FISH_SILVER", "MAGMA_FISH_GOLD", "MAGMA_FISH_DIAMOND",
        "LUMP_OF_MAGMA", "MOOGMA_PELT", "CUP_OF_BLOOD", "PYROCLASTIC_SCALE", "FLAMING_HEART", "HORN_OF_TAURUS",
        // Lord Jawbus / Thunder drops (wiki-verified); production 2026-10-24 showed them alone in Crimson Isle periods
        "MAGMA_LORD_FRAGMENT", "ENCHANTMENT_ULTIMATE_FLASH_1"
    ];

    /// <summary>
    /// Shards of the Crimson Isle lava sea creatures. Tags from Coflnet.Sky.Core.Constants.ShardNames (Thunder, Lord Jawbus,
    /// Lava Leech, Taurus, Fire Eel, Magma Slug, Lava Flame), all seen in production: 4 days of lava zone periods
    /// (2026-12-03..07) had them in 864 periods of 71 players, 86% of them with other lava fishing loot (the rest held
    /// spent bait or nothing else). Moogma and Pyroclastic Worm have no shard.
    /// </summary>
    public static readonly HashSet<string> LavaSeaCreatureShards =
    [
        "SHARD_THUNDER", "SHARD_LORD_JAWBUS", "SHARD_LAVA_LEECH", "SHARD_TAURUS", "SHARD_FIRE_EEL", "SHARD_MAGMA_SLUG",
        "SHARD_LAVA_FLAME"
    ];

    /// <summary>
    /// Crimson Isle lava fishing drops - Magma Fish variants, Lava sea creature drops and shards, and every Trophy Fish tier tag.
    /// </summary>
    public static readonly HashSet<string> Lava = new(
        LavaBaseDrops.Concat(LavaSeaCreatureShards)
            .Concat(TrophyFishSpecies.SelectMany(species => Tiers.Select(tier => $"{species}_{tier}"))));

    // Real baits spent in the fishing zones of the 2026-11-27..29 replay, and the interchangeable salts. SkyBlock 0.28
    // (2026-12-08, items API) added the rarity baits COMMON_/UNCOMMON_/RARE_/MYTHIC_BAIT and renamed DARK_BAIT to Epic Bait,
    // LIGHT_BAIT to Legendary Bait and MINNOW_BAIT to Basic Bait (tags unchanged).
    public static readonly HashSet<string> Baits =
    [
        "BLESSED_BAIT", "CARROT_BAIT", "CORRUPTED_BAIT", "DARK_BAIT", "FISH_BAIT", "FROZEN_BAIT", "GLOWY_CHUM_BAIT",
        "HOT_BAIT", "HOTSPOT_BAIT", "ICE_BAIT", "LIGHT_BAIT", "MINNOW_BAIT", "SHARK_BAIT", "SPIKED_BAIT",
        "SPOOKY_BAIT", "TREASURE_BAIT", "WHALE_BAIT", "WOODEN_BAIT", "WORM_BAIT",
        "COMMON_BAIT", "UNCOMMON_BAIT", "RARE_BAIT", "MYTHIC_BAIT"
        // Not the 0.28 bait boxes (BOX_OF_FISHING_BAIT_*, 160 baits each): the baits are booked as spent when used (a live
        // Fishing Outpost period had -1 Box of Whale Bait next to -3 Whale Bait), so charging the opened box too would count
        // the same baits twice.
    ];

    /// <summary>
    /// Drops of the Hub sea creatures added by SkyBlock 0.28 (Fishing I, Fishing Outpost): Sea Walker (Walker Scute), Sea
    /// Archer (Soggy Skull), Sea Leech (Leech Sucker), Outpost Protector (Wilted Rose, still tagged ENDSTONE_ROSE), Hub Guardian
    /// (Glistening Scale) and Water Hydra (Hydra Heart, Water Hydra Head). Tags from the items API; all of them were seen in live
    /// Fishing Outpost periods on 2026-12-08. Raw Cod, Enchanted Raw Cod and Sponge are already <see cref="Water"/> evidence.
    /// </summary>
    public static readonly HashSet<string> HubSeaCreatures =
        ["WALKER_SCUTE", "SOGGY_SKULL", "LEECH_SUCKER", "ENDSTONE_ROSE", "GLISTENING_SCALE", "HYDRA_HEART", "WATER_HYDRA_HEAD"];

    /// <summary>Water evidence plus the Hub sea creature drops, for the tasks fishing the Hub.</summary>
    public static readonly HashSet<string> HubWater = new(Water.Concat(HubSeaCreatures));

    // The consumed Lushlilac Bonbons. The raw Lushlilac flower is their crafting input (and Birries loot), not a salt.
    public static readonly HashSet<string> Salts =
        ["LUSHLILAC_BONBON", "PRIME_LUSHLILAC_BONBON", "EXALTED_LUSHLILAC_BONBON"];

    public static IEnumerable<string> ConsumableAlternatives(string itemTag)
        => Baits.Contains(itemTag) ? Baits : Salts.Contains(itemTag) ? Salts : [];

    // A large pile of shared logs can come from cutting trees. One unsupported shard must not give it to fishing.
    public static bool BulkLogsWithOneShard(IReadOnlyDictionary<string, int> items, string logs, string enchantedLogs, IEnumerable<string> shards)
        => Math.Max(0, items.GetValueOrDefault(logs)) + 160L * Math.Max(0, items.GetValueOrDefault(enchantedLogs)) >= 4_000
            && shards.Sum(tag => Math.Max(0L, items.GetValueOrDefault(tag))) <= 1
            && items.GetValueOrDefault("CHUM") <= 0;
}

internal static class SpookyFishingEvidence
{
    /// <summary>Drops only spooky sea creatures give (mandatory for Spooky Fishing).</summary>
    public static readonly HashSet<string> Exclusive = [
        "WEREWOLF_SKIN", "SOUL_FRAGMENT", "DEEP_SEA_ORB",
        "LUCKY_HOOF", // Nightmare
        "PHANTOM_HOOK", "PHANTOM_ROD", // Phantom Fisher
        "PET_ITEM_VAMPIRE_FANG"
    ];
    /// <summary>
    /// Spooky-only drops that keep a period out of the shard-based Water Fishing (Hunting). Exactly the drops Spooky Fishing
    /// itself requires: candy alone is no proof (mobs drop it too), so a veto on it would leave a candy and shard period
    /// without any task.
    /// </summary>
    public static readonly HashSet<string> HuntingVeto = Exclusive;
    /// <summary>
    /// Optional extras that raise the matched value over plain Water Fishing. Must hold everything Water Fishing detects,
    /// the Hub sea creature drops of SkyBlock 0.28 included, or a pricey Leech Sucker would hand a spooky period to it.
    /// </summary>
    public static readonly HashSet<string> Evidence = new(FishingEvidence.HubWater)
        { "GREEN_CANDY", "PURPLE_CANDY", "PUMPKIN", "ENCHANTED_PUMPKIN", "SPOOKY_BAIT" };
    /// <summary>Rare drops of the Hub-side spooky tasks: the spooky sea creatures plus the Hub's own (SkyBlock 0.28).</summary>
    public static readonly HashSet<string> HubRareDrops = new(DeclaredLoot.SpookySeaCreatures.Concat(FishingEvidence.HubSeaCreatures));
}

// ── Base for all fishing tasks with shared metadata ──
public abstract class BaseFishingTask : MethodTask
{
    public override List<StatFactor> StatFactors =>
    [
        new("skill:Fishing", 0.35, 50),
        new("attr:Fishing Speed", 0.30, 10),
        new("gear:FISHING_ROD", 0.25, 9),
        new("pet:FLYING_FISH", 0.10, 100)
    ];
    protected override string Category => "Fishing";
    // sea creature drops every water body can give (Jawbus' vial, the festival shark's tooth, ...)
    protected override HashSet<string> RareDrops => DeclaredLoot.SeaCreatures;
    protected override string ActionUnit => "catches";
    protected override bool ScaleCostsByOutput => false;
    protected override IEnumerable<string> AlternativesTo(string itemTag) => FishingEvidence.ConsumableAlternatives(itemTag);
    // Spent bait is a real cost of every fishing method, so it is kept on all of them alike (a sibling that dropped it
    // ranked above one that kept it); a task without a formula bait cost only subtracts the measured spend.
    protected override HashSet<string> ObservedCostItems => FishingEvidence.Baits;
    // fishing on Galatea fills the contests too (the coupons are handed in minutes later)
    protected override LateRewardSpec LateReward => GalateaContestRewards.ForLocations(Locations);
    protected override List<DropEffect> Effects =>
    [
        new() { Name = "Fishing Speed", Description = "Higher fishing speed reduces time between catches", EstimatedMultiplier = 1.3 },
        new() { Name = "Sea Creature Chance", Description = "Increases the chance to fish up a sea creature", EstimatedMultiplier = 1.2 },
        new() { Name = "Lure enchantment", Description = "Reduces time between bites", EstimatedMultiplier = 1.15 }
    ];
}

// ── Regular Fishing (no sea creature hunting) ──
public class PiscaryFishingTask : BaseFishingTask
{
    protected override string MethodName => "Piscary Fishing";
    protected override HashSet<string> Locations => ["Piscary"];
    protected override HashSet<string> DetectionItems => FishingEvidence.Water;
    protected override bool ExcludeShardItems => true;
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 250), new("ENCHANTED_RAW_FISH", 25)];
    protected override double ActionsPerHour => 275;
    protected override string HowTo => "Go to Piscary on Galatea and fish. Use a fishing rod with Lure and Blessing enchantments for best results.";
    protected override List<RequiredItem> RequiredItems => [new() { ItemTag = "ROD_OF_THE_SEA", Reason = "Fishing rod" }];
}
public class BayouFishingTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Backwater_Bayou";
    protected override string MethodName => "Bayou Fishing";
    protected override HashSet<string> RareDrops => DeclaredLoot.BayouSeaCreatures;
    protected override HashSet<string> Locations => ["Backwater Bayou"];
    protected override string HowTo =>
        "Use /warp bayou (Fishing 5) and fish in the swamp water with a water rod. Fish Bait from the Bazaar speeds it up. "
        + "Kill the sea creatures you hook for their loot. Sell the Raw Fish, Lily Pads and drops on the Bazaar.";
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items) => BayouHotspotFishingTask.HasHotspotCatch(items);
    protected override bool ExcludeShardItems => true;
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 200), new("WATER_LILY", 80)];
}
public class BayouHotspotFishingTask : BaseFishingTask
{
    private static readonly HashSet<string> HotspotDrops =
        ["INK_SPLAT", "BLUE_RING", "BROKEN_RADAR", "OCTOPUS_TENDRIL", "TIKI_MASK", "HALF_EATEN_MUSHROOM"];

    // Basic catches corroborate the hotspot drop. Require stronger independent evidence beside a purchase.
    // Spooky catches keep the event task even when both creature pools produced drops in the same window. Only gains
    // decide: a session classifies its gains alone, so spent Spooky Bait cannot be the signal there.
    internal static bool HasHotspotCatch(IReadOnlyDictionary<string, int> items)
    {
        if (SpookyFishingEvidence.Exclusive.Any(tag => items.GetValueOrDefault(tag) > 0))
            return false;
        var hasHotspotLoot = HotspotDrops.Any(tag => tag != "HALF_EATEN_MUSHROOM" && items.GetValueOrDefault(tag) > 0)
            || items.GetValueOrDefault("HALF_EATEN_MUSHROOM") >= 5;
        if (!hasHotspotLoot)
            return false;
        var waterDrops = FishingEvidence.Water.Count(tag => items.GetValueOrDefault(tag) > 0);
        return waterDrops > 0 && (items.GetValueOrDefault("CHUM") > 0 || waterDrops >= 3
            || !items.Any(i => i.Value > 0 && PseudoItems.IsPurchase(i.Key)));
    }

    protected override string MethodName => "Bayou Hotspot Fishing";
    protected override HashSet<string> Locations => ["Backwater Bayou"];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Fishing_Hotspots";
    protected override HashSet<string> DetectionItems => HotspotDrops;
    protected override HashSet<string> EvidenceItems => FishingEvidence.Water;
    protected override HashSet<string> RareDrops => [.. DeclaredLoot.BayouSeaCreatures, "OCTOPUS_TENDRIL"];
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items) => !HasHotspotCatch(items);
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 35, hard: false)];
    protected override string HowTo =>
        "Use /warp bayou and talk to Hattie near the shore once, fishing hotspots start appearing after that. "
        + "Look for a ring of particles on the water (each lasts about 4 minutes, then moves) and cast a water rod into it. "
        + "Hotspot sea creatures replace 15% of your sea creature catches, a Hotspot Hook (+20%) and Hotspot Bait (+20%, buy it on the Bazaar) raise that. "
        + "Use Fish Bait for fishing speed and buy it on the Bazaar too. "
        + "Inklings and Snapping Turtles drop Ink Splats and Broken Radars. Fishing 35 unlocks Blue Ringed Octopus and Fishing 40 unlocks Wiki Tiki. "
        + "Sell the loot on the Bazaar.";
    protected override double ActionsPerHour => 200;
    // 200 catches/h, 90% Sea Creature Chance and 35% hotspot replacement (15% base + Hook, with Fish Bait).
    // 63 hotspot and 117 ordinary Bayou creatures. Sea creature weights and current 0.27.3 drops:
    // https://hypixelskyblock.minecraft.wiki/w/Fishing_Hotspot#Sea_Creatures
    // https://hypixel.net/threads/hypixel-skyblock-0-27-3-magic-find-rework-accessory-bag-revamp-and-more.6169127/
    // https://hypixelskyblock.minecraft.wiki/w/Alligator
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("HALF_EATEN_MUSHROOM", 31.5), new("INK_SACK", 36.225), new("INK_SPLAT", 0.905625),
        new("BROKEN_RADAR", 0.23625), new("BLUE_RING", 0.63), new("OCTOPUS_TENDRIL", 0.0063), new("TIKI_MASK", 0.0010395),
        new("ALLIGATOR_SKIN", 0.8775), new("ENCHANTED_WATER_LILY", 1.17), new("CLAY_BALL", 244.125), new("RAW_FISH", 244.125)
    ];
    // https://hypixelskyblock.minecraft.wiki/w/Fish_Bait
    protected override List<MethodDrop> FormulaCosts => [new("FISH_BAIT", ActionsPerHour)];
}
public class SpookyFishingTask : BaseFishingTask
{
    public override SkyblockEvent RequiredEvent => SkyblockEvents.SpookyFestival;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Spooky_Festival";
    protected override string MethodName => "Spooky Fishing";
    protected override HashSet<string> RareDrops => SpookyFishingEvidence.HubRareDrops;
    // Spooky sea creatures spawn wherever water fishing works (Spooky Festival is not a zone).
    // Backwater Bayou has its own task (SpookyBayouFishingTask): 62.8M/h at its hotspots vs 28.5M here.
    protected override HashSet<string> Locations => ["Hub", "Village", "Forest", "Birch Park", "The Park", "Spider's Den", "Crystal Hollows"];
    protected override string HowTo => "While the Fear Mongerer is in the Hub, fish in any Hub pond, The Park, the Spider's Den or the Crystal Hollows water and kill the spooky sea creatures that replace part of your catches (Backwater Bayou has its own task, Spooky Fishing (Backwater Bayou)). They drop Werewolf Skin, Soul Fragments, Deep Sea Orbs and Phantom Fisher / Nightmare items, plus candy and pumpkins. Spooky Bait is used up while fishing.";
    // Spooky-sea-creature exclusive drops are mandatory; the normal fish evidence and festival
    // items only add matched value so a spooky period outranks plain Water Fishing.
    protected override HashSet<string> DetectionItems => SpookyFishingEvidence.Exclusive;
    protected override HashSet<string> EvidenceItems => SpookyFishingEvidence.Evidence;
    // Shards may be in the period: Water Fishing (Hunting) vetoes the exclusive drops, so a festival period with shards
    // and a spooky drop has to land here (the exclusive drops are mandatory, plain shard fishing never reaches this task)
    // default priority: the mandatory exclusive drops already make this strictly more specific than Water Fishing
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 200), new("PUMPKIN", 50)];
}
/// <summary>
/// Spooky Festival fishing at Backwater Bayou. Creators make 62.8M/h at the Bayou hotspots, the Spooky Fishing average is
/// 28.5M/h and the Bayou zone alone 34.7M/h, so the swamp is its own method. The spooky exclusive drops stay mandatory
/// and keep vetoing Bayou Hotspot Fishing (<see cref="BayouHotspotFishingTask.HasHotspotCatch"/>), so a hotspot period with
/// spooky drops is measured here, in the Bayou-only rate, instead of being mixed into the Hub ponds of Spooky Fishing.
/// Hotspot drops are deliberately no evidence item: spent Spooky Bait next to hotspot loot must keep going to the hotspot task.
/// </summary>
public class SpookyBayouFishingTask : BaseFishingTask
{
    public override SkyblockEvent RequiredEvent => SkyblockEvents.SpookyFestival;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Spooky_Festival";
    protected override string MethodName => "Spooky Fishing (Backwater Bayou)";
    protected override HashSet<string> RareDrops => DeclaredLoot.SpookySeaCreatures;
    protected override HashSet<string> Locations => ["Backwater Bayou"];
    protected override HashSet<string> DetectionItems => SpookyFishingEvidence.Exclusive;
    protected override HashSet<string> EvidenceItems => SpookyFishingEvidence.Evidence;
    protected override string HowTo => "While the Fear Mongerer is in the Hub, use /warp bayou and fish at the Backwater Bayou hotspots (ring of particles on the water). Spooky sea creatures replace part of your catches: kill them for Werewolf Skin, Soul Fragments, Deep Sea Orbs and Phantom Fisher / Nightmare items, plus candy and pumpkins. Spooky Bait is used up while fishing.";
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 200), new("PUMPKIN", 50)];
}
public class WinterFishingTask : BaseFishingTask
{
    internal static readonly HashSet<string> WinterLoot =
        ["ICE_HUNK", "BLUE_ICE_HUNK", "ICY_SINKER", "HILT_OF_TRUE_ICE", "WALNUT", "PET_BABY_YETI", "ENCHANTMENT_PROSPERITY_1"];

    public override SkyblockEvent RequiredEvent => SkyblockEvents.JerrysWorkshop;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Fishing#Winter_Fishing";
    protected override string MethodName => "Winter Fishing";
    protected override HashSet<string> Locations =>
        ["Jerry's Workshop", "Jerry Pond", "Hot Springs", "Reflective Pond", "Sunken Jerry Pond"];
    protected override string Where => "Hot Springs";
    protected override string HowTo =>
        "Fish with a water rod at Hot Springs, Jerry Pond, Reflective Pond or Sunken Jerry Pond while Jerry's Workshop is open. "
        + "Use Ice Bait for fishing speed and sea creature chance. Kill the winter sea creatures for ice hunks and gifts. "
        + "Fishing XXV unlocks the Yeti and Fishing XXXV unlocks the Reindrake.";
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("Fishing", 25, hard: false)];
    protected override HashSet<string> DetectionItems => [.. FishingEvidence.Water, .. WinterLoot];
    protected override HashSet<string> EvidenceItems =>
        ["WHITE_GIFT", "GREEN_GIFT", "RED_GIFT", "ENCHANTED_ICE", "ENCHANTED_SNOW_BLOCK", "ENCHANTED_PACKED_ICE"];
    // Keep purchased winter items and cave-mining sessions with incidental winter loot from qualifying on that loot alone.
    // Winter loot still proves fishing alongside an incidental shard from a catch (e.g. Night Squid).
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items)
    {
        if ((items.GetValueOrDefault("GLACIAL_FRAGMENT") > 0 || items.Any(e => e.Value > 0 && PseudoItems.IsPurchase(e.Key)))
            && !FishingEvidence.Water.Any(tag => items.GetValueOrDefault(tag) > 0))
            return true;
        return items.Any(e => e.Value > 0 && e.Key.StartsWith("SHARD_", StringComparison.Ordinal))
            && !WinterLoot.Any(tag => items.GetValueOrDefault(tag) > 0);
    }

    // Conservative rounding of Hot Springs sessions (2026-11-27..29). Official drop tables:
    // https://hypixel.net/threads/hypixel-skyblock-0-27-3-magic-find-rework-accessory-bag-revamp-and-more.6169127/
    // https://hypixelskyblock.minecraft.wiki/w/Reindrake (gifts on hit and Prosperity I).
    // Blue Ice Hunks: production pooled 16.2/h with a median of 9.7/h, so 15/h.
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("BLUE_ICE_HUNK", 15), new("ICE_HUNK", 350), new("WHITE_GIFT", 800), new("GREEN_GIFT", 400),
        new("RED_GIFT", 20), new("ENCHANTED_ICE", 150), new("ENCHANTED_SNOW_BLOCK", 175),
        new("ENCHANTED_PACKED_ICE", 8), new("ENCHANTMENT_PROSPERITY_1", 0.5)
    ];
    // One Ice Bait per cast at an assumed 250 casts/hour including time to fight catches.
    // https://hypixelskyblock.minecraft.wiki/w/Ice_Bait https://hypixelskyblock.minecraft.wiki/w/Fishing_Speed
    protected override double ActionsPerHour => 250;
    protected override List<MethodDrop> FormulaCosts => [new("ICE_BAIT", ActionsPerHour)];
}
public class WaterWormFishingTask : BaseFishingTask
{
    protected override string MethodName => "Water Worm Fishing";
    // Water Worm only spawns in the pond at the Goblin Holdout (Crystal Hollows) - not island-wide,
    // and not any other Crystal Hollows sub-zone (2026-09 production log finding: the old island-wide
    // "Crystal Hollows" Location swallowed 143 hard-stone/powder mining periods).
    protected override HashSet<string> Locations => ["Goblin Holdout"];
    protected override string Where => "Goblin Holdout";
    protected override HashSet<string> DetectionItems => new(FishingEvidence.Water) { "WORM_MEMBRANE" };
    protected override bool ExcludeShardItems => true;
    // Amber/Jade/Thyst Mining and Goblin Holdout Powder Mining also list "Goblin Holdout" - without
    // priced tie-breaking WORM_MEMBRANE is the more specific evidence for this exact activity (gems
    // are an incidental byproduct of the sea creature fight, not the defining drop).
    protected override int Priority => 1;
    // Worm Membrane reseeded 2026-12-08 from 9: live median 139/h.
    protected override List<MethodDrop> FormulaDrops => [new("ROUGH_AMBER_GEM", 60), new("WORM_MEMBRANE", 140)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Water_Worm";
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 15)];
    protected override string HowTo =>
        "Use /warp crystals and go to the pond in the Goblin Holdout (the Crystal Hollows need Mining 12 and Heart of the Mountain 4). "
        + "Fish in that pond with a water rod, Water Worms need Fishing 15. Worm Bait (a Worm Membrane and a Clay Ball) makes you catch only worms there. "
        + "Water Worms drop Rough Amber Gemstones and sometimes a Worm Membrane. Sell both on the Bazaar.";
}
public class QuarryFishingTask : BaseFishingTask
{
    protected override string MethodName => "Quarry Fishing";
    protected override HashSet<string> Locations => ["The Quarry", "Quarry"];
    protected override HashSet<string> DetectionItems => FishingEvidence.Water;
    protected override bool ExcludeShardItems => true;
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 200)];
}
public class CrimsonFishingTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Fishing";
    protected override string MethodName => "Crimson Fishing";
    protected override HashSet<string> RareDrops => DeclaredLoot.LavaSeaCreatures;
    // "Stronghold", "Crimson Fields", "Dragontail" and the bare "Crimson Isle" island key are
    // data-derived (production log analysis 2026-09-27 showed 110 Magma Fish periods at Stronghold
    // alone) - the wiki only documents Blazing Volcano as the lava fishing hotspot, but the
    // scoreboard reports just "Crimson Isle" at spawn/other sub-zones, so it's included too.
    protected override HashSet<string> Locations =>
        ["Blazing Volcano", "Burning Desert", "Mystic Marsh", "Magma Chamber", "Stronghold", "Crimson Fields", "Dragontail", "Crimson Isle"];
    // Lava fishing evidence (2026-09 finding: 810 periods matched here, 445 of them with no fish at
    // all - spiders, Mage Outlaw, magma cubes from unrelated Crimson Isle activity).
    protected override string Where => "Stronghold";
    protected override string HowTo =>
        "Use /warp isle and fish in the lava, most often around the Stronghold. Blazing Volcano, Crimson Fields and Dragontail work too. "
        + "You need a rod that can fish lava; Odger at the top of the Blazing Volcano gives a free Starter Lava Rod at Fishing 10. "
        + "Kill the sea creatures you hook for their loot and sell the Magmafish and drops on the Bazaar. "
        + "With a Salt active, the sea creatures you kill can also drop their shards, for example Lava Leech, Thunder and Lord Jawbus. "
        + "The rate depends heavily on your setup: Sea Creature Chance, fishing speed, rod, armor and baits. "
        + "Typical players make around 7 to 10 million coins an hour, well equipped Fishing 45 players make 30 to 40 million an hour solo and more in a party. "
        + "Thunder needs Fishing 36 and drops Thunder Shards and sometimes a Flash book. Lord Jawbus needs Fishing 45 and the Adept Trophy Fisher title; it drops Magma Lord Fragments and rarely a Radioactive Vial. "
        + "Swap to your fishing or combat gear by hand when one of them spawns, a fishing set to catch and a combat set to kill. "
        + "Level your pets while you fish, a Magma Lord or Fishing pet helps. "
        + "Fishing in a party raises the rate, a full party of 6 can reach roughly double a solo run.";
    // The lava sea creature shards are part of it. There is no "(Hunting)" split here: lava sea creatures drop shards all the
    // time, so a split by shards booked nearly every Jawbus and Thunder session as hunting (retired 2026-12-07, see RetiredTasks).
    protected override HashSet<string> DetectionItems => FishingEvidence.Lava;
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items) => CrimsonHotspotFishingTask.HasHotspotCatch(items);
    // Lord Jawbus (Fishing 45) is the top catch, Thunder needs 36. Requirements of one skill merge to the highest
    // level, so only 45 is listed. Players below it still catch the other creatures, so it stays soft.
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 45, hard: false)];
    protected override double ActionsPerHour => LavaSeaCreatureLoot.CreaturesPerHour;
    protected override List<MethodDrop> FormulaDrops => Loot;
    private static readonly List<MethodDrop> Loot = LavaSeaCreatureLoot.DropsPerHour();
}

/// <summary>
/// Solo lava fishing loot of a nearly maxed Fishing 45 setup, derived from the sea creature weights on the wiki.
/// Assumptions: 900 catches/h with 100% Sea Creature Chance (every catch is a sea creature, killed within
/// about 4 s), no Whale/Legendary/Epic Bait weight bonus, no double hook, no party, base drop chances and no Magic Find
/// scaling. Each creature spawns with weight/total of the pool, the drops are the wiki table of that creature.
/// Not modelled: Plhlegblast (own pool), Fiery Scuttler (hotspot only, see <see cref="CrimsonHotspotFishingTask"/>),
/// trophy fish (soulbound, only filleted for Magmafish), Carmine Dye (1 in 25,000 or rarer), the coins and
/// Thunder in a Bottle (not a drop: the empty bottle is charged to 50,000, Thunder only adds charge).
/// The wiki's "Thunder Fragment" is THUNDER_SHARDS in production data.
/// https://hypixelskyblock.minecraft.wiki/w/Lava_Fishing
/// https://hypixelskyblock.minecraft.wiki/w/Lord_Jawbus https://hypixelskyblock.minecraft.wiki/w/Thunder
/// https://hypixelskyblock.minecraft.wiki/w/Taurus https://hypixelskyblock.minecraft.wiki/w/Fire_Eel
/// https://hypixelskyblock.minecraft.wiki/w/Lava_Flame https://hypixelskyblock.minecraft.wiki/w/Lava_Leech
/// https://hypixelskyblock.minecraft.wiki/w/Pyroclastic_Worm https://hypixelskyblock.minecraft.wiki/w/Moogma
/// https://hypixelskyblock.minecraft.wiki/w/Magma_Slug
/// </summary>
internal static class LavaSeaCreatureLoot
{
    internal const double CreaturesPerHour = 900;

    private record Creature(string Name, int Weight, (string Tag, double PerKill)[] Drops);

    // Base weights from the wiki; they sum to 4648 (Jawbus 8 is 1 in 581, Thunder 40 is 1 in 116).
    private static readonly Creature[] Creatures =
    [
        new("Magma Slug", 1600, [("MAGMA_FISH", 8), ("LUMP_OF_MAGMA", 1), ("SLUG_BOOTS", 0.025)]),
        new("Moogma", 1200, [("MAGMA_FISH", 8), ("MOOGMA_PELT", 1), ("MOOGMA_LEGGINGS", 0.025)]),
        new("Lava Leech", 600, [("MAGMA_FISH", 16), ("CUP_OF_BLOOD", 1), ("BLADE_OF_THE_VOLCANO", 0.025), ("PITCHIN_KOI", 0.005)]),
        new("Pyroclastic Worm", 400, [("MAGMA_FISH", 16), ("PYROCLASTIC_SCALE", 1), ("ENCHANTMENT_CHARM_1", 0.025)]),
        new("Lava Flame", 360, [("MAGMA_FISH", 32), ("FLAMING_HEART", 1), ("FLAMING_CHESTPLATE", 0.025)]),
        new("Fire Eel", 280, [("MAGMA_FISH", 32), ("ORB_OF_ENERGY", 1), ("STAFF_OF_THE_VOLCANO", 0.025)]),
        new("Taurus", 160, [("MAGMA_FISH_SILVER", 1), ("HORN_OF_TAURUS", 1), ("TAURUS_HELMET", 0.025)]),
        new("Thunder", 40, [("MAGMA_FISH_SILVER", 4), ("THUNDER_SHARDS", 0.5), ("ENCHANTMENT_ULTIMATE_FLASH_1", 0.04)]),
        new("Lord Jawbus", 8, [("MAGMA_FISH_SILVER", 16), ("MAGMA_LORD_FRAGMENT", 0.5), ("RADIOACTIVE_VIAL", 0.0125), ("BOBBIN_SCRIPTURES", 0.025)])
    ];

    internal static List<MethodDrop> DropsPerHour()
    {
        var totalWeight = Creatures.Sum(c => c.Weight);
        return Creatures
            .SelectMany(c => c.Drops.Select(d => (d.Tag, Rate: CreaturesPerHour * c.Weight / totalWeight * d.PerKill)))
            .GroupBy(d => d.Tag)
            .Select(g => new MethodDrop(g.Key, g.Sum(d => d.Rate)))
            .ToList();
    }
}
public class CrimsonHotspotFishingTask : BaseFishingTask
{
    private static readonly HashSet<string> HotspotDrops =
        ["FRIED_FEATHER", "SEARED_ESCARGOT", "SINGED_POWDER", "SCORCHED_CRAB_STICK", "SCUTTLER_SHELL",
        "SEVERED_PINCER", "CHAIN_END_TIMES", "BRIMSTONE_HANDLE", "BURNT_TEXTS"];
    // A purchase beside a marketable hotspot drop needs other fishing evidence. The normal and hunting
    // signatures yield to the same rule, even when prices are unavailable and for personal matching.
    internal static bool HasHotspotCatch(IReadOnlyDictionary<string, int> items)
        => HotspotDrops.Any(tag => items.GetValueOrDefault(tag) > 0)
            && (!items.Any(i => i.Value > 0 && PseudoItems.IsPurchase(i.Key))
                || items.GetValueOrDefault("RAW_CHICKEN") > 0 && items.GetValueOrDefault("FEATHER") > 0
                || items.GetValueOrDefault("CHUM") > 0 && FishingEvidence.Lava.Any(tag => items.GetValueOrDefault(tag) > 0)
                || FishingEvidence.Lava.Count(tag => items.GetValueOrDefault(tag) > 0) >= 3);

    protected override string MethodName => "Crimson Hotspot Fishing";
    protected override HashSet<string> Locations => ["Crimson Isle"];
    protected override string Where => "Stronghold";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Fishing_Hotspots";
    // Only hotspot creatures drop these. Shared lava loot strengthens a match but cannot prove one.
    protected override HashSet<string> DetectionItems => HotspotDrops;
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items) => !HasHotspotCatch(items);
    protected override HashSet<string> EvidenceItems => FishingEvidence.Lava;
    protected override HashSet<string> RareDrops => DeclaredLoot.LavaSeaCreatures;
    protected override List<TaskRequirement> Requirements =>
        [TaskRequirement.Skill("fishing", 14), TaskRequirement.Skill("fishing", 37, hard: false)];
    protected override string HowTo =>
        "Use /warp isle and go to the Stronghold. Four hotspots (rings of particles) are active in the Crimson Isle lava at a time and each lasts about 4 minutes; "
        + "talk to Hattie in Backwater Bayou once, hotspots start appearing after that. "
        + "Cast a lava rod into a ring (Odger at the top of the Blazing Volcano gives a free Starter Lava Rod at Fishing 10). "
        + "Hotspot sea creatures replace 15% of your sea creature catches, a Hotspot Hook (+20%) and Hotspot Bait (+20%, buy it on the Bazaar) raise that. "
        + "Kill them for Fried Feathers, Seared Escargot, Singed Powder and Scorched Crab Sticks; Fishing 37 adds the Fiery Scuttler. "
        + "Move to another hotspot when the ring vanishes and sell the loot on the Bazaar. "
        + "Any lava catch can also be Lord Jawbus, the source of Magma Lord Fragments, once you have Fishing 45 and Adept Trophy Fisher unlocked.";
    protected override double ActionsPerHour => 200;
    // 200 catches/h with 90% Sea Creature Chance and a 55% hotspot replacement chance (15% base + Hook + Bait).
    // Round to 100 hotspot creatures and 80 from the regular pool. These are solo rates at base drop chances.
    // https://wiki.hypixel.net/Lava_Fishing and https://hypixelskyblock.minecraft.wiki/w/Fishing_Hotspot#Sea_Creatures
    // https://hypixelskyblock.minecraft.wiki/w/Fried_Chicken https://hypixelskyblock.minecraft.wiki/w/Volcanic_Snail
    // https://hypixelskyblock.minecraft.wiki/w/Fireproof_Witch https://hypixelskyblock.minecraft.wiki/w/Fiery_Scuttler
    // https://hypixelskyblock.minecraft.wiki/w/Lord_Jawbus
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("FRIED_FEATHER", 5), new("SEARED_ESCARGOT", 1.15), new("SINGED_POWDER", 0.375), new("SCORCHED_CRAB_STICK", 1),
        new("SCUTTLER_SHELL", 0.003), new("SEVERED_PINCER", 0.005), new("MAGMA_LORD_FRAGMENT", 0.14)
    ];
    // https://hypixelskyblock.minecraft.wiki/w/Hotspot_Bait
    protected override List<MethodDrop> FormulaCosts => [new("HOTSPOT_BAIT", ActionsPerHour)];
}
public class FestivalFishingTask : BaseFishingTask
{
    public override SkyblockEvent RequiredEvent => SkyblockEvents.FishingFestival;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Fishing_Festival";
    protected override string MethodName => "Festival Fishing";
    // The festival has no zone of its own: sharks spawn in the water the normal fishing methods use
    protected override HashSet<string> Locations => ["Hub", "The Park", "Spider's Den", "Backwater Bayou", "Moonglade", "Jerry's Workshop", "Crystal Hollows"];
    // The Hub holds the shop streets (purchased shark parts are no catch) and the Crystal Hollows ponds besides the
    // Jungle: the Goblin Holdout pond and Magma Fields (lava) are not shark water
    protected override HashSet<string> ExcludedZones => ["Bazaar Alley", "Auction House", "Goblin Holdout", "Magma Fields"];
    // Only a shark drop proves the festival (the other catches are ordinary water fishing); the shark loot is event-only
    // (EventOnlyLoot), so no other fishing task keeps it. The default priority is enough: the teeth outvalue the water fish.
    protected override HashSet<string> DetectionItems => EventOnlyLoot.FishingFestival;
    // HubWater: the Hub sea creature drops (SkyBlock 0.28) must not out-value the sharks for plain Water Fishing
    protected override HashSet<string> EvidenceItems => FishingEvidence.HubWater;
    protected override HashSet<string> RareDrops =>
        [.. DeclaredLoot.SeaCreatures, .. FishingEvidence.HubSeaCreatures, .. EventOnlyLoot.FishingFestival];
    protected override string HowTo =>
        "During the Fishing Festival (Marina's perk, the first three days of a SkyBlock month) sharks bite in every water pond. "
        + "Fish in the Hub, The Park, the Spider's Den, Backwater Bayou or the Galatea water and kill the sharks for Shark Fins and Shark Teeth. Sell them on the Bazaar. "
        + "At Fishing 24, a full Shark Scale set gives a 20% bonus chance to catch sharks during the festival.";
    // Seed from the wiki (https://hypixelskyblock.minecraft.wiki/w/Fishing_Festival, /w/Shark_Fin, /w/Great_White_Shark_Tooth).
    // Assumed: 200 catches/h, 90% sea creature chance and a 50% shark share (base 15% plus Shark Bait, Shark Scale armor, the
    // Megalodon pet and Doug's perk, up to 80%) = 90 sharks/h, spread evenly over the four species (22.5/h each).
    // Fins per shark: Nurse 2-4, Blue 4-8, Tiger 8-16, Great White 16-32 (means 3/6/12/24). Nurse/Blue/Tiger teeth "0-1": 50%.
    // Great White tooth 7.5% since 0.27.3 (Nov 17 2026, was 10%). The formula fades once real data exists.
    private const double SharksPerSpecies = 22.5;
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("SHARK_FIN", SharksPerSpecies * (3 + 6 + 12 + 24)),
        new("NURSE_SHARK_TOOTH", SharksPerSpecies * 0.5), new("BLUE_SHARK_TOOTH", SharksPerSpecies * 0.5),
        new("TIGER_SHARK_TOOTH", SharksPerSpecies * 0.5), new("GREAT_WHITE_SHARK_TOOTH", SharksPerSpecies * 0.075),
        new("RAW_FISH", 100)
    ];
}
/// <summary>
/// Squid fishing in The Park: Ink Sacs dominate the catch. Without its own task these periods hid inside Water Fishing,
/// which mixes them with the raw fish of the Hub ponds. Ties Water Fishing on the detection items and wins on priority,
/// but only for periods that are mostly ink.
/// </summary>
public class ParkSquidFishingTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Squid";
    protected override string MethodName => "Park Squid Fishing";
    protected override HashSet<string> Locations => ["The Park"];
    protected override string Where => "Birch Park";
    protected override int Priority => 1;
    protected override HashSet<string> DetectionItems => FishingEvidence.Water;
    protected override bool ExcludeShardItems => true;
    protected override string HowTo =>
        "Use /warp park and fish in the water of The Park (Birch Park, Spruce Woods, Dark Thicket, Savanna Woodland). "
        + "Squid there drop Ink Sacs; compact them into Enchanted Ink Sacs and sell them on the Bazaar.";
    // formula estimate until community data replaces it (Squid wiki: 1 to 3 Ink Sacs per squid)
    protected override List<MethodDrop> FormulaDrops => [new("INK_SACK", 300), new("ENCHANTED_INK_SACK", 10)];
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items) => !IsMostlyInk(items);

    /// <summary>Raw items one compacted catch stands for (NEU recipes: 5 x 16 Ink Sacs, 5 x 32 raw fish).</summary>
    private static readonly Dictionary<string, int> CompactedWeight = new()
    {
        ["ENCHANTED_INK_SACK"] = 80, ["ENCHANTED_RAW_FISH"] = 160, ["ENCHANTED_RAW_SALMON"] = 160,
        ["ENCHANTED_CLOWNFISH"] = 160, ["ENCHANTED_PUFFERFISH"] = 160
    };

    private static long RawWeight(string tag, int count) => count * (long)CompactedWeight.GetValueOrDefault(tag, 1);

    /// <summary>
    /// At least half of the water catch is Ink Sacs (a Hub raw fish period with a few sacks is Water Fishing). Compacted
    /// items count as the raw items they were crafted from, one Enchanted Ink Sac must not weigh like one raw fish.
    /// </summary>
    internal static bool IsMostlyInk(IReadOnlyDictionary<string, int> items)
    {
        var ink = RawWeight("INK_SACK", items.GetValueOrDefault("INK_SACK"))
            + RawWeight("ENCHANTED_INK_SACK", items.GetValueOrDefault("ENCHANTED_INK_SACK"));
        var water = items.Where(kv => kv.Value > 0 && FishingEvidence.Water.Contains(kv.Key)).Sum(kv => RawWeight(kv.Key, kv.Value));
        return ink > 0 && ink * 2 >= water;
    }
}
public class SquidFishingTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Squid";
    protected override string MethodName => "Squid Fishing";
    protected override HashSet<string> Locations => ["Squid Cave", "Murkwater Depths", "Murkwater Shallows", "Driptoad Delve"];
    protected override bool ExcludeShardItems => true;
    protected override List<MethodDrop> FormulaDrops => [new("INK_SACK", 200), new("ENCHANTED_INK_SACK", 20)];
}
public class GalateaFishingMethodTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Moonglade_Marsh#Fishing_Mechanics";
    protected override string MethodName => "Galatea Fishing";
    protected override HashSet<string> Locations => ["Moonglade"];
    protected override string Where => "Murkwater Loch";
    // Logs and Sea Lumies also come from foraging/gathering; require a fishing-specific item.
    protected override HashSet<string> DetectionItems =>
        ["WET_WATER", "GILL_MEMBRANE", "DIVER_FRAGMENT", "MOUND_OF_SEAGRASS", "FLEXBONE", "SWAMP_THE_FISH"];
    protected override HashSet<string> RareDrops => [.. DeclaredLoot.SeaCreatures, "DIVER_FRAGMENT", "MOUND_OF_SEAGRASS"];
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 20, hard: false)];
    // 180 water sea creatures/h, 1% Loch Emperor (20% skull drop), 0.25% Nessie, and the common drops from the pool:
    // https://hypixelskyblock.minecraft.wiki/w/Moonglade_Marsh#Fishing_Mechanics
    // https://hypixelskyblock.minecraft.wiki/w/The_Loch_Emperor
    // https://hypixelskyblock.minecraft.wiki/w/Nessie
    protected override List<MethodDrop> FormulaDrops =>
        [new("DIVER_FRAGMENT", 0.36), new("ENCHANTED_MANGROVE_LOG", 66), new("MANGROVE_LOG", 2410),
        new("SEA_LUMIES", 630), new("ENCHANTED_SEA_LUMIES", 4), new("WET_WATER", 1.3), new("MOUND_OF_SEAGRASS", 0.01125)];
    // One optional Fish Bait per successful cast: https://hypixelskyblock.minecraft.wiki/w/Fish_Bait
    protected override List<MethodDrop> FormulaCosts => [new("FISH_BAIT", 200)];
    protected override string HowTo => "Use a water Fishing Rod on Moonglade Marsh, for example at Murkwater Loch. Kill the sea creatures you hook; Wet Water, Gill Membranes, Emperor's Skulls and fishing treasures distinguish this from gathering Sea Lumies.";
    public override string Description =>
        "Fish with a rod in the water on Moonglade Marsh for its unique sea creatures and treasures. Sea creatures also drop Mangrove Logs and Sea Lumies, which can be gathered without fishing, so those shared items alone do not prove a fishing session.";
    protected override bool ExcludeShardItems => true;
}

public class TorrhusFishingTask : BaseFishingTask
{
    internal static readonly HashSet<string> CreatureLoot =
        ["SEA_BRINE", "SUBLIME_SILK", "WATER_HYACINTH", "ISOPOD_HUSK", "REINFORCED_NETTING", "DISTANT_ECHO"];
    internal static readonly string[] CatchByproducts = ["HELIX_LOG", "ENCHANTED_HELIX_LOG"];
    internal static readonly string[] TreeGiftEvidence =
        ["SHARD_GROUNDHOG", "SHARD_FIREFOX", "SHARD_PUCK", "SHARD_DRYBARK", "BOTTLED_MISCHIEF"];
    protected override string MethodName => "Torrhus Fishing";
    protected override HashSet<string> Locations => [.. TorrhusLandZones.WithoutSafari];
    protected override string Where => "Spring Shallows";
    protected override HashSet<string> DetectionItems => CreatureLoot;
    protected override HashSet<string> EvidenceItems => [.. CatchByproducts];
    protected override HashSet<string> RareDrops => ["ISOPOD_HUSK", "REINFORCED_NETTING", "DISTANT_ECHO", "WATER_HYACINTH", "VEILSHROOM_BUNCH"];
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items)
        => TreeGiftEvidence.Any(tag => items.GetValueOrDefault(tag) > 0)
            || HelixHoneyLatheringTask.LatheringShards.Any(tag => items.GetValueOrDefault(tag) > 0)
            || TorrhusSeaCreaturesHuntingTask.CreatureShards.Any(tag => items.GetValueOrDefault(tag) > 0);
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 15)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Torrhus_Springs";
    protected override string HowTo =>
        "Torrhus needs Foraging 12 and Heart of the Forest 4. Use /warp torrhus, walk up the Spring Path to the Torrhus Springs and fish in the water from the Spring Shallows with a water rod. "
        + "Sea creatures here need Fishing 15. Use Fish Bait from the Bazaar (about 200 an hour) and kill Haggards, Brinelings and the other sea creatures for Helix Logs and Ruby Veilshrooms. "
        + "A Giant Isopod dives to the Desert Temple at half health, follow it down. Sell the loot, including any Sublime Silk or Water Hyacinths, on the Bazaar.";
    protected override double ActionsPerHour => 200;
    // 200 catches/h with 90% Sea Creature Chance and base weights: https://hypixelskyblock.minecraft.wiki/w/Torrhus_Canyon#Sea_Creatures
    // Common item amounts: https://hypixelskyblock.minecraft.wiki/w/Haggard https://hypixelskyblock.minecraft.wiki/w/Brineling
    // https://hypixelskyblock.minecraft.wiki/w/Sprawl https://hypixelskyblock.minecraft.wiki/w/Torrid
    // https://hypixelskyblock.minecraft.wiki/w/Silkbreeze https://hypixelskyblock.minecraft.wiki/w/Giant_Isopod
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("HELIX_LOG", 3618), new("RUBY_VEILSHROOM", 902), new("ENCHANTED_HELIX_LOG", 47),
        new("ENCHANTED_RUBY_VEILSHROOM", 8), new("SUBLIME_SILK", 0.36), new("SEA_BRINE", 0.26),
        new("WATER_HYACINTH", 0.09), new("ISOPOD_HUSK", 0.009), new("DISTANT_ECHO", 0.018)
    ];
    // https://hypixelskyblock.minecraft.wiki/w/Fish_Bait
    protected override List<MethodDrop> FormulaCosts => [new("FISH_BAIT", ActionsPerHour)];
}
public class LotusAtollTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Lotus_Atoll";
    protected override string MethodName => "Lotus Atoll";
    // the Frog Prince's crown jewel (NEU lore: thrown into the Lotus Eater's pond)
    protected override HashSet<string> RareDrops => [.. DeclaredLoot.SeaCreatures, "PRINCE_CROWN_JEWEL"];
    // Island key: the trophy frogs are caught at Lotus Highlands, Lotus Eater's Cave and Tewtil Tunnel as well.
    protected override HashSet<string> Locations => ["Lotus Atoll"];
    // The lily pads pushed together are WATER_LILY/LOTUS; the pile explodes into Lotus, Lily Pads, a frog and sea
    // creatures, and the Lotusfish swimming in the water are netted for SHARD_LOTUS_FISH.
    // Shards are deliberately not excluded so their value counts toward this activity. The explosion critters
    // (Flipflopper, Seashine) are "Lotus Lily Pad Critters", Tewtil and Lotum have their own tasks.
    protected override HashSet<string> DetectionItems =>
    [
        "LOTUS", "LOTUS_SILVER", "LOTUS_GOLD", "LOTUS_DIAMOND", "WATER_LILY", "FROGCOIN",
        .. FrogSpecies.SelectMany(f => FrogTiers.Select(t => $"{f}_{t}"))
    ];
    // Trophy frogs, tags are <NAME>_<TIER> (production 2026-10-10: ~90 unclassified periods).
    internal static readonly string[] FrogSpecies =
    [
        "COMMON_FROG", "BULLFROG", "WETLANDS_FROG", "PUDDLE_JUMPER", "REALITY_HOPPER", "LEAP_FROG", "EXPLODING_FROG",
        "BLESSED_FROG", "CAVE_FROG", "SEA_FROG", "TREE_FROG", "HIGHLANDS_FROG"
    ];
    internal static readonly string[] FrogTiers = ["BRONZE", "SILVER", "GOLD", "DIAMOND"];
    // Lotus Atoll is its own separate Fishing island (reached via the Ship Navigator NPC on
    // Backwater Bayou) - NOT part of Galatea, despite the name similarity. Corrected 2026-09,
    // verified hypixelskyblock.minecraft.wiki/w/Lotus_Atoll (see SkyblockZones.cs).
    protected override string HowTo => HuntingText.Steps(
        "Travel to Lotus Atoll through the Ship Navigator on Backwater Bayou.",
        "Fish for Trophy Frogs and push lily pads together until one explodes.",
        "Net Lotusfish in the water for their shard.");
    public override string Description =>
        "Fish and push lily pads on Lotus Atoll for Lotus and Trophy Frogs. Lily pads pushed together explode at size 8 into Lotus, Lily Pads and a frog for everyone who helped, and spawn sea creatures. Lotusfish swim in the water and are netted for their shard. You need Fishing 10.";
    // Reference sample (Ekwav, ~5 min at Lotus Atoll): LOTUS 57, WATER_LILY 64, SHARD_LOTUS_FISH 22.
    protected override List<MethodDrop> FormulaDrops => [new("WATER_LILY", 700), new("LOTUS", 650), new("SHARD_LOTUS_FISH", 250)];
}
public class OasisFishingTask : BaseFishingTask
{
    protected override string MethodName => "Oasis Fishing";
    protected override HashSet<string> Locations => ["Oasis", "Mushroom Desert"];
    protected override HashSet<string> DetectionItems => new(FishingEvidence.Water) { "ENCHANTED_MUTTON", "ENCHANTED_COOKED_MUTTON", "ENCHANTED_RABBIT" };
    protected override bool ExcludeShardItems => true;
    // Oasis Sheep sea creature drops mutton; raw fish is negligible here.
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_MUTTON", 30), new("ENCHANTED_COOKED_MUTTON", 0.2)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Oasis";
    protected override string Where => "Oasis";
    protected override string WarpCommand => "/warp desert";
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 10, hard: false)];
    protected override string HowTo =>
        "Use /warp desert and go to the Oasis, the lake in the middle of the Mushroom Desert on The Farming Islands. "
        + "Fish in the water with a water rod. Oasis Sheep need Fishing 10 and drop 8 Raw Mutton each. "
        + "Compact the mutton into Enchanted Mutton and sell it on the Bazaar.";
}
public class WaterFishingTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Fishing";
    protected override string MethodName => "Water Fishing";
    protected override HashSet<string> Locations => ["Hub", "Village", "Forest", "Birch Park", "The Park", "Spider's Den"];
    // Water evidence (2026-09 finding: 288 periods matched here, only ~10 with any fish - it was
    // swallowing Hub Auction House/Bazaar Alley purchases, zombie slayer at Crypts/Graveyard, and
    // farming at Farm). SkyBlock 0.28 gave the Hub sea creatures from Fishing I and a Fishing Outpost (Angler Marvin):
    // their drops are evidence too, and the outpost is where Hub fishing happens now (live periods, 2026-12-08).
    protected override string Where => "Fishing Outpost";
    protected override string HowTo =>
        "Use /warp hub and fish at the Fishing Outpost or any other pond of the Hub, or in the Spider's Den. "
        + "Any water rod works; bait speeds it up. Sea creatures bite from Fishing I: kill them for Walker Scutes, Soggy Skulls, "
        + "Leech Suckers, Wilted Roses, Glistening Scales and Hydra Hearts. Sell the Raw Fish and the drops on the Bazaar.";
    protected override HashSet<string> DetectionItems => FishingEvidence.HubWater;
    protected override HashSet<string> RareDrops => new(DeclaredLoot.SeaCreatures.Concat(FishingEvidence.HubSeaCreatures));
    protected override bool ExcludeShardItems => true;
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 200)];
}
public class MagmaCoreFishingTask : BaseFishingTask
{
    protected override string MethodName => "Magma Core Fishing";
    protected override HashSet<string> Locations => ["Magma Fields", "Crystal Hollows"];
    protected override HashSet<string> DetectionItems => ["MAGMA_CORE"];
    // Lava fishing at Magma Fields mostly yields junk (production 2026-10-10: 1,700 periods without a single
    // Magma Core, they were unclassified, Coal Mining or Water Fishing), so any of its lava catches proves it there.
    protected override Dictionary<string, HashSet<string>> ZoneDetectionItems => new()
    {
        ["Magma Fields"] = [.. MagmaFieldsLavaCatches]
    };
    // Shared with Coal Mining, which must not take a lava fishing period at Magma Fields.
    internal static readonly string[] MagmaFieldsLavaCatches =
    [
        "MAGMA_CORE", "BLAZE_ROD", "ENCHANTED_BLAZE_ROD", "ENCHANTED_BLAZE_POWDER", "CHUM", "SULPHUR_ORE", "NETHERRACK",
        "CORRUPTED_FRAGMENT", "ETERNAL_FLAME_RING", "BLAZEN_SPHERE", "ENCHANTED_NETHER_STALK"
    ];
    protected override bool ExcludeShardItems => true;
    // Junk rates measured over 165 h from 111 players (2026-10-10).
    protected override List<MethodDrop> FormulaDrops =>
        [new("MAGMA_CORE", 8), new("BLAZE_ROD", 1800), new("NETHERRACK", 1000), new("COAL", 290), new("CHUM", 120), new("SULPHUR_ORE", 80)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Magma_Core";
    protected override string Where => "Magma Fields";
    protected override string HowTo =>
        "Use /warp crystals and go to the lava in the Magma Fields (the Crystal Hollows need Mining 12 and Heart of the Mountain 4). "
        + "Fish in the lava with a rod that can fish lava, for example the free Starter Lava Rod from Odger on the Crimson Isle (Fishing 10). "
        + "Most catches are junk like Blaze Rods and Netherrack, the Magma Core is rare and worth far more. Sell Magma Cores on the Bazaar.";
}
public class FlamingWormFishingTask : BaseFishingTask
{
    private const double WormsPerHour = 1000;
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Flaming_Worm";
    protected override string MethodName => "Flaming Worm Fishing";
    // Membranes at the other Crystal Hollows zones come from worm/Scatha tunnel mining (Magma Fields: 232 periods
    // with hard stone, iron and mithril, no lava catches); only these two zones show lava-fished ones (with chum/sulphur).
    protected override HashSet<string> Locations => ["Precursor Remnants", "Khazad-dûm"];
    protected override HashSet<string> DetectionItems => ["WORM_MEMBRANE"];
    protected override string Where => "Precursor Remnants";
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 19)];
    protected override List<RequiredItem> RequiredItems => [new() { ItemTag = "STARTER_LAVA_ROD", Reason = "A rod that can fish in lava" }];
    protected override string HowTo =>
        "Use /warp crystals (Mining 12 and Heart of the Mountain 4 open the Crystal Hollows) and go to the Precursor Remnants. "
        + "Fish with a lava rod (Fishing 19) in a lava pool above Y=64. Worm Bait (a Worm Membrane and a Clay Ball) makes you catch only worms in the Crystal Hollows. "
        + "Kill Flaming Worms for Worm Membranes and Rough Sapphire Gemstones. Looting increases your membrane yield. Sell both on the Bazaar.";
    protected override double ActionsPerHour => WormsPerHour;

    // At high Fishing Speed a one-hour player test caught 1,188 worms. Use 1,000 as a geared baseline;
    // the Nov 27–29 classified sessions had a median 222 membranes/h. The seed assumes no bait or Looting; measured
    // rates still subtract the bait players really spent (kept like on every fishing task).
    // https://hypixel.net/threads/skyblock-dyes-the-complete-walkthrough-wip.5682184/
    // Current 8 rough gems, 25% membrane and 1% ring after the Nov 17 drop changes.
    // https://hypixelskyblock.minecraft.wiki/w/Flaming_Worm#Drops
    protected override List<MethodDrop> FormulaDrops =>
        [new("WORM_MEMBRANE", WormsPerHour * 0.25), new("ROUGH_SAPPHIRE_GEM", WormsPerHour * 8), new("ETERNAL_FLAME_RING", WormsPerHour * 0.01)];
}

// ── Fishing with Sea Creature Hunting ──
public class PiscaryFishingHuntingTask : BaseFishingTask
{
    protected override string MethodName => "Piscary Fishing (Hunting)";
    protected override HashSet<string> Locations => ["Piscary"];
    protected override HashSet<string> DetectionItems => FishingEvidence.Water;
    protected override bool RequireShardItems => true;
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 250), new("ENCHANTED_RAW_FISH", 25)];
}
public class BayouFishingHuntingTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Backwater_Bayou";
    internal const string BayouShardHowTo =
        "Use /warp bayou (Fishing 5) and fish in the swamp water with a water rod. Use a Salt from the Bazaar before you kill a sea creature: your Charm Chance decides whether you get its shard. "
        + "Bayou Sludge, Titanoboa, Dumpster Diver and Alligator all drop shards here. Sell the shards on the Bazaar.";
    protected override string MethodName => "Bayou Fishing (Hunting)";
    protected override HashSet<string> RareDrops => DeclaredLoot.BayouSeaCreatures;
    protected override HashSet<string> Locations => ["Backwater Bayou"];
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items) => BayouHotspotFishingTask.HasHotspotCatch(items);
    protected override bool RequireShardItems => true;
    // Alligator/Titanoboa sea creatures drop attribute shards; that is the value, not raw fish.
    protected override List<MethodDrop> FormulaDrops => [new("WATER_LILY", 80), new("SHARD_ALLIGATOR", 6), new("SHARD_TITANOBOA", 0.5)];
    protected override string HowTo => BayouShardHowTo;
}
public class BayouHotspotFishingHuntingTask : BaseFishingTask
{
    protected override string MethodName => "Bayou Hotspot Fishing (Hunting)";
    protected override HashSet<string> RareDrops => DeclaredLoot.BayouSeaCreatures;
    protected override HashSet<string> Locations => ["Backwater Bayou"];
    protected override bool RequireShardItems => true;
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 300), new("WATER_LILY", 120)];
    protected override string HowTo => BayouFishingHuntingTask.BayouShardHowTo;
}
public class SpookyFishingHuntingTask : BaseFishingTask
{
    public override SkyblockEvent RequiredEvent => SkyblockEvents.SpookyFestival;
    protected override string MethodName => "Spooky Fishing (Hunting)";
    protected override HashSet<string> RareDrops => SpookyFishingEvidence.HubRareDrops;
    // See SpookyFishingTask.
    protected override HashSet<string> Locations => ["Hub", "Village", "Forest", "Birch Park", "The Park", "Spider's Den", "Crystal Hollows"];
    protected override HashSet<string> DetectionItems => SpookyFishingEvidence.Exclusive;
    protected override HashSet<string> EvidenceItems => SpookyFishingEvidence.Evidence;
    protected override bool RequireShardItems => true;
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 200), new("PUMPKIN", 50)];
}
public class WinterFishingHuntingTask : BaseFishingTask
{
    public override SkyblockEvent RequiredEvent => SkyblockEvents.JerrysWorkshop;
    protected override string MethodName => "Winter Fishing (Hunting)";
    protected override HashSet<string> Locations => ["Jerry's Workshop", "Jerry Pond", "Hot Springs"];
    protected override HashSet<string> DetectionItems => FishingEvidence.Water;
    protected override bool RequireShardItems => true;
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 220), new("ICE", 100)];
}
public class WaterWormFishingHuntingTask : BaseFishingTask
{
    protected override string MethodName => "Water Worm Fishing (Hunting)";
    // See WaterWormFishingTask - Water Worm only spawns in the pond at the Goblin Holdout.
    protected override HashSet<string> Locations => ["Goblin Holdout"];
    protected override string Where => "Goblin Holdout";
    protected override HashSet<string> DetectionItems => new(FishingEvidence.Water) { "WORM_MEMBRANE" };
    protected override bool RequireShardItems => true;
    // See WaterWormFishingTask's comment.
    protected override int Priority => 1;
    protected override List<MethodDrop> FormulaDrops => [new("WORM_MEMBRANE", 50)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Water_Worm";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Equip a good fishing rod and a weapon for the fight after." },
        new() { Number = 2, Text = "Type /warp crystals to get close.", OnClick = "/warp crystals" },
        new() { Number = 3, Text = "Go into the Crystal Hollows and find the Goblin Holdout area.", OnClick = WhereWikiUrl },
        new() { Number = 4, Text = "Fish there until a Water Worm bites, then kill it for its shard.", OnClick = WikiUrl },
        new() { Number = 5, Text = "You're doing it right when you collect: Water Worm shards. That's what we track for your coins/hour." },
        new() { Number = 6, Text = "Sell the shards on the Bazaar." },
        new() { Number = 7, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}
public class QuarryFishingHuntingTask : BaseFishingTask
{
    protected override string MethodName => "Quarry Fishing (Hunting)";
    protected override HashSet<string> Locations => ["The Quarry", "Quarry"];
    protected override HashSet<string> DetectionItems => FishingEvidence.Water;
    protected override bool RequireShardItems => true;
    protected override string HowTo =>
        "Use /warp hub and fish in any pond of the Hub, most often at the Village, or in the Spider's Den. "
        + "Use a Salt from the Bazaar before you kill a sea creature: your Charm Chance decides whether you get its shard. Sell the shards on the Bazaar.";
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 200)];
}
public class FestivalFishingHuntingTask : BaseFishingTask
{
    public override SkyblockEvent RequiredEvent => SkyblockEvents.FishingFestival;
    protected override string MethodName => "Festival Fishing (Hunting)";
    protected override HashSet<string> Locations => ["Festival Plaza", "Jerry's Workshop"];
    protected override HashSet<string> DetectionItems => FishingEvidence.Water;
    protected override bool RequireShardItems => true;
    protected override string HowTo =>
        "Use /warp hub and fish in any pond of the Hub, most often at the Village, or in the Spider's Den. "
        + "Use a Salt from the Bazaar before you kill a sea creature: your Charm Chance decides whether you get its shard. Sell the shards on the Bazaar.";
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 200)];
}
public class SquidFishingHuntingTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Squid";
    protected override string MethodName => "Squid Fishing (Hunting)";
    protected override HashSet<string> Locations => ["Squid Cave", "Murkwater Depths", "Murkwater Shallows", "Driptoad Delve"];
    protected override bool RequireShardItems => true;
    protected override List<MethodDrop> FormulaDrops => [new("INK_SACK", 200), new("ENCHANTED_INK_SACK", 20)];
}
public class GalateaFishingHuntingTask : CritterHuntingTask
{
    // Preserve the historical task name/key for these net-fish periods.
    protected override string MethodName => "Galatea Fishing (Hunting)";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Fishing_Nets";
    protected override HashSet<string> Locations => ["Moonglade"];
    protected override string Where => "Murkwater Loch";
    protected override bool Fallback => true;
    protected override HashSet<string> DetectionItems =>
        ["SHARD_COD", "SHARD_VERDANT", "SHARD_AZURE", "SHARD_SALMON"];
    protected override List<RequiredItem> CatchGear => [HuntingGear.BasicNet("Catch the swimming critters")];
    // Rounded down from 25 replay sessions / 2.14h. Netting these four fish requires no bait:
    // https://hypixelskyblock.minecraft.wiki/w/Fishing_Nets
    // https://hypixelskyblock.minecraft.wiki/w/Moonglade_Marsh#Critters
    protected override List<MethodDrop> FormulaDrops =>
        [new("SHARD_COD", 90), new("SHARD_VERDANT", 220), new("SHARD_AZURE", 100), new("SHARD_SALMON", 190)];
    protected override string HowTo => HuntingText.Steps(
        "Go to the water around Moonglade Marsh, for example Murkwater Loch.",
        "Find Cod, Verdants, Azures or Salmon swimming in the water.",
        "Throw a Basic Fishing Net or better to catch them and collect their shards.");
    public override string Description =>
        "Catch Cod, Verdants, Azures and Salmon in the waters of Moonglade Marsh with a Fishing Net. These swimming critters give their shards when netted; a fishing rod and a Salt are not required for these captures.";
}

public class MoongladeSeaCreaturesHuntingTask : BaseFishingTask
{
    private static readonly HashSet<string> CreatureShards =
        ["SHARD_SEA_ARCHER", "SHARD_WETWING", "SHARD_TADGANG", "SHARD_ENT", "SHARD_SEA_EMPEROR", "SHARD_NESSIE"];
    private static readonly string[] RodLoot = ["WET_WATER", "GILL_MEMBRANE", "DIVER_FRAGMENT", "MOUND_OF_SEAGRASS"];
    private static readonly HashSet<string> OtherActivityDrops =
        [.. MangroveHoneyLatheringTask.LatheringShards, "SHARD_MOCHIBEAR", "TENDER_WOOD", "VINESAP", "DEEP_ROOT"];
    protected override string MethodName => "Moonglade Sea Creatures (Hunting)";
    // Diver Fragments and Nessie's seagrass come from the Moonglade sea creatures (audit 2026-11-27: 15 players)
    protected override HashSet<string> RareDrops => [.. DeclaredLoot.SeaCreatures, "DIVER_FRAGMENT", "MOUND_OF_SEAGRASS"];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Moonglade_Marsh#Fishing_Mechanics";
    protected override HashSet<string> Locations => ["Moonglade"];
    protected override string Where => "Murkwater Loch";
    protected override HashSet<string> DetectionItems => CreatureShards;
    // These logs often outvalue the shards. Weight them after a sea-creature shard qualifies the period.
    protected override HashSet<string> EvidenceItems => ["MANGROVE_LOG", "ENCHANTED_MANGROVE_LOG", .. RodLoot];
    // Preserve sessions with direct evidence of bear feeding, tree gifts, and Mangrove honey lathering.
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items)
        => OtherActivityDrops.Any(tag => items.GetValueOrDefault(tag) > 0)
            || (FishingEvidence.BulkLogsWithOneShard(items, "MANGROVE_LOG", "ENCHANTED_MANGROVE_LOG", CreatureShards)
                && !RodLoot.Any(tag => items.GetValueOrDefault(tag) > 0));
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("fishing", 20, hard: false)];
    // Conservative party-fishing seed rounded down from 38 replay sessions / 4.2h. The Emperor and Nessie
    // are guaranteed to charm with any Charm Chance, and party loot sharing contributes to the skull rate.
    // https://hypixelskyblock.minecraft.wiki/w/Moonglade_Marsh#Fishing_Mechanics
    // https://hypixelskyblock.minecraft.wiki/w/Charm_Chance
    // https://hypixelskyblock.minecraft.wiki/w/The_Loch_Emperor
    // https://hypixelskyblock.minecraft.wiki/w/Nessie#Loot_Sharing
    // Diver Fragments: reseeded 2026-12-08 to the live pooled 4.64/h (44.6 h, 47 players; batch-4 audit). Since 0.27.3
    // Magic Find applies to the 20% skull drop of The Loch Emperor, so the older 1.06/h pool no longer holds.
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("DIVER_FRAGMENT", 4.6), new("ENCHANTED_MANGROVE_LOG", 250), new("ENCHANTED_SEA_LUMIES", 35), new("SEA_LUMIES", 3500),
        new("SHARD_NESSIE", 20), new("SHARD_SEA_EMPEROR", 35), new("SHARD_TADGANG", 18), new("SHARD_ENT", 14),
        new("SHARD_WETWING", 25), new("SHARD_SEA_ARCHER", 30), new("WET_WATER", 10), new("MANGCORE", 0.6)
    ];
    // https://hypixelskyblock.minecraft.wiki/w/Whale_Bait and https://hypixelskyblock.minecraft.wiki/w/Exalted_Lushlilac_Bonbon
    protected override List<MethodDrop> FormulaCosts => [new("WHALE_BAIT", 200), new("EXALTED_LUSHLILAC_BONBON", 1d / 24)];
    protected override HashSet<string> ObservedCostItems => [.. FishingEvidence.Baits, .. FishingEvidence.Salts];
    protected override string HowTo => HuntingText.Steps(
        "Fish with a water Fishing Rod on Moonglade Marsh.",
        "Use a Salt or another Charm Chance source, then kill the sea creatures you hook.",
        "Collect their charmed shards; Hunting Fortune increases the number of shards.");
    public override string Description =>
        "Fish up Bogged, Wetwings, Tadgangs, Ents, the Loch Emperor and Nessie on Moonglade Marsh. Kill them with Charm Chance active to obtain their shards; the Loch Emperor and Nessie are elusive creatures whose shards are guaranteed with any Charm Chance.";
}
public class OasisFishingHuntingTask : BaseFishingTask
{
    protected override string MethodName => "Oasis Fishing (Hunting)";
    protected override HashSet<string> Locations => ["Oasis", "Mushroom Desert"];
    protected override HashSet<string> DetectionItems => FishingEvidence.Water;
    protected override bool RequireShardItems => true;
    protected override string HowTo =>
        "Use /warp hub and fish in any pond of the Hub, most often at the Village, or in the Spider's Den. "
        + "Use a Salt from the Bazaar before you kill a sea creature: your Charm Chance decides whether you get its shard. Sell the shards on the Bazaar.";
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 200)];
}
/// <summary>
/// Shard fishing in the Crystal Hollows (Jungle and the other water pockets). It used to hide inside Water Fishing
/// (Hunting) next to the Hub ponds: that task ran 8.9M/h overall while its Crystal Hollows Jungle zone alone made 17.3M/h
/// and a creator reports 56.8M/h with Wooden Bait. The Goblin Holdout pond belongs to Water Worm Fishing, Magma Fields
/// is lava fishing.
/// </summary>
public class CrystalHollowsFishingHuntingTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Crystal_Hollows";
    protected override string MethodName => "Crystal Hollows Fishing (Hunting)";
    protected override HashSet<string> Locations => ["Crystal Hollows"];
    protected override HashSet<string> ExcludedZones => ["Goblin Holdout", "Magma Fields"];
    protected override bool DeclaresDropFamily(string tag) => tag.StartsWith("SHARD_", StringComparison.Ordinal);
    protected override string Where => "Jungle";
    // Shards are not required: both Water Fishing tasks dropped the Crystal Hollows, so shard-less water periods there
    // (rare, the shards are the income) must not end up without a task.
    protected override HashSet<string> DetectionItems => FishingEvidence.Water;
    // Spooky Festival fishing yields shards too: its exclusive drops send the period to Spooky Fishing
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems =>
        Locations.ToDictionary(zone => zone, _ => SpookyFishingEvidence.HuntingVeto.Union(EventOnlyLoot.FishingFestival).ToHashSet());
    protected override string HowTo =>
        "Use /warp crystals and fish in the water of the Jungle (the Crystal Hollows need Mining 12 and Heart of the Mountain 4). "
        + "Bait that targets sea creatures, like Wooden Bait, raises the shard rate. Kill the sea creatures you hook and use a Salt for their shards. Sell the shards on the Bazaar.";
    // Live 2026-12: Abyssal Miner shard ~29/h (shards only appear in this water), plus the ordinary water catches.
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_ABYSSAL_MINER", 29), new("RAW_FISH", 200)];
}
public class WaterFishingHuntingTask : BaseFishingTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Fishing";
    protected override string MethodName => "Water Fishing (Hunting)";
    protected override HashSet<string> Locations => ["Hub", "Village", "Forest", "Birch Park", "The Park", "Spider's Den"];
    // Crystal Hollows has its own task (CrystalHollowsFishingHuntingTask). Water evidence (2026-09 finding: this task absorbed Bazaar Alley shard purchases).
    // The Hub sea creatures (SkyBlock 0.28) drop shards too (Water Hydra shards in a live Fishing Outpost period, 2026-12-08).
    protected override HashSet<string> DetectionItems => FishingEvidence.HubWater;
    protected override HashSet<string> RareDrops => new(DeclaredLoot.SeaCreatures.Concat(FishingEvidence.HubSeaCreatures));
    // Spooky Festival fishing runs in the same zones and also yields shards: its drops send the period to Spooky Fishing
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems =>
        Locations.ToDictionary(zone => zone, _ => SpookyFishingEvidence.HuntingVeto.Union(EventOnlyLoot.FishingFestival).ToHashSet());
    protected override bool RequireShardItems => true;
    protected override string HowTo =>
        "Use /warp hub and fish at the Fishing Outpost or any other pond of the Hub, or in the Spider's Den. "
        + "Use a Salt from the Bazaar before you kill a sea creature: your Charm Chance decides whether you get its shard. Sell the shards on the Bazaar.";
    protected override List<MethodDrop> FormulaDrops => [new("RAW_FISH", 200)];
}
