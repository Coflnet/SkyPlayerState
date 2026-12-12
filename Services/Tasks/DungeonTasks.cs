using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

// ── Base class for dungeon tasks ──
public abstract class BaseDungeonTask : MethodTask
{
    /// <summary>
    /// Catacombs level needed per floor. Source: https://hypixelskyblock.minecraft.wiki/w/The_Catacombs
    /// (Normal Mode F1..F7 = 1, 3, 5, 9, 14, 19, 24; Master Mode M1..M7 = 24, 26, 28, 30, 32, 34, 36).
    /// </summary>
    private static readonly int[] NormalLevels = [1, 3, 5, 9, 14, 19, 24];
    private static readonly int[] MasterLevels = [24, 26, 28, 30, 32, 34, 36];
    /// <summary>Highest floor number; clearing normal F7 is what opens Master Mode.</summary>
    private const int LastFloor = 7;

    /// <summary>
    /// The floor this task covers, read from its "The Catacombs (F3)" / "(M7)" zone so every floor task,
    /// hand written or derived from <see cref="BaseCatacombsFloorTask"/>, gets its requirements from one place.
    /// Null for a dungeon task that is not one specific floor.
    /// </summary>
    private (bool Master, int Floor)? FloorOfTask
    {
        get
        {
            foreach (var location in Locations)
            {
                var match = System.Text.RegularExpressions.Regex.Match(location, @"^The Catacombs \(([FM])([1-7])\)$");
                if (match.Success)
                    return (match.Groups[1].Value == "M", int.Parse(match.Groups[2].Value));
            }
            return null;
        }
    }

    /// <summary>Catacombs level required for a floor, for tests and callers that need the table.</summary>
    public static int RequiredLevelOf(bool master, int floor) => (master ? MasterLevels : NormalLevels)[floor - 1];

    /// <summary>
    /// Entering a dungeon needs Combat 15 (the Dungeoneering menu entry says so), the floor's Catacombs level,
    /// and the previous floor cleared: the wiki says beating a floor unlocks the one after it, Master Mode opens
    /// with Floor 7 cleared. The wiki is not explicit that M(n) needs M(n-1) cleared; the owner states dungeon
    /// floors unlock incrementally, so that is applied to Master Mode as well.
    /// Floor 1 requires Catacombs I; new players gain their first Catacombs XP in the Entrance.
    /// </summary>
    protected override List<TaskRequirement> Requirements
    {
        get
        {
            if (FloorOfTask == null)
                return [];
            var (master, floor) = FloorOfTask.Value;
            var requirements = new List<TaskRequirement> { TaskRequirement.Skill("combat", 15) };
            requirements.Add(TaskRequirement.CatacombsLevel(RequiredLevelOf(master, floor)));
            if (floor > 1)
                requirements.Add(TaskRequirement.DungeonFloor(master, floor - 1));
            else if (master)
                requirements.Add(TaskRequirement.DungeonFloor(false, LastFloor));
            return requirements;
        }
    }

    protected override string Category => "Dungeon";
    protected override string ActionUnit => "runs";
    // A Catacombs floor zone ("The Catacombs (F6)", "(M7)", ...) is a dedicated dungeon instance -
    // it can only ever mean that one floor, so a handful of reward-chest items (SUPERBOOM_TNT,
    // ENCHANTED_BONE, ...) is already unambiguous evidence, unlike a shared open-world zone where 5
    // generic items are needed to rule out incidental activity. See TaskPlausibility/TaskClassifier
    // regression for "The Catacombs (F6)" with only 2 items still classifying to F6.
    protected override int MinLocationOnlyItems => 1;
    // Chest cost / run counter are supporting evidence for the floor (a period holding only
    // "-6000000x DUNGEON_CHEST_COST" is that floor, and its cost must not lose to e.g. a /bz
    // purchase bucket) but are not mandatory - see MethodTask.EvidenceItems.
    protected override HashSet<string> EvidenceItems => [PseudoItems.DUNGEON_CHEST_COST, PseudoItems.DUNGEON_RUN];
    // rerolling the end chest with a Kismet Feather, opening a second chest with a Dungeon Chest Key and skipping a puzzle
    // with an Architect's First Draft are the player's choice on any floor: a consumed one is a real cost of the run, but
    // has no formula rate (production: -27 keys on M5, -41 drafts)
    // DUNGEON_PAID_CHEST counts the chests opened for coins (worth nothing itself), kept like a consumed item so the
    // aggregates hold it for PaidChestsPerHour
    protected override HashSet<string> ObservedCostItems =>
        ["KISMET_FEATHER", "DUNGEON_CHEST_KEY", "ARCHITECT_FIRST_DRAFT", PseudoItems.DUNGEON_PAID_CHEST];
    protected override string RunCounterTag => PseudoItems.DUNGEON_RUN;
    protected override string PaidChestCounterTag => PseudoItems.DUNGEON_PAID_CHEST;
    /// <summary>Runs per hour, net per run and the "open only profitable chests" estimate, see <see cref="DungeonRunLines"/>.</summary>
    protected override IEnumerable<TaskBreakdownLine> BreakdownLinesFor(TaskEstimate estimate, MayorSnapshot mayor)
        => DungeonRunLines.For(estimate, Services.DungeonRewardChestParser.TopChestBaseCost(FloorLabel));
    // the floor's chest loot (RNG meter list): the rare pool may only hold what the floor's chests give
    // plus the Dungeon Chest Key, which Dungeon Secrets drop (0.6%) from Floor IV on (wiki Dungeon_Chest_Key): gained
    // there it is loot, not a supply; bought in the same period it still is one (TaskPeriodFolder.IsBoughtInput)
    protected override HashSet<string> RareDrops => FloorOfTask is { Floor: >= 4 }
        ? [.. DeclaredLoot.CatacombsFloor(FloorLabel), "DUNGEON_CHEST_KEY"]
        : DeclaredLoot.CatacombsFloor(FloorLabel);
    private string FloorLabel => FloorOfTask is { } f ? (f.Master ? "M" : "F") + f.Floor : null;
    protected override List<DropEffect> Effects =>
    [
        new() { Name = "Dungeon Class Level", Description = "Higher class level increases damage and survivability", EstimatedMultiplier = 1.2 },
        new() { Name = "Catacombs Level", Description = "Higher Catacombs level improves dungeon item stats", EstimatedMultiplier = 1.3 },
        new() { Name = "Kismet Feather", Description = "Rerolls dungeon chest drops for better loot", EstimatedMultiplier = 1.5 }
    ];
}

/// <summary>
/// Shared metadata/step-building for the individual Catacombs floor tasks (F1-F7 Normal Mode,
/// M1-M3 Master Mode - M4-M7 stay their own hand-written classes below, unchanged, since they
/// predate this base). Keeps every concrete floor class down to a handful of property overrides
/// (floor numeral, boss, level requirement, FormulaDrops) while every task still carries accurate,
/// floor-specific HowTo/Steps text - see <see cref="DungeonRewardAttribution"/> for how a reward
/// chest claimed later in the Dungeon Hub gets folded back into the run's floor period, and
/// <see cref="Services.DungeonRewardListener"/> for the chest-opening coin cost these steps mention.
/// <para>
/// Catacombs level requirements verified 2026-09 against
/// https://hypixelskyblock.minecraft.wiki/w/Catacombs: Normal Mode column F1..F7 = 1, 3, 5, 9, 14,
/// 19, 24; Master Mode column (= M1..M7's own requirement) = 24, 26, 28, 30, 32, 34, 36. Boss names
/// verified on the same page and cross-checked against the per-floor pages (e.g.
/// https://hypixelskyblock.minecraft.wiki/w/The_Catacombs_-_Floor_I, which also confirmed the page
/// covers both the Normal and Master Mode variant of that floor number, so M1-M3 share the F1-F3
/// WikiUrl - all seven Floor_I..Floor_VII pages return HTTP 200).
/// </para>
/// </summary>
public abstract class BaseCatacombsFloorTask : BaseDungeonTask
{
    /// <summary>Roman-numeral floor number this task covers (I-VII) - shared between e.g. F3 and M3.</summary>
    protected abstract string FloorNumeral { get; }
    /// <summary>True for the M1-M3 Master Mode variant of this floor.</summary>
    protected abstract bool IsMaster { get; }
    protected abstract string BossName { get; }
    protected abstract int RequiredCatacombsLevel { get; }

    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/The_Catacombs_-_Floor_" + FloorNumeral;
    private string ModeLabel => IsMaster ? "Master Mode " : "";

    protected override string HowTo =>
        $"Queue for {ModeLabel}Floor {FloorNumeral} in the Dungeon Hub. Requires Catacombs level {RequiredCatacombsLevel}+. "
        + $"Boss fight is {BossName}. Choose a reward chest after the boss, or claim it later at Croesus in the Dungeon "
        + "Hub; opening costs coins, which are subtracted from your profit.";

    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Type /warp dungeon_hub to get close.", OnClick = "/warp dungeon_hub" },
        new() { Number = 2, Text = $"Queue for {ModeLabel}Floor {FloorNumeral} (needs Catacombs level {RequiredCatacombsLevel}+), with a good party of 5.", OnClick = WhereWikiUrl },
        new() { Number = 3, Text = $"Clear the dungeon and fight the boss, {BossName}." },
        new() { Number = 4, Text = "Choose one reward chest per run (a Dungeon Chest Key allows a second), or claim it later at Croesus in the Dungeon Hub. Paid chests cost coins, which are subtracted from your profit.", OnClick = WikiUrl },
        new() { Number = 5, Text = $"You're doing it right when you start collecting: {TaskItemNames.ReadableList(FormulaDrops.Select(d => d.ItemTag))}." },
        new() { Number = 6, Text = "Sell the essence on the Bazaar/Auction House." },
        new() { Number = 7, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}

// ── Normal Mode floors (F1-F7) ──
// FormulaDrops seeded from the per-floor essence loot tables verified on the Floor_I/Floor_IV/
// Floor_VII wiki pages (2026-09) times a conservative, floor-appropriate runs/hour (fast early
// floors clear in a few minutes; F7 needs a full boss gauntlet) - kept well below the existing
// M4-M7 rates (300-600/h) since normal-mode chests give noticeably less essence per run than
// Master Mode ones. ESSENCE_UNDEAD for F1-F4, ESSENCE_WITHER for F5-F7 and every Master floor,
// matching what those floors' reward chests actually contain.
public class F1Task : BaseCatacombsFloorTask
{
    protected override string MethodName => "F1";
    protected override HashSet<string> Locations => ["The Catacombs (F1)"];
    protected override string FloorNumeral => "I";
    protected override bool IsMaster => false;
    protected override string BossName => "Bonzo";
    protected override int RequiredCatacombsLevel => 1;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_UNDEAD", 80)];
}
public class F2Task : BaseCatacombsFloorTask
{
    protected override string MethodName => "F2";
    protected override HashSet<string> Locations => ["The Catacombs (F2)"];
    protected override string FloorNumeral => "II";
    protected override bool IsMaster => false;
    protected override string BossName => "Scarf";
    protected override int RequiredCatacombsLevel => 3;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_UNDEAD", 100)];
}
public class F3Task : BaseCatacombsFloorTask
{
    protected override string MethodName => "F3";
    protected override HashSet<string> Locations => ["The Catacombs (F3)"];
    protected override string FloorNumeral => "III";
    protected override bool IsMaster => false;
    protected override string BossName => "The Professor";
    protected override int RequiredCatacombsLevel => 5;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_UNDEAD", 120)];
}
public class F4Task : BaseCatacombsFloorTask
{
    protected override string MethodName => "F4";
    protected override HashSet<string> Locations => ["The Catacombs (F4)"];
    protected override string FloorNumeral => "IV";
    protected override bool IsMaster => false;
    protected override string BossName => "Thorn";
    protected override int RequiredCatacombsLevel => 9;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_UNDEAD", 150)];
}
public class F5Task : BaseCatacombsFloorTask
{
    protected override string MethodName => "F5";
    protected override HashSet<string> Locations => ["The Catacombs (F5)"];
    protected override string FloorNumeral => "V";
    protected override bool IsMaster => false;
    protected override string BossName => "Livid";
    protected override int RequiredCatacombsLevel => 14;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_WITHER", 170)];
}
public class F6Task : BaseCatacombsFloorTask
{
    protected override string MethodName => "F6";
    protected override HashSet<string> Locations => ["The Catacombs (F6)"];
    protected override string FloorNumeral => "VI";
    protected override bool IsMaster => false;
    protected override string BossName => "Sadan";
    protected override int RequiredCatacombsLevel => 19;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_WITHER", 190)];
}
public class F7Task : BaseCatacombsFloorTask
{
    protected override string MethodName => "F7";
    protected override HashSet<string> Locations => ["The Catacombs (F7)"];
    protected override string FloorNumeral => "VII";
    protected override bool IsMaster => false;
    protected override string BossName => "Maxor, Storm, Goldor and Necron";
    protected override int RequiredCatacombsLevel => 24;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_WITHER", 210)];
}

// ── Master Mode floors I-III (M1-M3) ──
// M4-M7 already existed before this change (see below) at 300/400/500/600 ESSENCE_WITHER/h; M1-M3
// lead into that same progression from below (230/260/280) rather than restarting it, since M1 is
// less demanding than M4 (fewer required secrets/phases) despite sharing the Catacombs level 24
// entry requirement with F7.
public class M1Task : BaseCatacombsFloorTask
{
    protected override string MethodName => "M1";
    protected override HashSet<string> Locations => ["The Catacombs (M1)"];
    protected override string FloorNumeral => "I";
    protected override bool IsMaster => true;
    protected override string BossName => "Master Bonzo";
    protected override int RequiredCatacombsLevel => 24;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_WITHER", 230)];
}
public class M2Task : BaseCatacombsFloorTask
{
    protected override string MethodName => "M2";
    protected override HashSet<string> Locations => ["The Catacombs (M2)"];
    protected override string FloorNumeral => "II";
    protected override bool IsMaster => true;
    protected override string BossName => "Master Scarf";
    protected override int RequiredCatacombsLevel => 26;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_WITHER", 260)];
}
public class M3Task : BaseCatacombsFloorTask
{
    protected override string MethodName => "M3";
    protected override HashSet<string> Locations => ["The Catacombs (M3)"];
    protected override string FloorNumeral => "III";
    protected override bool IsMaster => true;
    protected override string BossName => "Master Professor";
    protected override int RequiredCatacombsLevel => 28;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_WITHER", 280)];
}

public class M4Task : BaseDungeonTask
{
    protected override string MethodName => "M4";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/The_Catacombs_-_Floor_IV";
    // Bare "The Catacombs"/"Master Mode Catacombs Floor IV" deliberately removed: neither ever
    // occurs on the real scoreboard (verified against production logs), and the bare island-level
    // name matched EVERY floor's periods via SkyblockZones.Matches' island fallback, with the
    // alphabetical tie-break always picking M4 - see SkyblockZones.cs for the real per-floor zone
    // strings ("The Catacombs (M4)" etc.) this now matches instead.
    protected override HashSet<string> Locations => ["The Catacombs (M4)"];
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_WITHER", 300)];
    protected override string HowTo => "Queue for Master Mode Floor 4 in the Dungeon Hub (Catacombs level 30+, Master Floor 3 cleared). Boss fight is Master Thorn. Run with a party of 5 for efficient clears."
        + " Choose a reward chest after the boss, or claim it later at Croesus in the Dungeon Hub; opening costs coins, which are subtracted from your profit. Sell the Wither Essence on the Bazaar.";
    protected override List<RequiredItem> RequiredItems => [
        new() { ItemTag = "POWER_WITHER_CHESTPLATE", Reason = "Necron armor for archer/berserk damage; mages use Storm and tanks use Goldor" }
    ];
}
public class M5Task : BaseDungeonTask
{
    protected override string MethodName => "M5";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/The_Catacombs_-_Floor_V";
    protected override HashSet<string> Locations => ["The Catacombs (M5)"];
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_WITHER", 400)];
    protected override string HowTo => "Queue for Master Mode Floor 5 in the Dungeon Hub (Catacombs level 32+, Master Floor 4 cleared). Boss fight is Master Livid and his clones. Run with a party of 5."
        + " Choose a reward chest after the boss, or claim it later at Croesus in the Dungeon Hub; opening costs coins, which are subtracted from your profit. Sell the Wither Essence on the Bazaar.";
    protected override List<RequiredItem> RequiredItems => [
        new() { ItemTag = "POWER_WITHER_CHESTPLATE", Reason = "Necron armor for archer/berserk damage; mages use Storm and tanks use Goldor" }
    ];
}
public class M6Task : BaseDungeonTask
{
    protected override string MethodName => "M6";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/The_Catacombs_-_Floor_VI";
    protected override HashSet<string> Locations => ["The Catacombs (M6)"];
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_WITHER", 500)];
    protected override string HowTo => "Queue for Master Mode Floor 6 in the Dungeon Hub (Catacombs level 34+, Master Floor 5 cleared). Boss fight is Master Sadan with terracotta phases. Run with a party of 5."
        + " Choose a reward chest after the boss, or claim it later at Croesus in the Dungeon Hub; opening costs coins, which are subtracted from your profit. Sell the Wither Essence on the Bazaar.";
    protected override List<RequiredItem> RequiredItems => [
        new() { ItemTag = "POWER_WITHER_CHESTPLATE", Reason = "Necron armor for archer/berserk damage; mages use Storm and tanks use Goldor" },
        new() { ItemTag = "HYPERION", Reason = "Recommended mage weapon for efficient clears (standard from M4 up, not enforced by the game)" }
    ];
}
public class M7Task : BaseDungeonTask
{
    /// <summary>
    /// M7 runs per hour: a party finder M7 takes about 6 minutes plus about 2 minutes between runs, so 7 an hour.
    /// An inference from forum reports, not a measured value. FormulaDrops are per hour, so
    /// anything that is per run is multiplied by this.
    /// </summary>
    // Formula tier only: the measured pace is published per floor as TaskEstimate.RunsPerHour (DUNGEON_RUN per tracked hour).
    // TODO once data exists: replace with 3600 / median seconds of run-length key "dungeon:M7" (IRunLengthRecorder.GetMedian, GET /RunLength/dungeon:M7).
    public const double RunsPerHour = 7;
    /// <summary>Unmodified average Bedrock chest chance (0.1296%); no RNG meter, bonuses or Kismet rerolls.
    /// Source: https://hypixelskyblock.minecraft.wiki/w/Necron%27s_Handle. Chest costs remain observed costs.</summary>
    public const double HandlePerRun = 0.001296;
    public const double HandlePerHour = RunsPerHour * HandlePerRun;
    protected override string MethodName => "M7";
    protected override HashSet<string> Locations => ["The Catacombs (M7)"];
    protected override double ActionsPerHour => RunsPerHour;
    protected override List<MethodDrop> FormulaDrops => [new("ESSENCE_WITHER", 600), new("NECRON_HANDLE", HandlePerHour)];
    protected override string HowTo => "Queue for Master Mode Floor 7 in the Dungeon Hub (Catacombs level 36+, Master Floor 6 cleared). Bosses are Maxor, Storm, Goldor, Necron and the Wither King. The base Handle chance is about 1 in 772 Bedrock chests; bonuses, RNG meter progress and rerolls change your odds. Claiming a Handle costs 100 million coins. Kismet Feathers used to reroll the end chest count as a cost.";
    protected override List<RequiredItem> RequiredItems => [
        new() { ItemTag = "HYPERION", Reason = "Recommended mage weapon for M7 (standard from M4 up, not enforced by the game)" },
        new() { ItemTag = "TERMINATOR", Reason = "Recommended archer/berserk/tank weapon for M7 (standard from M4 up, needs Enderman Slayer 7 to use)" }
    ];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/The_Catacombs_-_Floor_VII";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Get your gear ready: a Hyperion (mage) or Terminator (archer) is best for M7." },
        new() { Number = 2, Text = "Type /warp dungeon_hub to get close.", OnClick = "/warp dungeon_hub" },
        new() { Number = 3, Text = "Queue for Master Mode Floor 7 (needs Catacombs level 36+), with a good party of 5.", OnClick = WhereWikiUrl },
        new() { Number = 4, Text = "Clear the dungeon and fight the Wither Lords, then the Wither King." },
        new() { Number = 5, Text = "You're doing it right when you collect: Wither Essence, and rarely a Necron's Handle (base chance about 1 in 772 Bedrock chests, before bonuses, RNG meter progress or rerolls).", OnClick = WikiUrl },
        new() { Number = 6, Text = "Sell the Wither Essence, and the Handle if you get one, on the Bazaar/Auction House." },
        new() { Number = 7, Text = "Check /cofl task again to see your real coins/hour." },
    ];
}
