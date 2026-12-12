using Coflnet.Sky.Commands.MC;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Base class for slayer tasks that tracks profit using player period data.
/// </summary>
public abstract class IndividualSlayerTask : ProfitTask
{
    protected abstract string SlayerName { get; }
    /// <summary>Breakdown category. "Slayer" means Maddox slayer quests only; other bosses override it.</summary>
    protected virtual string Category => "Slayer";
    protected abstract HashSet<string> LocationNames { get; }
    /// <summary>Public accessor for tests to audit LocationNames (see SkyblockZones bare-island-name regression).</summary>
    public HashSet<string> LocationNamesForTest => LocationNames;

    /// <summary>Where a slayer boss is fought - defaults to the first of its LocationNames.</summary>
    protected override string Where => LocationNames.FirstOrDefault();
    protected override IEnumerable<string> AreaZones => LocationNames;
    /// <summary>
    /// Falls back to the island's wiki page (always resolvable - see SkyblockZones.IslandInfo);
    /// specific bosses (Inferno Demonlord) override this with the boss's own wiki page.
    /// </summary>
    protected override string WikiUrl => WhereWikiUrl;

    /// <summary>
    /// Generic followable steps: start the quest via Maddox, grind the required mobs, kill the
    /// boss. Overridden per-boss (see T3/T4InfernoDemonlordTask) with more specific directions.
    /// </summary>
    protected override List<TaskStep> Steps
    {
        get
        {
            var steps = new List<TaskStep>();
            void Add(string text, string onClick = null) => steps.Add(new TaskStep { Number = steps.Count + 1, Text = text, OnClick = onClick });
            var warp = EffectiveWarpCommand;
            if (warp != null)
                Add($"Type {warp} to get close.", warp);
            Add("Visit Maddox in the Hub Tavern to start quests. At Wolf Slayer III you earn a Maddox Batphone and unlock its recipe for remote calls.",
                "https://hypixelskyblock.minecraft.wiki/w/Maddox_Batphone");
            Add($"Talk to Maddox (or use your Batphone) and start a {SlayerName} quest.", "https://hypixelskyblock.minecraft.wiki/w/Maddox_the_Slayer");
            if (Where != null)
                Add($"Kill the mobs the quest asks for near {Where} until the boss spawns.", WhereWikiUrl);
            Add("Kill the boss to finish the quest and get your Slayer rewards.");
            Add("Sell the shards and rare item drops on the Bazaar or Auction House.");
            Add("Check /cofl task again to see your real coins/hour.");
            return steps;
        }
    }

    public override Task<TaskResult> Execute(TaskParams parameters)
    {
        var matched = parameters.LocationProfit
            .Where(lp => SkyblockZones.Matches(LocationNames, lp.Key))
            .SelectMany(lp => lp.Value)
            .ToList();

        if (matched.Count == 0)
            return Task.FromResult(new TaskResult
            {
                ProfitPerHour = 0,
                Message = $"No {SlayerName} activity tracked so far.",
                Details = $"Do some {SlayerName} slayer runs so we can calculate your profitability.",
                OnClick = EffectiveWarpCommand,
                Breakdown = NewGuidanceBreakdown(Category, "none")
            });

        var totalProfit = matched.Sum(p => (double)p.Profit);
        var totalHours = matched.Sum(p => (p.EndTime - p.StartTime).TotalHours);
        if (totalHours <= 0)
            return Task.FromResult(new TaskResult
            {
                ProfitPerHour = 0,
                Message = $"{SlayerName} sessions too short.",
                Name = SlayerName,
                OnClick = EffectiveWarpCommand,
                Breakdown = NewGuidanceBreakdown(Category, "none")
            });

        var perHour = totalProfit / totalHours;
        var items = matched.SelectMany(p => p.ItemsCollected)
            .Where(i => !PseudoItems.IsPseudo(i.Key))
            .GroupBy(i => i.Key).ToDictionary(g => g.Key, g => (long)g.Sum(v => v.Value))
            .OrderByDescending(i => i.Value);
        var fmt = parameters.Formatter;
        var formattedDuration = fmt.FormatTime(TimeSpan.FromHours(totalHours));
        var itemBreakDown = items.Take(15)
            .Select(i => $"{McColorCodes.YELLOW}{i.Key} {McColorCodes.GRAY}x{i.Value}")
            .DefaultIfEmpty("No items tracked").Aggregate((a, b) => a + "\n" + b);

        var breakdown = NewGuidanceBreakdown(Category, "player_data");
        breakdown.TrackedHours = totalHours;
        breakdown.Drops = items.Take(15).Select(i => new DropInfo
        {
            ItemTag = i.Key,
            RatePerHour = i.Value / totalHours,
            PriceEach = 0
        }).ToList();

        return Task.FromResult(new TaskResult
        {
            ProfitPerHour = (int)perHour,
            Message = $"{SlayerName} earning {McColorCodes.AQUA}{fmt.FormatPrice((long)totalProfit)} {McColorCodes.GRAY}over {formattedDuration}.",
            Details = $"Time tracked: {formattedDuration}\nItems collected:\n{itemBreakDown}",
            Name = SlayerName,
            OnClick = EffectiveWarpCommand,
            Breakdown = breakdown
        });
    }
}

/// <summary>
/// Boss-only drops of the slayer tasks that name one in their comments. The mobs killed to spawn the boss
/// drop their small items in earlier periods, the boss drops these afterwards, which is one action: a
/// period of nothing but these counts for at least this long. 5 minutes is deliberately modest (the
/// per-period floor never reaches back across the previous period, so it cannot double count the mob
/// time). Only declared where the code says the item is boss-only (NULL_SPHERE: T4Voidglooms'
/// ZoneDetectionItems; TARANTULA_WEB: "the boss drops Tarantula Web (the Voracious Spider mob does not)").
/// </summary>
/// <summary>
/// Slayer unlock and tier requirements. Source: https://hypixelskyblock.minecraft.wiki/w/Slayer (and the boss pages).
/// Each boss family opens when another family's tier was killed (Spider: Revenant T2, Wolf: Tarantula T2,
/// Enderman: Sven T4, Blaze: Voidgloom T3); each tier needs the previous tier of the same boss killed. The
/// Vampire unlock is described differently on different wiki pages, so it is not declared.
/// </summary>
internal static class SlayerRequirements
{
    private static readonly Dictionary<string, (string Slayer, int Tier)> Unlocks = new()
    {
        ["spider"] = ("zombie", 2),
        ["wolf"] = ("spider", 2),
        ["enderman"] = ("wolf", 4),
        ["blaze"] = ("enderman", 3),
    };

    /// <summary>Combat level per Revenant Horror tier 2..5 (tier 1 needs none).</summary>
    private static readonly int[] RevenantCombat = [5, 10, 15, 25];

    /// <summary>Only what opens the boss family, for tasks that are not tied to one boss tier.</summary>
    public static List<TaskRequirement> Unlock(string slayer) =>
        Unlocks.TryGetValue(slayer, out var unlock) ? [TaskRequirement.SlayerTier(unlock.Slayer, unlock.Tier)] : [];

    /// <summary>The family unlock, the previous tier killed and the tier's own combat/slayer level gates.</summary>
    public static List<TaskRequirement> ForTier(string slayer, int tier)
    {
        var requirements = new List<TaskRequirement>();
        if (slayer == "zombie" && tier >= 2)
            requirements.Add(TaskRequirement.Skill("combat", RevenantCombat[tier - 2]));
        if (tier == 5 && slayer is "zombie" or "spider")
        {
            requirements.Add(TaskRequirement.Skill("combat", 25));
            requirements.Add(TaskRequirement.SlayerLevel(slayer, 7));
        }
        requirements.AddRange(Unlock(slayer));
        if (tier > 1)
            requirements.Add(TaskRequirement.SlayerTier(slayer, tier - 1));
        return requirements;
    }
}

internal static class SlayerBossDrops
{
    public const string Label = "Boss drop";
    // Guess. No slayer run-length key is recorded (no verified signal in the data, see RunLengthKeys); once one exists, e.g. "slayer:<boss>:<tier>", replace this with its median.
    public static readonly TimeSpan Earn = TimeSpan.FromMinutes(5);
    public static readonly LateRewardSpec NullSphere = new(new HashSet<string> { "NULL_SPHERE" }, Earn, Label);
    public static readonly LateRewardSpec TarantulaWeb = new(new HashSet<string> { "TARANTULA_WEB" }, Earn, Label);
}

// ── Blaze Slayer ──
// Bare island name "Crimson Isle" deliberately excluded from LocationNames below - it is fought
// in the Smoldering Tomb specifically (see InfernoDemonlordGuide), and IndividualSlayerTask.Execute
// matches via SkyblockZones.Matches, so an island-level entry would wrongly count every Crimson
// Isle zone (Mycelium mining in Mystic Marsh, fishing in Scarleton/Oasis, ...) as this slayer.
public class T4InfernoDemonlordTask : IndividualSlayerTask
{
    protected override List<TaskRequirement> Requirements => SlayerRequirements.ForTier("blaze", 4);
    protected override string SlayerName => "T4 Inferno Demonlord";
    protected override HashSet<string> LocationNames => ["Stronghold", "Smoldering Tomb", "The Bastion"];
    public override string Description => "T4 Inferno Demonlord (Blaze Slayer)";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Inferno_Demonlord";
    protected override List<TaskStep> Steps => InfernoDemonlordGuide.Steps(4);
}
public class T3InfernoDemonlordTask : IndividualSlayerTask
{
    protected override List<TaskRequirement> Requirements => SlayerRequirements.ForTier("blaze", 3);
    protected override string SlayerName => "T3 Inferno Demonlord";
    protected override HashSet<string> LocationNames => ["Stronghold", "Smoldering Tomb", "The Bastion"];
    public override string Description => "T3 Inferno Demonlord (Blaze Slayer)";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Inferno_Demonlord";
    protected override List<TaskStep> Steps => InfernoDemonlordGuide.Steps(3);
}

/// <summary>
/// Shared step-by-step for both Inferno Demonlord tiers (Blaze Slayer). Facts verified on the
/// community wiki (2026-09): the quest is started via Maddox/a Maddox Batphone like every other
/// slayer (not a special Crimson Isle NPC); regular Blazes for the required Combat XP are ground
/// in the Smoldering Tomb specifically ("meant to be used to obtain Combat XP for Blaze Slayer" -
/// recommended Combat level 30); the boss then spawns there once the XP bar is full.
/// </summary>
internal static class InfernoDemonlordGuide
{
    public static List<TaskStep> Steps(int tier)
    {
        var steps = new List<TaskStep>();
        void Add(string text, string onClick = null) => steps.Add(new TaskStep { Number = steps.Count + 1, Text = text, OnClick = onClick });

        Add("Start the quest at Maddox in the Hub Tavern, or use a Maddox Batphone after unlocking it at Wolf Slayer III.",
            "https://hypixelskyblock.minecraft.wiki/w/Maddox_Batphone");
        Add("Type /warp isle to get close.", "/warp isle");
        Add($"Talk to Maddox (or use your Batphone) and start a Blaze Slayer quest at Tier {tier}.",
            "https://hypixelskyblock.minecraft.wiki/w/Maddox_the_Slayer");
        Add("Go to the Smoldering Tomb and kill regular Blazes there - that's the recommended spot for Blaze Slayer Combat XP.",
            "https://hypixelskyblock.minecraft.wiki/w/Smoldering_Tomb");
        Add("Bring paired Blaze Slayer daggers and switch their attunement to match the boss and demons. High health and True Defense help against true damage; Opal Gemstones grant True Defense.");
        Add("Once you've killed enough Blazes, the Inferno Demonlord boss spawns - kill it to finish the quest.",
            "https://hypixelskyblock.minecraft.wiki/w/Inferno_Demonlord");
        Add("Sell Derelict Ashe, Blaze Rods, and any rare shard/dye drops on the Bazaar or Auction House.");
        Add("Check /cofl task again to see your real coins/hour.");
        return steps;
    }
}

// ── Spider Slayer ──
// Bare island name "Spider's Den" deliberately excluded from LocationNames below - see the
// Inferno Demonlord comment above. "The Spider's Den" (with the article) is a distinct, specific
// zone string, not the island key, so it stays.
public class T5TarantulaTask : IndividualSlayerTask
{
    protected override List<TaskRequirement> Requirements => SlayerRequirements.ForTier("spider", 5);
    protected override string SlayerName => "T5 Tarantula";
    protected override HashSet<string> LocationNames => ["The Spider's Den", "Arachne's Sanctuary", "Spider Mound"];
    public override string Description => "T5 Tarantula Broodfather";
}
public class T4TarantulaTask : IndividualSlayerTask
{
    protected override List<TaskRequirement> Requirements => SlayerRequirements.ForTier("spider", 4);
    protected override string SlayerName => "T4 Tarantula";
    protected override HashSet<string> LocationNames => ["The Spider's Den", "Arachne's Sanctuary", "Spider Mound"];
    public override string Description => "T4 Tarantula Broodfather";
}

// ── Crimson Isle bosses ──
public class AshfangTask : BaseKillTask
{
    protected override string MethodName => "Ashfang";
    protected override string Category => "Combat";
    protected override string Where => "Ruins of Ashfang";
    // The replay logs Ashfang's matching loot under the island name, not the ruins.
    protected override HashSet<string> Locations => ["Crimson Isle"];
    protected override HashSet<string> DetectionItems => ["LUMINO_FIBER"];
    protected override bool Fallback => true;
    protected override Dictionary<string, HashSet<string>> ZoneExcludedItems => CrimsonLava.Veto(Locations);
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items)
        // Faction quests also award Lumino Fiber. Mixed miniboss routes do not establish an Ashfang farming rate.
        => (items.GetValueOrDefault("BLAZE_ROD") < 20 && items.GetValueOrDefault("ENCHANTED_BLAZE_POWDER") <= 0)
            || items.GetValueOrDefault("HALLOWED_SKULL") > 0 || items.GetValueOrDefault("SPELL_POWDER") > 0
            || items.GetValueOrDefault("LEATHER_CLOTH") > 0 || items.GetValueOrDefault("COMPACT_OOZE") > 0
            || items.GetValueOrDefault("DERELICT_ASHE") > 0;

    // 8 kills/h: https://hypixel.net/threads/guide-10m-h-ashfang-farming-slightly-effort.4926707/
    protected override double ActionsPerHour => 8;
    // Per kill: 1 fiber, 50 essence, 20 + 10 * 70% + 5 * 50% rods and two 50% powder rolls.
    // https://hypixelskyblock.minecraft.wiki/w/Ashfang#Drops
    protected override List<MethodDrop> FormulaDrops =>
        [new("LUMINO_FIBER", 8), new("ESSENCE_CRIMSON", 400), new("BLAZE_ROD", 236), new("ENCHANTED_BLAZE_POWDER", 8)];
    protected override HashSet<string> RareDrops => ["MAGMA_URCHIN", "FIRE_VEIL_WAND"];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Ashfang";
    protected override string HowTo =>
        "Use /warp isle and go to the Ruins of Ashfang. Ashfang has 50 million health, so bring strong armor and a fast weapon; his Scorched Barrier burns 40% of your max health a second inside the flame ring once the fight starts. "
        + "Only Blazing Souls hurt him: kill his summoned Blazes and punch their Blazing Souls toward the boss. "
        + "Use melee for Acolytes, ranged or magic damage for Underlings, and lure Followers into Gravity Orbs. "
        + "Land a Blazing Soul on Ashfang to qualify for loot. The boss respawns two minutes after defeat. Sell Lumino Fiber, Blaze Rods, Enchanted Blaze Powder and Crimson Essence on the Bazaar.";
}
/// <summary>
/// Barbarian Duke X on the Crimson Isle. A MethodTask (not an IndividualSlayerTask, which has no detection
/// signature and so was never offered to the TaskClassifier): its shard periods at The Dukedom used to land
/// in the hidden "Crimson Isle Mobs" fallback or stay unclassified.
/// </summary>
public class BarbarianDukeXTask : MethodTask
{
    protected override string MethodName => "Barbarian Duke X";
    protected override HashSet<string> Locations => ["The Dukedom"];
    protected override HashSet<string> DetectionItems => ["SHARD_BARBARIAN_DUKE_X", "LEATHER_CLOTH", "FLAMING_FIST"];
    // Magma Urchin is shared with four other Crimson Isle minibosses; it cannot establish a Duke kill.
    protected override HashSet<string> EvidenceItems => ["MAGMA_URCHIN"];
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_BARBARIAN_DUKE_X", 20)];
    protected override string Category => "Combat";
    protected override string ActionUnit => "kills";
    protected override string Where => "The Dukedom";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Barbarian_Duke_X";
    protected override string HowTo => "Go to The Dukedom on the Crimson Isle and charm Barbarian Duke X or capture it with a Black Hole for its shard. Regular kills award Leather Cloth and other boss loot.";
    public override string Description => "Barbarian Duke X on Crimson Isle";
}

// ── Enderman Slayer ──
// Bare island name "The End" deliberately excluded from Locations below - see the Inferno
// Demonlord comment above.
public class T4VoidgloomsTask : MethodTask
{
    // the boss's RNG meter drops
    protected override HashSet<string> RareDrops => DeclaredLoot.Slayer("Voidgloom Seraph");
    // The recommended Atomsplit Katana unlocks at Enderman Slayer VI.
    protected override List<TaskRequirement> Requirements =>
        [.. SlayerRequirements.ForTier("enderman", 4), TaskRequirement.SlayerLevel("enderman", 6, hard: false)];
    protected override LateRewardSpec LateReward => SlayerBossDrops.NullSphere;
    protected override string MethodName => "T4 Voidglooms";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Voidgloom_Seraph";
    protected override HashSet<string> EvidenceItems => ["SUMMONING_EYE"];
    protected override HashSet<string> Locations => ["Dragon's Nest", "Void Sepulture", "Zealot Bruiser Hideout"];
    // production (2026-10): 72% of the fight time is in the Void Sepulture
    protected override string Where => "Void Sepulture";
    protected override HashSet<string> DetectionItems => ["NULL_SPHERE", .. BossDrops];
    // Zealots (and Bruisers) farmed at the Hideout drop Summoning Eyes too (production 2026-10-03: 211
    // periods there were Voidgloom fights misread as Zealots (FD)), so only boss-only drops prove the
    // slayer fight in that zone.
    protected override Dictionary<string, HashSet<string>> ZoneDetectionItems =>
        new() { ["Zealot Bruiser Hideout"] = ["NULL_SPHERE", .. BossDrops] };

    /// <summary>
    /// Voidgloom Seraph drops that only the boss gives (production 2026-10-20: all of them only in The End,
    /// ~120 periods with them went to Zealots (FD), e.g. a 150M Judgement Core next to 94 Ender Pearls at
    /// the Hideout). RAW_SOULFLOW is left out: it mostly comes from minions.
    /// </summary>
    internal static readonly string[] BossDrops =
    [
        "JUDGEMENT_CORE", "NULL_ATOM", "TRANSMISSION_TUNER", "POCKET_ESPRESSO_MACHINE", "HANDY_BLOOD_CHALICE",
        "SINFUL_DICE", "EXCEEDINGLY_RARE_ENDER_ARTIFACT_UPGRADER", "ETHERWARP_MERGER"
    ];
    // Reseeded 2026-12-08 from the live community median (2,549 Null Sphere/h over 169 h, the seed was 15): since 0.27.3
    // (2026-11-17) Magic Find acts like Fortune on 100% drops, so a boss gives many Null Spheres.
    protected override List<MethodDrop> FormulaDrops => [new("NULL_SPHERE", 2_500), new("SUMMONING_EYE", 2)];
    protected override string Category => "Slayer";
    protected override string HowTo => "Go to The End and spawn T4 Voidgloom Seraphs, most often in the Void Sepulture; the Zealot Bruiser Hideout and Dragon's Nest work too. Break the hitshield with repeated hits. The Atomsplit Katana (Enderman Slayer VI) gives bonus damage against Endermen.";
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance from slayer bosses", EstimatedMultiplier = 1.2 },
        new() { Name = "Ender Slayer", Description = "Increased damage against Endermen", EstimatedMultiplier = 1.3 }
    ];
}
// ── New slayer tasks (2026-09 production log analysis) - these use MethodTask (not
// IndividualSlayerTask) since they need DetectionItems for TaskClassifier, same as T4Voidglooms* above. ──

/// <summary>
/// Revenant Horror, the Zombie Slayer boss - started at Maddox, spawned by killing Crypt Ghouls
/// [Lv30] and Golden Ghouls [Lv60] in the Hub Crypts below the Graveyard. Tier gates by Combat
/// level. Revenant Flesh is the guaranteed drop.
/// </summary>
public class RevenantSlayerTask : MethodTask
{
    // the boss's RNG meter drops
    protected override HashSet<string> RareDrops => DeclaredLoot.Slayer("Revenant Horror");
    protected override string MethodName => "Revenant Slayer";
    protected override HashSet<string> Locations => ["Crypts", "Graveyard"];
    protected override HashSet<string> DetectionItems =>
        ["REVENANT_FLESH", "FOUL_FLESH", "REVENANT_CATALYST", "UNDEAD_CATALYST", "WARDEN_HEART",
            // the Revenant Sycophant miniboss spawns while a Revenant Horror III+ quest is active (wiki)
            "SHARD_SYCOPHANT"];
    protected override HashSet<string> EvidenceItems => ["ROTTEN_FLESH", "REVENANT_VISCERA"];
    // Production medians (2026-09) per 10-min period * 6: REVENANT_FLESH 126, ROTTEN_FLESH 43.
    protected override List<MethodDrop> FormulaDrops => [new("REVENANT_FLESH", 756), new("ROTTEN_FLESH", 258)];
    protected override string Category => "Slayer";
    // Golden Ghoul (a mob you kill along the way, sharing this zone) also drops Gold Ingots and
    // would otherwise tie on matched item count with no priced tie-break in tests - Revenant Flesh
    // is the actual slayer quest reward and should win.
    protected override int Priority => 1;
    protected override string HowTo =>
        "Talk to Maddox at the Hub Tavern (or use an unlocked Maddox Batphone), start a Zombie Slayer quest, then kill Crypt Ghouls and Golden Ghouls "
        + "in the Hub Crypts (below the Graveyard) until the Revenant Horror boss spawns. Kill it for "
        + "guaranteed Revenant Flesh.";
    // no RequiredItems: no specific weapon is verified for this slayer, a generic one would mislead
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance from slayer bosses", EstimatedMultiplier = 1.2 },
        new() { Name = "Combat Level", Description = "Higher combat level unlocks higher slayer tiers", EstimatedMultiplier = 1.1 }
    ];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Revenant_Horror";
}

/// <summary>
/// Sven Packmaster, the Wolf Slayer boss - farmed in the Howling Cave complex in The Park (behind
/// the Dark Thicket). Wolf Tooth is the guaranteed drop. The boss is immune to ability and ranged
/// damage (melee only) and deals true damage.
/// </summary>
public class SvenSlayerTask : MethodTask
{
    // the boss's RNG meter drops
    protected override HashSet<string> RareDrops => DeclaredLoot.Slayer("Sven Packmaster");
    protected override List<TaskRequirement> Requirements => SlayerRequirements.Unlock("wolf");
    protected override string MethodName => "Sven Slayer";
    // The Hub Ruins are left out (audit batch 4, item 6): their wolves serve low tier quests (a few teeth with Bone), which
    // diluted the Park T4/T5 rate. Such periods go to the Hub tasks now.
    protected override HashSet<string> Locations => ["Howling Cave", "Soul Cave", "Spirit Cave", "Restless Cave"];
    protected override HashSet<string> DetectionItems => ["WOLF_TOOTH", "HAMSTER_WHEEL", "RED_CLAW_EGG", "FURBALL", "OVERFLUX_CAPACITOR"];
    // Production medians (2026-09) per 10-min period * 6: HAMSTER_WHEEL 12. WOLF_TOOTH reseeded 2026-12-08 from the live
    // community median (5,321/h over 79 h, the seed was 1,542): since 0.27.3 (2026-11-17) Magic Find acts like Fortune on
    // 100% drops.
    protected override List<MethodDrop> FormulaDrops => [new("WOLF_TOOTH", 5_300), new("HAMSTER_WHEEL", 72)];
    protected override string Category => "Slayer";
    protected override string HowTo =>
        "Talk to Maddox at the Hub Tavern (or use an unlocked Maddox Batphone), start a Wolf Slayer quest, then kill wolves in the Soul Cave, "
        + "Spirit Cave and Howling Cave complex (behind the Dark Thicket in The Park) until Sven Packmaster spawns. T5 Packmaster wolves also "
        + "spawn in the Restless Cave in Moonglade Marsh (reached through cracked walls near Murkwater Loch). He is immune to ability "
        + "and ranged damage (melee only) and deals true damage - bring high health/defense gear.";
    // no RequiredItems: no specific weapon is verified for this slayer, a generic one would mislead
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance from slayer bosses", EstimatedMultiplier = 1.2 },
        new() { Name = "Combat Level", Description = "Higher combat level unlocks higher slayer tiers", EstimatedMultiplier = 1.1 }
    ];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Sven_Packmaster";

    /// <summary>Share of the rate Wolf Tooth must carry for <see cref="WolfToothPriceRisk"/> to warn.</summary>
    internal const double PriceRiskShare = 0.5;

    protected override IEnumerable<TaskBreakdownLine> BreakdownLinesFor(TaskEstimate estimate, MayorSnapshot mayor)
        => [WolfToothPriceRisk(estimate)];

    /// <summary>
    /// Audit batch 4 (2026-12-08): Wolf Tooth carries about 80% of the rate and its price rose about 4.5x after 0.27.3
    /// (monthly means Oct 513, Nov 901, Dec 1,872). The 7-day median (<see cref="BazaarWeeklyMedians"/>) damps spikes of a few
    /// days, not a level that has held for three weeks, so the rate follows it and this line says so. Null below
    /// <see cref="PriceRiskShare"/>.
    /// </summary>
    internal static TaskBreakdownLine WolfToothPriceRisk(TaskEstimate estimate)
    {
        var tooth = estimate?.Drops?.FirstOrDefault(d => d.ItemTag == "WOLF_TOOTH" && d.ContributionPerHour > 0);
        if (tooth == null || estimate.CoinsPerHour <= 0)
            return null;
        var share = tooth.ContributionPerHour / estimate.CoinsPerHour;
        if (share < PriceRiskShare)
            return null;
        return new TaskBreakdownLine
        {
            Key = "price_risk", Label = "Price risk", CoinsPerHour = tooth.ContributionPerHour, Items = ["WOLF_TOOTH"],
            Note = $"Wolf Tooth is {Math.Round(share * 100):0}% of the rate. Its price rose about 4.5x after the 0.27.3 Magic Find update "
                + "(October average 513 coins), so the rate drops with it if the price falls back"
        };
    }
}

/// <summary>
/// Tarantula Broodfather (Spider Slayer boss), farmed on the Crimson Isle: Flaming Spiders [Lv80]
/// in the Burning Desert are killed to spawn the boss quickly (they also drop Burning Eye, 20%
/// chance); the boss itself drops Tarantula Web. Distinct from the Spider's Den variant
/// (T4/T5TarantulaTask above), which is fought in the original Spider's Den location instead.
/// </summary>
public class TarantulaSlayerCrimsonIsleTask : MethodTask
{
    // the boss's RNG meter drops
    protected override HashSet<string> RareDrops => DeclaredLoot.Slayer("Tarantula Broodfather");
    protected override List<TaskRequirement> Requirements => SlayerRequirements.Unlock("spider");
    protected override LateRewardSpec LateReward => SlayerBossDrops.TarantulaWeb;
    protected override string MethodName => "Tarantula Slayer (Crimson Isle)";
    protected override HashSet<string> Locations => ["Burning Desert", "Dragontail", "Crimson Isle"];
    protected override HashSet<string> DetectionItems => ["TARANTULA_WEB", "TOXIC_ARROW_POISON", "SPIDER_CATALYST", "SHARD_PRIMORDIAL"];
    protected override HashSet<string> EvidenceItems => ["BURNING_EYE", "TARANTULA_SILK"];
    // Production medians (2026-09) per 10-min period * 6: BURNING_EYE 4. TARANTULA_WEB reseeded 2026-12-08 from the live
    // community median (6,446/h over 69 h, the seed was 426): since 0.27.3 (2026-11-17) Magic Find acts like Fortune on
    // 100% drops.
    protected override List<MethodDrop> FormulaDrops => [new("TARANTULA_WEB", 6_400), new("BURNING_EYE", 24)];
    protected override string Category => "Slayer";
    protected override string HowTo =>
        "Talk to Maddox at the Hub Tavern (or use an unlocked Maddox Batphone), start a Spider Slayer quest, then kill Flaming Spiders [Lv80] in the "
        + "Burning Desert or around Dragontail on the Crimson Isle to spawn Tarantula Broodfather quickly (they also drop "
        + "Burning Eye, 20% chance). Kill the boss for Tarantula Web.";
    // no RequiredItems: no specific weapon is verified for this slayer, a generic one would mislead
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance from slayer bosses", EstimatedMultiplier = 1.2 },
        new() { Name = "Combat Level", Description = "Higher combat level unlocks higher slayer tiers", EstimatedMultiplier = 1.1 }
    ];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Tarantula_Broodfather";
}

/// <summary>
/// Tarantula Broodfather (Spider Slayer boss) fought in the Spider's Den, where Arachne's Burrow and
/// Arachne's Sanctuary are the usual spots (production 2026-10-03: 473 of these periods were
/// attributed to Voracious Spider). The boss drops Tarantula Web (the Voracious Spider mob does not), so a
/// web period is this task's, see <see cref="VoraciousSpiderTask"/>. Crimson Isle variant: <see cref="TarantulaSlayerCrimsonIsleTask"/>.
/// </summary>
public class TarantulaSlayerTask : MethodTask
{
    // the boss's RNG meter drops
    protected override HashSet<string> RareDrops => DeclaredLoot.Slayer("Tarantula Broodfather");
    protected override List<TaskRequirement> Requirements => SlayerRequirements.Unlock("spider");
    protected override LateRewardSpec LateReward => SlayerBossDrops.TarantulaWeb;
    protected override string MethodName => "Tarantula Slayer";
    protected override HashSet<string> Locations => ["Arachne's Burrow", "Arachne's Sanctuary", "Spider's Den", "Spider Mound"];
    protected override HashSet<string> DetectionItems => ["TARANTULA_WEB", "TOXIC_ARROW_POISON", "SPIDER_CATALYST", "SHARD_PRIMORDIAL"];
    protected override HashSet<string> EvidenceItems => ["TARANTULA_SILK"];
    // Production medians (2026-10-02/03) per hour: TOXIC_ARROW_POISON 750, TARANTULA_SILK 12. TARANTULA_WEB reseeded
    // 2026-12-08 from the live community median (6,626/h over 64 h, the seed was 2,700): since 0.27.3 (2026-11-17) Magic
    // Find acts like Fortune on 100% drops.
    protected override List<MethodDrop> FormulaDrops => [new("TARANTULA_WEB", 6_600), new("TOXIC_ARROW_POISON", 750), new("TARANTULA_SILK", 12)];
    protected override string Category => "Slayer";
    protected override string HowTo =>
        "Talk to Maddox at the Hub Tavern (or use an unlocked Maddox Batphone), start a Spider Slayer quest, then kill spiders in the Spider's Den "
        + "(Arachne's Burrow or Arachne's Sanctuary) to spawn Tarantula Broodfather. Kill the boss for Tarantula Web.";
    // no RequiredItems: no specific weapon is verified for this slayer, a generic one would mislead
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance from slayer bosses", EstimatedMultiplier = 1.2 },
        new() { Name = "Combat Level", Description = "Higher combat level unlocks higher slayer tiers", EstimatedMultiplier = 1.1 }
    ];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Tarantula_Broodfather";
}

public class T4VoidgloomsFdTask : MethodTask
{
    // the boss's RNG meter drops
    protected override HashSet<string> RareDrops => DeclaredLoot.Slayer("Voidgloom Seraph");
    // The recommended Atomsplit Katana unlocks at Enderman Slayer VI.
    protected override List<TaskRequirement> Requirements =>
        [.. SlayerRequirements.ForTier("enderman", 4), TaskRequirement.SlayerLevel("enderman", 6, hard: false)];
    protected override LateRewardSpec LateReward => SlayerBossDrops.NullSphere;
    protected override string MethodName => "T4 Voidglooms (FD)";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Voidgloom_Seraph";
    protected override HashSet<string> EvidenceItems => ["SUMMONING_EYE"];
    protected override HashSet<string> Locations => ["Dragon's Nest", "Void Sepulture"];
    protected override HashSet<string> DetectionItems => ["NULL_SPHERE", .. T4VoidgloomsTask.BossDrops];
    protected override List<MethodDrop> FormulaDrops => [new("NULL_SPHERE", 20), new("SUMMONING_EYE", 3)];
    protected override string Category => "Slayer";
    protected override string HowTo => "Start a Tier IV Enderman Slayer quest at Maddox, then kill Endermen in the Void Sepulture or Dragon's Nest to spawn the boss. Wear Final Destination armor for survival. An Atomsplit Katana (Enderman Slayer VI) gives bonus damage against Endermen. Break the hitshield, touch thrown beacons within 5 seconds and look at floating heads to clear them.";
    protected override List<RequiredItem> RequiredItems => [
        new() { ItemTag = "FINAL_DESTINATION_HELMET", Name = "Final Destination Helmet", Reason = "Wear the full Final Destination set" },
        new() { ItemTag = "FINAL_DESTINATION_CHESTPLATE", Name = "Final Destination Chestplate", Reason = "Wear the full Final Destination set" },
        new() { ItemTag = "FINAL_DESTINATION_LEGGINGS", Name = "Final Destination Leggings", Reason = "Wear the full Final Destination set" },
        new() { ItemTag = "FINAL_DESTINATION_BOOTS", Name = "Final Destination Boots", Reason = "Wear the full Final Destination set" }
    ];
    protected override List<DropEffect> Effects => [
        new() { Name = "Magic Find", Description = "Increases rare drop chance from slayer bosses", EstimatedMultiplier = 1.2 },
        new() { Name = "Ender Slayer", Description = "Increased damage against Endermen", EstimatedMultiplier = 1.3 }
    ];
}
