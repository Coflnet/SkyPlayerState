using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

// ── Base for Galatea mob farm tasks ──
public abstract class BaseGalateaMobTask : MethodTask
{
    public override List<StatFactor> StatFactors =>
    [
        new("skill:Combat", 0.4, 60),
        new("hotf:tier", 0.3, 10),
        new("skill:Hunting", 0.3, 50)
    ];
    protected override string Category => "Mob Farming";
    protected override string ActionUnit => "kills";
    // killing mobs on Galatea fills contests on the side
    protected override LateRewardSpec LateReward => GalateaContestRewards.ForLocations(Locations);
    protected override List<DropEffect> Effects =>
    [
        new() { Name = "Hunting Fortune", Description = "Increases the number of captured shards", EstimatedMultiplier = 1.2 }
    ];
}

// ── Galatea mobs ──
public class CinderbatTask : BaseGalateaMobTask
{
    protected override string MethodName => "Cinderbat";
    protected override HashSet<string> Locations => ["Dive-Ember Pass", "Stride-Ember Fissure", "Side-Ember Way"];
    protected override HashSet<string> DetectionItems => ["SHARD_CINDER_BAT"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_CINDER_BAT", 300)];
    protected override string HowTo => "Go to the Ember areas on Galatea and kill Cinderbats. They spawn in lava biome areas.";
}
public class BurningsoulTask : BaseGalateaMobTask
{
    // Hypixel renamed the shard to "Inferno Demonlord Shard" (item tag stays SHARD_BURNINGSOUL) and,
    // per the community wiki (hypixelskyblock.minecraft.wiki/w/Burningsoul_Shard) and the
    // 2026-04-30 changelog, it is Epic and drops ONLY from the Inferno Demonlord boss (Blaze Slayer,
    // Crimson Isle) - T2 1.54%, T3 2.90%, T4 5.27% per kill, 1 per drop. It no longer drops from
    // Galatea ember zone mobs or the old Burningsoul Demon miniboss.
    protected override List<TaskRequirement> Requirements => [.. base.Requirements, .. SlayerRequirements.Unlock("blaze")];
    protected override string MethodName => "Inferno Demonlord";
    protected override string Category => "Slayer";
    protected override LateRewardSpec LateReward => null;
    protected override List<DropEffect> Effects => [];
    public override List<StatFactor> StatFactors => [new("skill:Combat", 1, 60)];
    // Bare island name "Crimson Isle" deliberately excluded - IndividualSlayerTask/MethodTask both
    // match via SkyblockZones.Matches, so an island-level entry would wrongly count every Crimson
    // Isle zone (Mycelium mining in Mystic Marsh, fishing in Scarleton/Oasis, ...) as this drop.
    protected override HashSet<string> Locations => ["Smoldering Tomb", "Stronghold"];
    protected override HashSet<string> DetectionItems => ["SHARD_BURNINGSOUL"];
    // ~20 T4 Inferno Demonlord kills/h (typical Blaze Slayer speed-farm) * 5.27% T4 drop chance.
    // Only the shard is modeled - the other T4 Blaze Slayer boss drops (Derelict Ashe, Blaze Rods,
    // dye chances) have no verified rates/tags elsewhere in this codebase to reuse here.
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_BURNINGSOUL", 20 * 0.0527)];
    protected override string HowTo => "Talk to Maddox at the Hub Tavern (or use an unlocked Maddox Batphone), start a Blaze Slayer quest at Tier 4, grind Blazes in the Smoldering Tomb until the Inferno Demonlord boss spawns, then kill it for a chance at an Inferno Demonlord Shard.";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Burningsoul_Shard";
    protected override List<TaskStep> Steps => InfernoDemonlordGuide.Steps(4);
}
public class LumisquidTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Lumisquid_Shard";
    protected override string MethodName => "Lumisquid";
    protected override HashSet<string> Locations => ["Squid Cave", "Murkwater Depths", "Murkwater Shallows"];
    protected override HashSet<string> DetectionItems => ["SHARD_LUMISQUID"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_LUMISQUID", 280)];
    protected override string HowTo => "Go to Squid Cave on Galatea and catch Lumisquids with a Fishing Net. Underwater Huntraps in Squid Cave can also yield their shards.";
}
public class ShellwiseTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Shellwise";
    protected override string MethodName => "Shellwise";
    protected override HashSet<string> Locations => ["Murkwater Depths"];
    protected override string Where => "Murkwater Depths";
    protected override HashSet<string> DetectionItems => ["SHARD_SHELLWISE"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_SHELLWISE", 270)];
    protected override string HowTo => "Go to Murkwater Depths on Galatea and catch Shellwises with a Basic Fishing Net or better; regular weapons cannot damage them.";
}
public class MatchoTask : BaseGalateaMobTask
{
    protected override string MethodName => "Matcho";
    protected override LateRewardSpec LateReward => null;
    public override List<StatFactor> StatFactors => [new("skill:Combat", 0.5, 60), new("skill:Hunting", 0.5, 50)];
    // Matcho is launched from the Blazing Volcano eruption on the Crimson Isle, not Galatea.
    // Verified on the community wiki 2026-09: every 120-150 minutes the volcano erupts and
    // launches coal blocks across the whole island; a Matcho spawns wherever one lands. Unlike the
    // slayer bosses (see SlayerTasks.cs), the bare island name "Crimson Isle" here is intentional,
    // not the bug it would be for a slayer - this drop really is island-wide by game design.
    protected override HashSet<string> Locations => ["Crimson Isle", "Blazing Volcano"];
    protected override HashSet<string> DetectionItems => ["SHARD_MATCHO"];
    // Reseeded 2026-12-08 from 260: live median 16.6 shards/h (Matchos exist only after an eruption, every 120-150 minutes).
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_MATCHO", 17)];
    protected override string HowTo => "Wait for the Blazing Volcano on the Crimson Isle to erupt (every 120-150 minutes), then look for Matchos anywhere a coal block landed and charm them or capture them with a Black Hole to obtain shards.";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Matcho";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Get your gear: a good sword or bow for fighting a tough Crimson Isle mob." },
        new() { Number = 2, Text = "Type /warp isle to get close.", OnClick = "/warp isle" },
        new() { Number = 3, Text = "Watch the Blazing Volcano - every 120-150 minutes it erupts with a loud explosion.", OnClick = "https://hypixelskyblock.minecraft.wiki/w/Blazing_Volcano" },
        new() { Number = 4, Text = "After it erupts, blocks (including coal) land all over the Crimson Isle. Wherever a coal block lands, a Matcho appears.", OnClick = WikiUrl },
        new() { Number = 5, Text = "Find Matchos and charm them or capture them with a Black Hole for shards." },
        new() { Number = 6, Text = "You're doing it right when you collect: Matcho Shard. That's what we track for your coins/hour." },
        new() { Number = 7, Text = "Sell the shards on the Bazaar." },
        new() { Number = 8, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}
public class StridersurferTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Stridersurfer";
    protected override string MethodName => "Stridersurfer";
    // Confirmed in production 2026-10-03: tag SHARD_STRIDER_SURFER, ~550/h at South Reaches and ~275/h
    // at Stride-Ember Fissure (Stridersurfers also walk the other Ember zones).
    protected override HashSet<string> Locations => ["South Reaches", "Stride-Ember Fissure", "Side-Ember Way", "Dive-Ember Pass"];
    protected override HashSet<string> DetectionItems => ["SHARD_STRIDER_SURFER"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_STRIDER_SURFER", 550)];
    protected override string HowTo => "Go to Stride-Ember Fissure on Galatea and charm Stridersurfers or capture them with a Black Hole for shards. They can also be fished up there at Fishing XVII.";
}
public class SporeTask : BaseGalateaMobTask
{
    protected override string MethodName => "Spore";
    protected override HashSet<string> Locations => ["Moonglade Marsh", "Wyrmgrove Tomb", "Tomb Floodway"];
    protected override HashSet<string> DetectionItems => ["SHARD_SPORE"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_SPORE", 300)];
    protected override string HowTo => "Go to Moonglade Marsh or Wyrmgrove Tomb on Galatea and kill Spore mobs.";
}
public class BladesoulTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Bladesoul";
    protected override string MethodName => "Bladesoul";
    protected override LateRewardSpec LateReward => null;
    protected override List<DropEffect> Effects => [];
    public override List<StatFactor> StatFactors => [new("skill:Combat", 1, 60)];
    // Bladesoul is a respawning boss in the Stronghold (Crimson Isle); it drops no shard.
    protected override HashSet<string> Locations => ["Stronghold"];
    protected override HashSet<string> DetectionItems => ["HALLOWED_SKULL", "MAGMA_URCHIN"];
    // Barbarian Duke X shares the Stronghold and the Magma Urchin; this boss is the one only listed there.
    protected override int Priority => 1;
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("HALLOWED_SKULL", 12), new("COAL", 300), new("ENCHANTED_COAL", 12),
        new("MAGMA_URCHIN", 0.24), new("RAGNAROCK_AXE", 0.06)
    ];
    // https://hypixelskyblock.minecraft.wiki/w/Bladesoul
    protected override string HowTo => "Go to the Stronghold on the Crimson Isle and kill the Bladesoul boss (respawns ~5 min; needs 250,000 damage to qualify for loot).";
}
public class JoydiveTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Joydive";
    protected override string MethodName => "Joydive";
    protected override HashSet<string> Locations => ["Murkwater Shallows", "Murkwater Depths"];
    protected override string Where => "Murkwater Depths";
    protected override HashSet<string> DetectionItems => ["SHARD_JOYDIVE"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_JOYDIVE", 280)];
    protected override string HowTo => "Go to Murkwater Depths or Murkwater Shallows on Galatea and throw a Fishing Net at a Joydive. Follow it into its cave, then use the net again once it stops to capture it.";
}
public class DrownedTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Drowned_Shard";
    protected override string MethodName => "Drowned";
    // Kelpwoven Tunnels is for Spikes; Drowned (Tidetot/Hydrospear/Seacurse) is in the Drowned Reliquary.
    protected override HashSet<string> Locations => ["Drowned Reliquary", "Murkwater Depths"];
    protected override HashSet<string> DetectionItems => ["SHARD_DROWNED"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_DROWNED", 300)];
    protected override string HowTo => "Go to Drowned Reliquary on Galatea and charm Drowned mobs or capture them with a Black Hole. Huntraps placed there can also yield Drowned Shards.";
}
public class CoralotTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Coralot";
    protected override string MethodName => "Coralot";
    // Island key (2026-09-27 production log finding: the shard shows up all over Moonglade, not
    // just the zones this used to list) - the shard tag is the specific evidence.
    protected override HashSet<string> Locations => ["Moonglade"];
    // Island keys are never zones themselves (see SkyblockZones.cs) - name a real zone so Where/
    // Island/WikiUrl/Warp still resolve (same fix as HelixForagingTask/FigForagingTask).
    protected override string Where => "Murkwater Loch";
    protected override HashSet<string> DetectionItems => ["SHARD_CORALOT"];
    protected override BulkItemRule BulkYield => MoongladeWoodcutting.Rule;
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_CORALOT", 260)];
    protected override string HowTo => "Go to Murkwater Loch or the Wetlands on Galatea. Approach a Coralot and stand still until its warning sign disappears, then capture it with a Fishing Net or Lasso.";
}
public class BambuleafTask : BaseGalateaMobTask
{
    protected override HashSet<string> ObservedCostItems => ["BAMBOO"];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Bambuleaf";
    protected override string MethodName => "Bambuleaf";
    // Island key - see CoralotTask's comment.
    protected override HashSet<string> Locations => ["Moonglade"];
    protected override string Where => "Tranquility Sanctum";
    protected override HashSet<string> DetectionItems => ["SHARD_BAMBULEAF"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_BAMBULEAF", 260)];
    protected override string HowTo => "Go to Tranquility Sanctum on Galatea during spring or summer and feed a Bambuleaf 40–44 Bamboo until it passes out and awards its shard.";
}
public class HideonleafTask : BaseGalateaMobTask
{
    protected override string MethodName => "Hideonleaf";
    // Island key - see CoralotTask's comment.
    protected override HashSet<string> Locations => ["Moonglade"];
    protected override string Where => "North Wetlands";
    protected override HashSet<string> DetectionItems => ["SHARD_HIDEONLEAF"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_HIDEONLEAF", 250)];
    protected override string HowTo => "Find Hideonleafs hiding among green blocks on Galatea. Stand on one to make it shoot, then hit its bullet back three times to obtain its shard.";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Hideonleaf";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Find a Hideonleaf among green blocks on Galatea." },
        new() { Number = 2, Text = "Type /warp galatea to get close.", OnClick = "/warp galatea" },
        new() { Number = 3, Text = "Go to the Wetlands (North or South) or Evergreen Plateau on Galatea.", OnClick = WhereWikiUrl },
        new() { Number = 4, Text = "Stand on a Hideonleaf, then hit its bullet back three times to obtain its shard.", OnClick = WikiUrl },
        new() { Number = 5, Text = "You're doing it right when you collect: Hideonleaf Shard. That's what we track for your coins/hour." },
        new() { Number = 6, Text = "Sell the shards on the Bazaar." },
        new() { Number = 7, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}
public class DreadwingTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Dreadwing";
    protected override string MethodName => "Dreadwing";
    // Island key - see CoralotTask's comment (Dreadwing spawns from breaking trees, reported all
    // over Moonglade, not just Moonglade Marsh).
    protected override HashSet<string> Locations => ["Moonglade"];
    protected override string Where => "Moonglade Marsh";
    protected override HashSet<string> DetectionItems => ["SHARD_DREADWING"];
    // The 0.27.3 phantom loot includes Fig Logs, so small stacks can be part of a hunt.
    // https://hypixel.net/threads/hypixel-skyblock-0-27-3-magic-find-rework-accessory-bag-revamp-and-more.6169127/
    // Production 2026-11-27–29: Dreadwing also claimed periods with 1700+ raw logs or 10+ enchanted logs.
    protected override BulkItemRule BulkYield => MoongladeWoodcutting.Rule;
    // Dreadwing 3, Phanflare 7 and Phanpyre 6 per 5 minutes (shard calculator); Phanflare/Phanpyre also come from Fig and
    // Mangrove tree gifts, so they are only rates here and no detection items.
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_DREADWING", 36), new("SHARD_PHANFLARE", 84), new("SHARD_PHANPYRE", 72)];
    protected override string HowTo =>
        "Use /warp galatea and cut Fig or Mangrove trees in Moonglade Marsh to spawn Dreadwings, Phanflares and Phanpyres. "
        + "Throw a Lasso at each phantom and reel it in to capture its shard. Tree Lurker improves their spawn chances.";
}
public class SpikeTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Spike";
    protected override string MethodName => "Spike";
    protected override HashSet<string> Locations => ["Kelpwoven Tunnels", "Murkwater Shallows", "Murkwater Depths"];
    protected override HashSet<string> DetectionItems => ["SHARD_SPIKE"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_SPIKE", 270)];
    protected override string HowTo => "Find Spikes in the underwater areas on Galatea and use a Turbo Fishing Net from a distance to capture them. They take 10 damage per hit regardless of Pull.";
}
public class SeerTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Seer";
    protected override string MethodName => "Seer";
    protected override LateRewardSpec LateReward => null;
    public override List<StatFactor> StatFactors => [new("skill:Combat", 0.5, 60), new("skill:Hunting", 0.5, 50)];
    // The Seer is in Dragon's Nest (bottom of The End), not on Galatea.
    protected override HashSet<string> Locations => ["Dragon's Nest"];
    protected override HashSet<string> DetectionItems => ["SHARD_SEER"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_SEER", 240)];
    protected override string HowTo => "Go to Dragon's Nest in The End and charm Seers or capture them with a Black Hole to obtain Seer Shards.";
}
public class MochibearkTask : BaseGalateaMobTask
{
    protected override HashSet<string> ObservedCostItems => ["BAMBOO"];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Mochibear";
    protected override string MethodName => "Mochibear";
    // Island key - see CoralotTask's comment.
    protected override HashSet<string> Locations => ["Moonglade"];
    protected override string Where => "Tranquility Sanctum";
    protected override HashSet<string> DetectionItems => ["SHARD_MOCHIBEAR"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_MOCHIBEAR", 250)];
    protected override string HowTo => "Go to Tranquility Sanctum on Galatea during autumn or winter and feed a Mochibear 40–44 Bamboo until it passes out and awards its shard.";
}
public class MossybitTask : BaseGalateaMobTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Mossybit";
    protected override string MethodName => "Mossybit";
    // Island key - see CoralotTask's comment.
    protected override HashSet<string> Locations => ["Moonglade"];
    protected override string Where => "Murkwater Loch";
    protected override HashSet<string> DetectionItems => ["SHARD_MOSSYBIT"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_MOSSYBIT", 250)];
    protected override string HowTo => "Go to the land around Murkwater Loch on Galatea and click a Mossybit. Follow its green particles and interact again after each jump until it tires out and drops its shard.";
}

// ── Non-Galatea mobs ──
public class VoraciousSpiderTask : MethodTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Voracious_Spider";
    protected override string MethodName => "Voracious Spider";
    protected override string Category => "Mob Farming";
    protected override string ActionUnit => "kills";
    protected override HashSet<string> Locations => ["Spider's Den", "The Spider's Den", "Arachne's Sanctuary", "Spider Mound"];
    // Voracious Spiders drop String (100%) + Spider Eye; Tarantula Web is a Broodfather-boss drop, not this mob.
    protected override HashSet<string> DetectionItems => ["SHARD_VORACIOUS_SPIDER", "STRING"];
    // A period with Tarantula Web is a Spider Slayer fight (TarantulaSlayerTask) whatever else dropped.
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems =>
        Locations.ToDictionary(zone => zone, _ => new HashSet<string> { "TARANTULA_WEB" });
    protected override List<MethodDrop> FormulaDrops => [new("STRING", 4000), new("SPIDER_EYE", 300)];
    protected override string Where => "Arachne's Burrow";
    protected override string HowTo => "Go to Arachne's Burrow or Arachne's Sanctuary in the Spider's Den and kill Voracious Spiders. They drop String and Spider Eyes.";
    protected override List<RequiredItem> RequiredItems => [new() { ItemTag = "ASPECT_OF_THE_DRAGON", Reason = "Weapon" }];
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance", EstimatedMultiplier = 1.2 },
        new() { Name = "Looting enchantment", Description = "Increases drop quantity", EstimatedMultiplier = 1.15 }
    ];
}
public class GoldenGhoulTask : MethodTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Golden_Ghoul";
    protected override string MethodName => "Golden Ghoul";
    protected override string Category => "Mob Farming";
    protected override string ActionUnit => "kills";
    // Golden Ghouls spawn in the Hub Crypts (via Graveyard/Coal Mine); Golden Powder is a rare 0.05% drop.
    // GOLD_INGOT: Golden Ghouls also drop 1-10 Gold Ingots per kill - see RevenantSlayerTask
    // (SlayerTasks.cs), which shares this zone (Revenant Horror is also farmed in the Hub Crypts)
    // and takes priority whenever its own Revenant Flesh is present.
    protected override HashSet<string> Locations => ["Crypts", "Graveyard", "Coal Mine"];
    protected override HashSet<string> DetectionItems => ["SHARD_GOLDEN_GHOUL", "GOLDEN_POWDER", "GOLD_INGOT"];
    protected override List<MethodDrop> FormulaDrops => [new("GOLDEN_POWDER", 0.5)];
    protected override string HowTo => "Go to the Crypts below the Graveyard in the Hub and kill Golden Ghouls for Gold Ingots and a rare chance at Golden Powder.";
    protected override List<RequiredItem> RequiredItems => [new() { ItemTag = "ASPECT_OF_THE_DRAGON", Reason = "Weapon" }];
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance", EstimatedMultiplier = 1.2 }
    ];
}
public class StarSentryTask : MethodTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Star_Sentry";
    protected override string MethodName => "Star Sentry";
    protected override string Category => "Mob Farming";
    protected override string ActionUnit => "kills";
    // Star Sentry spawns in the Dwarven Mines during the Fallen Star event, not in The End.
    protected override HashSet<string> Locations => ["Dwarven Mines", "Royal Mines", "Rampart's Quarry"];
    protected override HashSet<string> DetectionItems => ["SHARD_STAR_SENTRY"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_STAR_SENTRY", 200)];
    protected override string HowTo => "Follow the Fallen Star event in the Dwarven Mines. Charm Star Sentries or capture them with a Black Hole for shards.";
    protected override List<RequiredItem> RequiredItems => [new() { ItemTag = "ASPECT_OF_THE_DRAGON", Reason = "Weapon" }];
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance", EstimatedMultiplier = 1.2 }
    ];
}
public class AutomatonTask : MethodTask
{
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Automaton";
    protected override string MethodName => "Automaton";
    protected override string Category => "Mob Farming";
    protected override string ActionUnit => "kills";
    protected override HashSet<string> Locations => ["Precursor Remnants", "Lost Precursor City", "Crystal Hollows"];
    protected override HashSet<string> DetectionItems => ["CONTROL_SWITCH", "ELECTRON_TRANSMITTER", "FTX_3070", "ROBOTRON_REFLECTOR", "SUPERLITE_MOTOR", "SYNTHETIC_HEART"];
    // Crafting a Precursor Apparatus consumes one of each part: counted as a cost (full value rates only), the apparatus no
    // longer books the parts' value a second time (the parts were already counted when they dropped).
    protected override HashSet<string> FullValueCostItems => DetectionItems;
    // The parts also come out of the treasure chests of powder mining (see PrecursorCityPowderMiningTask), where they outvalue
    // the mined stone: a period of bulk mining output is Precursor City Powder Mining's, not a robot fight.
    protected override BulkItemRule BulkYield => PowderMiningEvidence.MiningBulk;
    protected override List<MethodDrop> FormulaDrops =>
    [
        new("CONTROL_SWITCH", 3), new("ELECTRON_TRANSMITTER", 3), new("FTX_3070", 3),
        new("ROBOTRON_REFLECTOR", 3), new("SUPERLITE_MOTOR", 3), new("SYNTHETIC_HEART", 3)
    ];
    protected override string HowTo => "Go to the Precursor Remnants in the Crystal Hollows and kill Automatons for robot parts.";
    protected override List<RequiredItem> RequiredItems => [new() { ItemTag = "ASPECT_OF_THE_DRAGON", Reason = "Weapon" }];
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance", EstimatedMultiplier = 1.2 }
    ];
}
public class XyzMobTask : MethodTask
{
    protected override string MethodName => "Xyz";
    protected override string Category => "Mob Farming";
    protected override string ActionUnit => "kills";
    protected override HashSet<string> Locations => ["Crystal Hollows", "Precursor Remnants", "Lost Precursor City"];
    protected override HashSet<string> DetectionItems => ["SHARD_XYZ"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_XYZ", 200)];
    protected override string HowTo => "Go to Crystal Hollows and kill Xyz mobs in the Precursor area.";
    protected override List<RequiredItem> RequiredItems => [new() { ItemTag = "ASPECT_OF_THE_DRAGON", Reason = "Weapon" }];
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance", EstimatedMultiplier = 1.2 }
    ];
}
public class GhostMobTask : MethodTask
{
    protected override string MethodName => "Ghost";
    protected override string Category => "Mob Farming";
    protected override string ActionUnit => "kills";
    protected override HashSet<string> Locations => ["Dwarven Mines", "The Mist", "Goblin Holdout"];
    protected override HashSet<string> DetectionItems => ["SHARD_GHOST"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_GHOST", 50)];
    protected override string HowTo => "Go to The Mist in the Dwarven Mines and kill Ghosts. They drop Ghost shards used in the Hunting system.";
    protected override List<RequiredItem> RequiredItems => [new() { ItemTag = "ASPECT_OF_THE_DRAGON", Reason = "Weapon" }];
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance", EstimatedMultiplier = 1.2 },
        new() { Name = "Kill speed", Description = "Faster killing means more coins per hour", EstimatedMultiplier = 1.3 }
    ];
}

/// <summary>Goblins in the Goblin Burrows (Dwarven Mines) - drop colored Goblin Eggs and Goblin armor pieces.</summary>
public class GoblinFarmingTask : MethodTask
{
    protected override string MethodName => "Goblin Farming";
    protected override string Category => "Mob Farming";
    protected override string ActionUnit => "kills";
    protected override HashSet<string> Locations => ["Goblin Burrows"];
    protected override HashSet<string> DetectionItems =>
        ["GOBLIN_EGG", "GOBLIN_EGG_RED", "GOBLIN_EGG_YELLOW", "GOBLIN_EGG_GREEN", "GOBLIN_HELMET", "GOBLIN_CHESTPLATE", "GOBLIN_LEGGINGS", "GOBLIN_BOOTS"];
    // Production median (2026-09) per 10-min period * 6: GOBLIN_EGG 3.
    protected override List<MethodDrop> FormulaDrops => [new("GOBLIN_EGG", 18)];
    protected override string HowTo => "Go to the Goblin Burrows in the Dwarven Mines and kill Goblins for their eggs and armor pieces.";
    // no RequiredItems/Effects: Goblins are low level mobs, no specific gear or stat is verified to matter
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Goblin_Burrows";
}

// ── Combat farm tasks (discovered from unclassified production revenue 2026-09) ──
// The shared BaseCombatFarmTask (skill:Combat 0.7 + gear:HUNT_WEAPON 0.3, a generic Looting effect)
// was removed 2026-09: HUNT_WEAPON is the Galatea Hunting-axe ladder and has nothing to do with
// Ghosts or Blazes, so it showed players irrelevant "how to replicate" info. Each task below now
// carries its own accurate StatFactors/RequiredItems/Effects instead.

public class GhostMistTask : MethodTask
{
    // Also covers the former "Ghost (Hunting)" (see RetiredTasks): the same kills give the drops and the shard.
    protected override string MethodName => "Ghost (The Mist)";
    protected override string Category => "Mob Farming";
    protected override string ActionUnit => "kills";
    protected override HashSet<string> Locations => ["The Mist"];
    protected override HashSet<string> DetectionItems => ["SORROW", "VOLTA", "PLASMA", "SHARD_GHOST"];
    // Reseeded 2026-12-08 (batch-4 audit): 0.27.3 raised Volta 0.2% -> 1%, Sorrow 0.12% -> 0.4%, Plasma 0.1% -> 0.4%
    // (https://hypixelskyblock.minecraft.wiki/w/Ghost). Live pooled rates over 78.8 h: Sorrow 31.7/h, Plasma 28.1/h;
    // Volta is not in the published drop rows, so it follows the 24h Mist summaries' Volta:Sorrow ratio (1,010:394).
    // Ghost shards: 157/h over 56 h and 152/h over 9 h in the two tasks merged here (2027-01-01).
    // About 5,000 kills/h (Ghost Guide, 0.27.3) gives 20 Sorrow/h at 0.4%; the live 30/h implies about +50% Magic Find.
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_GHOST", 150), new("VOLTA", 80), new("SORROW", 30), new("PLASMA", 28)];
    protected override double ActionsPerHour => 5000;
    // Verified on the community wiki 2026-09: Ghosts have 1,000,000 HP and are immune to bows/arrows,
    // magic and ability damage - only melee weapon hits work (Fire Aspect/Venomous enchant procs
    // still apply on a melee hit). No gear:HUNT_WEAPON factor - that's the unrelated Galatea
    // Hunting-axe ladder. Mining XII gates access to The Mist, so it matters as much as Combat here.
    public override List<StatFactor> StatFactors => [new("skill:Combat", 0.6, 60), new("skill:Mining", 0.4, 60)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Ghost";
    protected override List<RequiredItem> RequiredItems => [
        new() { ItemTag = "GIANTS_SWORD", Reason = "High-damage melee weapon - Ghosts are immune to bows, magic and abilities; needs an F6 clear" }
    ];
    protected override List<DropEffect> Effects =>
    [
        new() { Name = "Magic Find", Description = "More Sorrow/Plasma drops", EstimatedMultiplier = 1.2 },
        new() { Name = "Strength & Crit Damage", Description = "Faster kills - Ghosts have 1M HP", EstimatedMultiplier = 1.15 }
    ];
    protected override string HowTo =>
        "Type /warp mines and go down into The Mist (needs Mining XII). Ghosts have 1M HP and can only be "
        + "damaged by melee weapon hits - bows, magic and abilities do nothing. Target the ones standing on "
        + "stone walls. " + ShardHint + " Sell the shards, Sorrow, Volta and Plasma on the Bazaar.";
    private const string ShardHint =
        "Each kill can also give a Ghost Shard, depending on your Charm Chance; a Black Hole catches a Ghost for its shard.";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Level Mining to XII - needed to reach The Mist." },
        new() { Number = 2, Text = "Get a high-damage melee weapon: Emerald Blade, Giant's Sword (needs an F6 clear) or Dark Claymore (needs an M7 clear)." },
        new() { Number = 3, Text = "Type /warp mines to get close.", OnClick = "/warp mines" },
        new() { Number = 4, Text = "Go down into The Mist, in the Dwarven Mines.", OnClick = WhereWikiUrl },
        new() { Number = 5, Text = "Ghosts have 1M HP and are immune to bows, magic and abilities - only melee weapon hits work.", OnClick = WikiUrl },
        new() { Number = 6, Text = "Target the Ghosts standing on stone walls - they're the easiest to hit." },
        new() { Number = 7, Text = ShardHint },
        new() { Number = 8, Text = $"You're doing it right when you start collecting: {TaskItemNames.ReadableList(["SORROW", "VOLTA", "PLASMA", "SHARD_GHOST"])}. That's what we track for your coins/hour." },
        new() { Number = 9, Text = "Sell Sorrow, Volta, Plasma and the Ghost shards on the Bazaar." },
        new() { Number = 10, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}

// Renamed from BlazeFarmingTask 2026-09 ("Blaze Farming (Smoldering Tomb)" -> "Blaze Slayer",
// Category "Mob Farming" -> "Slayer"): Derelict Ashe is only dropped by the Inferno Demonlord
// (Blaze Slayer boss), never by regular Blazes, so periods collecting DERELICT_ASHE are Blaze
// Slayer sessions, not passive mob farming - production data (2026-09) shows this spread over Smoldering
// Tomb, The Wasteland, Stronghold, Magma Chamber and Mystic Marsh, not just the Tomb.
public class BlazeSlayerTask : MethodTask
{
    // the boss's RNG meter drops
    protected override HashSet<string> RareDrops => DeclaredLoot.Slayer("Inferno Demonlord");
    protected override List<TaskRequirement> Requirements => SlayerRequirements.Unlock("blaze");
    protected override string MethodName => "Blaze Slayer";
    protected override string Category => "Slayer";
    protected override string ActionUnit => "kills";
    // Bare island key (not just "Smoldering Tomb") - the boss/its Blazes are fought across the
    // whole Crimson Isle. This is safe against false positives from unrelated Crimson Isle
    // activity (Mycelium mining, fishing, ...) because the required DetectionItems below
    // (DERELICT_ASHE) is exclusive to this boss - see BurningsoulTask's own comment for why a bare
    // island name is normally risky for a slayer boss.
    protected override HashSet<string> Locations => ["Crimson Isle"];
    protected override string Where => "Smoldering Tomb";
    // Must not steal from BurningsoulTask (SHARD_BURNINGSOUL, "Inferno Demonlord"): that task
    // requires its own shard, this one requires only the boss-exclusive Derelict Ashe, so a window
    // with only one of the two only ever matches the corresponding task.
    // The RNG drops are exclusive to the boss as well: a kill that drops only one of them (3 High Class Archfiend
    // Dice, ~99M, went unclassified or to Crimson Isle Mobs) is still a Blaze Slayer kill.
    protected override HashSet<string> DetectionItems =>
    [
        "DERELICT_ASHE", "KELVIN_INVERTER", "SUBZERO_INVERTER", "MANA_DISINTEGRATOR", "SCORCHED_POWER_CRYSTAL", "ARCHFIEND_DICE",
        "HIGH_CLASS_ARCHFIEND_DICE", "SCORCHED_BOOKS", "WILSON_ENGINEERING_PLANS", "ARROW_BUNDLE_MAGMA",
        // the last three are boss drops seen inside Blaze Slayer periods in production 2026-10-11 (casing as booked); Smoldering
        // comes from the tomb blazes killed for the quest
        "ENCHANTMENT_ULTIMATE_REITERATE_1", "CRUDE_GABAGOOL_DISTILLATE", "POTION_wisp_ice"
    ];
    protected override HashSet<string> EvidenceItems => ["ENCHANTMENT_SMOLDERING_1"];
    // Per player medians of production (2026-12-06..08, 28 players with 30+ minutes in the Crimson Isle zones). The boss
    // drops 64-96 Derelict Ashe at Tier IV (wiki), and since 0.27.3 (2026-11-17) every point of Magic Find adds a 1% chance
    // of another full set to a 100% drop, so with a few hundred Magic Find a kill gives several hundred. The 2026-09 seed
    // (60 Ashe/h) was ~100x below that: a fresh aggregate was shrunk toward it, and drops without data showed it.
    protected override List<MethodDrop> FormulaDrops =>
        [new("DERELICT_ASHE", 6_300), new("BLAZE_ROD", 3_300), new("BLAZE_ASHES", 36)];
    protected override double ActionsPerHour => 4; // bosses, not regular kills
    public override List<StatFactor> StatFactors => [new("skill:Combat", 1.0, 60)];
    // No RequiredItems - the weapon choice is covered in the Steps below instead.
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Inferno_Demonlord";
    protected override string HowTo =>
        "Talk to Maddox at the Hub Tavern (or use an unlocked Maddox Batphone), start a Blaze Slayer quest, and kill Blazes in the Smoldering Tomb or The Wasteland for Combat "
        + "XP until the Inferno Demonlord boss spawns. Kill the boss - it's the only source of Derelict Ashe. "
        + "Sell Derelict Ashe and Blaze Rods on the Bazaar.";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Start the quest at Maddox in the Hub Tavern, or use a Maddox Batphone after unlocking it at Zombie Slayer III.", OnClick = "https://hypixelskyblock.minecraft.wiki/w/Maddox_Batphone" },
        new() { Number = 2, Text = "Type /warp isle to get close.", OnClick = "/warp isle" },
        new() { Number = 3, Text = "Talk to Maddox (or use your Batphone) and start a Blaze Slayer quest.", OnClick = "https://hypixelskyblock.minecraft.wiki/w/Maddox_the_Slayer" },
        new() { Number = 4, Text = "Go to the Smoldering Tomb (or The Wasteland) and kill regular Blazes there - that's where most players get their Blaze Slayer Combat XP.", OnClick = "https://hypixelskyblock.minecraft.wiki/w/Smoldering_Tomb" },
        new() { Number = 5, Text = "For Tier II+ bring paired Blaze Slayer daggers and match their attunement to the boss and demons. Use health and True Defense against true damage." },
        new() { Number = 6, Text = "Once you've killed enough Blazes, the Inferno Demonlord boss spawns - kill it to finish the quest.", OnClick = WikiUrl },
        new() { Number = 7, Text = $"You're doing it right when you start collecting: {TaskItemNames.ReadableList(["DERELICT_ASHE", "BLAZE_ROD", "BLAZE_ASHES"])}. That's what we track for your coins/hour." },
        new() { Number = 8, Text = "Sell Derelict Ashe and Blaze Rods on the Bazaar." },
        new() { Number = 9, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}
