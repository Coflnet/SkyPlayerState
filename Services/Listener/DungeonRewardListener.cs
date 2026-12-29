using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// A Catacombs reward chest (titled "Wood".."Bedrock", older/in-dungeon ones "Wood Chest"..) or a Kuudra "Paid Chest"/"Free Chest",
/// parsed from its "Open Reward Chest" button - see <see cref="DungeonRewardChestParser"/>.
/// </summary>
public class RewardChest
{
    public string ChestType { get; set; }
    public long CostCoins { get; set; }
    public List<string> Contents { get; set; } = [];
    /// <summary>True for a Catacombs chest tier ("Wood Chest".."Bedrock Chest"); false for anything
    /// else that also carries an "Open Reward Chest" button (currently only Kuudra's "Paid
    /// Chest"/"Free Chest") - those never get a floor or a floor's coin cost, only their key's, see
    /// <see cref="DungeonRewardListener"/>.</summary>
    public bool IsDungeonChest { get; set; }
    /// <summary>True when the chest lore says "Can't open another chest!" - the player already opened
    /// one this run and has no key - or "Already opened!", so nothing can be charged for this view.</summary>
    public bool CannotOpen { get; set; }
    /// <summary>The Kuudra key the Cost section asks for ("Infernal Kuudra Key"), null when it names none.</summary>
    public Tasks.KuudraKeyCost.KeyPrice KuudraKey { get; set; }
}

/// <summary>
/// Parses a reward chest GUI's "Open Reward Chest" item into <see cref="RewardChest"/>. Pure/static
/// so it is trivially unit testable. The real payload format (verified from a production Kuudra
/// chest - the dungeon one reuses the same button) is:
/// <code>
/// Contents
/// Wither Spectre Shard
/// ...
///
/// Cost
/// Burning Kuudra Key
///
/// Click to open!
/// </code>
/// The dungeon format is verified from production: the view title is the bare tier ("Wood", "Gold",
/// "Diamond", "Emerald", "Obsidian", "Bedrock"; "&lt;Tier&gt; Chest" is also accepted), the cost line is
/// "FREE" or e.g. "6,000,000 Coins", and a chest the player cannot open ends with
/// "Can't open another chest!" instead of "Click to open!". The chat lines handled by
/// <see cref="DungeonRewardListener"/> ("The Catacombs - Floor VII", "Team Score: 305 (S+)",
/// "OBSIDIAN CHEST REWARDS") are verified from the SkyHanni, Odin and Skyblocker sources.
/// </summary>
public static class DungeonRewardChestParser
{
    private static readonly Regex FormatCodeRegex = new("§.", RegexOptions.Compiled);
    private static readonly Regex CoinsRegex = new(@"^([\d,]+) Coins$", RegexOptions.Compiled);

    private static readonly HashSet<string> BareDungeonTiers = new(StringComparer.Ordinal)
    {
        "Wood", "Gold", "Diamond", "Emerald", "Obsidian", "Bedrock"
    };

    private static readonly HashSet<string> DungeonChestTiers = new(StringComparer.Ordinal)
    {
        "Wood Chest", "Gold Chest", "Diamond Chest", "Emerald Chest", "Obsidian Chest", "Bedrock Chest"
    };

    /// <summary>
    /// Wiki fallback cost table (coins), used when the chest's own lore carries no parseable "X
    /// Coins"/"FREE" line - keyed by floor tier bucket ("F1"/"F2"/"F3+", the last one also covering
    /// every Master floor and an unknown/unresolved floor) and chest tier. Wood is always free;
    /// Bedrock (F5+/Master only) is a flat 2,000,000 regardless of bucket.
    /// </summary>
    private static readonly Dictionary<(string Bucket, string ChestType), long> FallbackCosts = new()
    {
        [("F1", "Gold Chest")] = 25_000,
        [("F1", "Diamond Chest")] = 50_000,
        [("F1", "Emerald Chest")] = 100_000,
        [("F1", "Obsidian Chest")] = 250_000,
        [("F2", "Gold Chest")] = 50_000,
        [("F2", "Diamond Chest")] = 100_000,
        [("F2", "Emerald Chest")] = 250_000,
        [("F2", "Obsidian Chest")] = 500_000,
        [("F3+", "Gold Chest")] = 100_000,
        [("F3+", "Diamond Chest")] = 250_000,
        [("F3+", "Emerald Chest")] = 500_000,
        [("F3+", "Obsidian Chest")] = 1_000_000,
    };

    // internal (not private) so DungeonRewardListener's discovery logging below can reuse the same
    // formatting-code stripping instead of duplicating the regex.
    internal static string Strip(string value) =>
        string.IsNullOrEmpty(value) ? string.Empty : FormatCodeRegex.Replace(value, string.Empty);

    /// <summary>
    /// Attempts to parse <paramref name="chest"/> as a reward chest GUI (dungeon or Kuudra).
    /// </summary>
    /// <param name="chest">The opened chest view.</param>
    /// <param name="lastDungeonFloor">
    /// <see cref="ExtractedInfo.LastDungeonFloor"/> (a floor ZONE string, e.g. "The Catacombs (F1)"),
    /// used only for the fallback cost table when the chest's own lore has no parseable coin line -
    /// see <see cref="Tasks.DungeonRewardAttribution.FloorOf"/>. May be null (falls back to the F3+
    /// bucket, same as an unrecognized floor).
    /// </param>
    public static bool TryParse(ChestView chest, string lastDungeonFloor, out RewardChest info)
    {
        info = null;
        var name = chest?.Name;
        if (string.IsNullOrEmpty(name))
            return false;
        var strippedName = Strip(name);
        var isBareTier = BareDungeonTiers.Contains(strippedName);
        if (!isBareTier && !name.EndsWith(" Chest", StringComparison.Ordinal))
            return false;
        var openChestItem = chest.Items?.FirstOrDefault(i => Strip(i.ItemName) == "Open Reward Chest");
        if (openChestItem == null)
            return false;

        // normalize bare tier titles to the "<Tier> Chest" key used by the cost table
        var chestType = isBareTier ? strippedName + " Chest" : strippedName;
        var stripped = Strip(openChestItem.Description ?? string.Empty);
        var lines = stripped.Split('\n');
        var contents = ExtractSection(lines, "Contents");
        var costLines = ExtractSection(lines, "Cost");

        long? coins = null;
        foreach (var line in costLines)
        {
            var trimmed = line.Trim();
            if (trimmed.Equals("FREE", StringComparison.OrdinalIgnoreCase))
            {
                coins = 0;
                break;
            }
            var match = CoinsRegex.Match(trimmed);
            if (match.Success && long.TryParse(match.Groups[1].Value.Replace(",", ""), out var parsed))
            {
                coins = parsed;
                break;
            }
            // anything else is a key line: a "Dungeon Chest Key" shows up as its own negative item delta; a Kuudra key
            // ("Burning Kuudra Key") is bought when the chest opens and is read into RewardChest.KuudraKey below.
        }

        var isDungeonChest = DungeonChestTiers.Contains(chestType);
        if (!coins.HasValue)
            coins = isDungeonChest ? FallbackCost(chestType, lastDungeonFloor) : 0;

        info = new RewardChest
        {
            ChestType = chestType,
            CostCoins = coins.Value,
            Contents = contents,
            IsDungeonChest = isDungeonChest,
            CannotOpen = stripped.Contains("Can't open another chest", StringComparison.OrdinalIgnoreCase)
                || stripped.Contains("Already opened!", StringComparison.OrdinalIgnoreCase),
            KuudraKey = costLines.Select(Tasks.KuudraKeyCost.OfName).FirstOrDefault(k => k != null)
        };
        return true;
    }

    private static long FallbackCost(string chestType, string lastDungeonFloor)
    {
        if (chestType == "Wood Chest")
            return 0;
        if (chestType == "Bedrock Chest")
            return 2_000_000;
        var floor = Tasks.DungeonRewardAttribution.FloorOf(lastDungeonFloor);
        var bucket = floor switch
        {
            "F1" => "F1",
            "F2" => "F2",
            _ => "F3+", // F3-F7, every Master floor, and an unknown/unresolved floor
        };
        return FallbackCosts.GetValueOrDefault((bucket, chestType), 0);
    }

    /// <summary>
    /// Base coin cost of the best paid chest a floor ("F1".."M7") offers, before the surcharge its loot adds: Bedrock
    /// (2,000,000) from Floor V and on every Master floor, else Obsidian from the fallback table. 0 for an unknown floor.
    /// </summary>
    internal static long TopChestBaseCost(string floorLabel)
    {
        if (floorLabel is not { Length: 2 } || floorLabel[0] is not ('F' or 'M') || floorLabel[1] is < '1' or > '7')
            return 0;
        if (floorLabel[0] == 'M' || floorLabel[1] >= '5')
            return FallbackCost("Bedrock Chest", null);
        return FallbackCost("Obsidian Chest", $"The Catacombs ({floorLabel})");
    }

    private static List<string> ExtractSection(string[] lines, string header)
    {
        var result = new List<string>();
        var idx = Array.IndexOf(lines, header);
        if (idx < 0)
            return result;
        for (var i = idx + 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
                break;
            result.Add(line);
        }
        return result;
    }
}

/// <summary>
/// Accounts for the coins spent opening a dungeon reward chest - a real cost <see
/// cref="TaskPeriodFolder"/>/<see cref="MethodTask"/> must subtract from profit, not just loot to
/// add. The chest click itself is never visible to us, only the GUI it opens and (separately) later
/// purse readings, so a chest with a non-zero cost is remembered as a <see
/// cref="PendingDungeonChestCharge"/> and only actually charged once a later purse reading confirms
/// the coins were really spent (see <see cref="EvaluatePending"/>) - see the class docs on <see
/// cref="Tasks.PseudoItems"/>/<see cref="Tasks.DungeonRewardAttribution"/> for how the resulting
/// <see cref="Tasks.PseudoItems.DUNGEON_CHEST_COST"/> tag reaches profit/task accounting.
/// </summary>
public class DungeonRewardListener : UpdateListener
{
    private static readonly TimeSpan PendingExpiry = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan DiscoveryLogThrottle = TimeSpan.FromMinutes(10);
    private const string KuudraPaidChest = "Paid Chest";
    private const string KuudraFreeChest = "Free Chest";
    private const int DiscoveryLogMaxItems = 12;

    /// <summary>
    /// Reward/cost bookkeeping only - it also runs on CHAT now, so a bug here must never abort the
    /// whole update (and with it the purchase/bazaar evidence other listeners recorded in it).
    /// </summary>
    public override bool Optional => true;

    /// <summary>
    /// Throttle state for <see cref="LogDungeonAreaContainerDiscovery"/> - at most one log line per
    /// distinct container title per player per <see cref="DiscoveryLogThrottle"/>. Deliberately kept
    /// in memory only (not on <see cref="Models.ExtractedInfo"/>/persisted state): it exists purely
    /// to bound log volume, resetting it on a pod restart is an acceptable tradeoff for never having
    /// to touch the persisted schema for it.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string PlayerId, string Title), DateTime> discoveryLogThrottle = new();

    private static readonly TimeSpan DuplicateHeaderWindow = TimeSpan.FromSeconds(60);
    /// <summary>No run can be completed this soon after the previous one, so a second header in the same stay within it is a repeat.</summary>
    private static readonly TimeSpan SameStayDuplicateWindow = TimeSpan.FromMinutes(2);
    private static readonly Regex FloorHeaderRegex = new(@"^(Master Mode )?The Catacombs - (?:Floor ([IVX]+)|(Entrance))$", RegexOptions.Compiled);
    private static readonly Regex TeamScoreRegex = new(@"^Team Score: (\d+) \(([A-Z+]+)\)(?: \(NEW RECORD!\))?$", RegexOptions.Compiled);
    private static readonly Regex EssenceLineRegex = new(@"^(\w+) Essence x([\d,]+)$", RegexOptions.Compiled);
    // PAID/FREE: Kuudra's chests (wording from vexo's Kuudra ChestTracker, unverified); the chat regex does not pass them yet
    private static readonly Regex ChestRewardsRegex = new(@"^(WOOD|GOLD|DIAMOND|EMERALD|OBSIDIAN|BEDROCK|PAID|FREE) CHEST REWARDS$", RegexOptions.Compiled);

    /// <summary>In-memory only (like <see cref="discoveryLogThrottle"/>): last counted run header per player, for the 60s duplicate window.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> lastRunHeader = new();

    public override async Task Process(UpdateArgs args)
    {
        if (args.msg.Kind == Models.UpdateMessage.UpdateKind.CHAT)
            await HandleChat(args);
        if (args.msg.Kind == Models.UpdateMessage.UpdateKind.INVENTORY)
            HandleInventory(args);
        if (args.msg.Kind == Models.UpdateMessage.UpdateKind.Scoreboard)
            HandleScoreboard(args);
    }

    private async Task HandleChat(UpdateArgs args)
    {
        foreach (var raw in args.msg.ChatBatch ?? [])
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var line = DungeonRewardChestParser.Strip(raw).Trim();
            var header = FloorHeaderRegex.Match(line);
            if (header.Success)
            {
                // the header can arrive just after the scoreboard already left the floor
                var previousCompletion = args.currentState.ExtractedInfo.LastDungeonRunCompletedAt;
                if (HandleFloorHeader(args, header)
                    && (!Tasks.DungeonRewardAttribution.IsFloorZone(args.currentState.ExtractedInfo.CurrentLocation)
                        || RunLengthCredit.BelongsToPreviousRun(args.currentState.ExtractedInfo, "dungeon:", UpdateClock.Now(args))))
                {
                    // a header that lands right after a direct requeue ended the previous run, not the new one
                    if (Tasks.DungeonRewardAttribution.IsFloorZone(args.currentState.ExtractedInfo.CurrentLocation))
                        args.currentState.ExtractedInfo.LastDungeonRunCompletedAt = previousCompletion;
                    await RunLengthCredit.TryCredit(args, "dungeon:", UpdateClock.Now(args), Logger);
                }
                continue;
            }
            var score = TeamScoreRegex.Match(line);
            if (score.Success)
            {
                Logger.LogDebug("Dungeon team score {score} ({rank}) for {playerId} on {floor}",
                    score.Groups[1].Value, score.Groups[2].Value, args.msg.PlayerId, args.currentState.ExtractedInfo.LastDungeonFloor);
                continue;
            }
            var chestLine = ChestRewardsRegex.Match(line);
            if (chestLine.Success)
                HandleChestRewardsLine(args, chestLine.Groups[1].Value);
        }
    }

    private bool HandleFloorHeader(UpdateArgs args, Match header)
    {
        string zone;
        if (header.Groups[3].Success)
            zone = "The Catacombs (E)";
        else
        {
            int number;
            try { number = Coflnet.Sky.Core.Roman.From(header.Groups[2].Value); }
            catch (Exception) { return false; }
            if (number < 1 || number > 7)
                return false;
            zone = $"The Catacombs ({(header.Groups[1].Success ? "M" : "F")}{number})";
        }
        var info = args.currentState.ExtractedInfo;
        var now = UpdateClock.Now(args);
        var key = args.msg.PlayerId ?? args.currentState.PlayerId ?? string.Empty;
        // persisted (shared by all pods) check: a run was already completed in this very stay a moment ago. The time limit
        // keeps runs counting when requeues are not seen as a new stay (scoreboard without server id).
        if (Tasks.DungeonRewardAttribution.IsFloorZone(info.CurrentLocation)
            && info.LastDungeonRunCompletedAt != default
            && info.LastDungeonRunCompletedAt >= info.CurrentLocationSince
            && now - info.LastDungeonRunCompletedAt < SameStayDuplicateWindow)
        {
            Logger.LogDebug("Ignoring repeated dungeon run header in the same stay for {playerId}", key);
            return false;
        }
        if (lastRunHeader.TryGetValue(key, out var last) && now - last < DuplicateHeaderWindow)
        {
            Logger.LogDebug("Ignoring duplicate dungeon run header for {playerId}", key);
            return false;
        }
        lastRunHeader[key] = now;
        info.LastDungeonFloor = zone;
        info.LastDungeonFloorAt = now;
        info.LastDungeonRunCompletedAt = now;
        Tasks.ItemCountMath.Add(args.currentState.ItemsCollectedRecently, Tasks.PseudoItems.DUNGEON_RUN, 1);
        if (zone == "The Catacombs (M7)" && !IsAlphaNetwork(args))
            args.GetService<IAchievementService>().Unlock(args.currentState, Achievement.DungeonMaster);
        Logger.LogDebug("Dungeon run completed for {playerId} on {floor}", key, zone);
        return true;
    }

    private void HandleChestRewardsLine(UpdateArgs args, string tier)
    {
        var info = args.currentState.ExtractedInfo;
        var pending = info.PendingDungeonChestCharge;
        var chestType = char.ToUpperInvariant(tier[0]) + tier[1..].ToLowerInvariant() + " Chest";
        if (pending == null || pending.ChestType != chestType)
        {
            Logger.LogDebug("{tier} chest opened for {playerId} but no matching pending charge", tier, args.msg.PlayerId);
            return;
        }
        if (DateTime.UtcNow - pending.SeenAt > PendingExpiry)
        {
            info.PendingDungeonChestCharge = null;
            return;
        }
        if (IsKuudraPaidCharge(pending))
        {
            CreditEssencesOnly(args, pending);
            return;
        }
        Charge(args, pending);
    }

    /// <summary>A Kuudra paid chest: its key's coins are only known from the purse, see <see cref="KuudraKeyCoinsPaid"/>.</summary>
    private static bool IsKuudraPaidCharge(PendingDungeonChestCharge pending) => pending.MaxCostCoins > 0;

    /// <summary>
    /// The chat line proves a Kuudra paid chest was opened, but not that its key was bought then: a key from the inventory
    /// shows up as its own negative item delta. Credits the essence and leaves the coins to the purse drop, unless the key
    /// already left the inventory: then nothing is left to charge and a later purse drop must not be taken for the key.
    /// </summary>
    private static void CreditEssencesOnly(UpdateArgs args, PendingDungeonChestCharge pending)
    {
        foreach (var (tag, amount) in pending.Essences ?? [])
            Tasks.ItemCountMath.Add(args.currentState.ItemsCollectedRecently, tag, amount);
        pending.Essences = null;
        if (KeyCameFromTheInventory(args, pending))
            args.currentState.ExtractedInfo.PendingDungeonChestCharge = null;
    }

    /// <summary>The pending chest's key left the inventory since the chest was viewed (its count in the collected items fell).</summary>
    private static bool KeyCameFromTheInventory(UpdateArgs args, PendingDungeonChestCharge pending)
        => pending.KuudraKeyTag != null
            && args.currentState.ItemsCollectedRecently.GetValueOrDefault(pending.KuudraKeyTag) < pending.KuudraKeysAtOpen;

    /// <summary>
    /// "Wither Essence x54" lines of a chest's Contents as ESSENCE_WITHER=54. Essence goes to the
    /// essence storage, never the inventory, so inventory diffs never see it (production 2026-10-01:
    /// a run's steady essence income was never counted).
    /// </summary>
    internal static Dictionary<string, int> ParseEssences(IEnumerable<string> contents)
    {
        var result = new Dictionary<string, int>();
        foreach (var line in contents ?? [])
        {
            var match = EssenceLineRegex.Match(line.Trim());
            if (!match.Success || !int.TryParse(match.Groups[2].Value.Replace(",", ""), out var amount))
                continue;
            var tag = "ESSENCE_" + match.Groups[1].Value.ToUpperInvariant();
            result[tag] = result.GetValueOrDefault(tag) + amount;
        }
        return result;
    }

    private void Charge(UpdateArgs args, PendingDungeonChestCharge pending)
    {
        var collected = args.currentState.ItemsCollectedRecently;
        // a free chest (cost 0) only credits its essences - no cost entry/log line
        if (pending.CostCoins > 0)
        {
            var cost = (int)Math.Min(pending.CostCoins, int.MaxValue);
            Tasks.ItemCountMath.Add(collected, Tasks.PseudoItems.DUNGEON_CHEST_COST, -(long)cost);
            // Kuudra paid chests are counted by their key (KUUDRA_PAID_CHEST); this counts the Catacombs ones
            if (!IsKuudraPaidCharge(pending))
                Tasks.ItemCountMath.Add(collected, Tasks.PseudoItems.DUNGEON_PAID_CHEST, -1);
            Logger.LogInformation("Dungeon chest cost {cost} charged to {playerId} for {chest} (floor {floor})",
                pending.CostCoins, args.currentState.PlayerId, pending.ChestType, pending.Floor);
        }
        foreach (var (tag, amount) in pending.Essences ?? [])
            Tasks.ItemCountMath.Add(collected, tag, amount);
        args.currentState.ExtractedInfo.PendingDungeonChestCharge = null;
    }

    private void HandleInventory(UpdateArgs args)
    {
        LogDungeonAreaContainerDiscovery(args);

        var info = args.currentState.ExtractedInfo;
        if (!DungeonRewardChestParser.TryParse(args.msg.Chest, info.LastDungeonFloor, out var chest))
            return;

        if (!chest.IsDungeonChest)
        {
            // Kuudra chests ("Paid Chest"/"Free Chest") reuse the same "Open Reward Chest"
            // button/format as real dungeon reward chests but are an entirely different reward
            // system - in a 6h production sample ALL 894 "Dungeon reward chest ... seen" log lines
            // were actually Kuudra chests, 92 of them mislabelled with a stale Catacombs floor from
            // ExtractedInfo.LastDungeonFloor because the player had been in a dungeon earlier. Never
            // log them as a dungeon chest and never attribute a floor to them; Debug only.
            Logger.LogDebug("Kuudra reward chest {chest} seen for {playerId}, contents {contents}",
                chest.ChestType, args.msg.PlayerId, string.Join(", ", chest.Contents));
            // a reward chest viewed inside the tier zone means the run was won, the same signal as "KUUDRA DOWN!"
            // (which does not always reach us); at Croesus' hub it is just a claim and completes nothing
            if (Tasks.KuudraRewardAttribution.IsTierZone(info.CurrentLocation))
                info.LastKuudraRunCompletedAt = UpdateClock.Now(args);
            RememberKuudraChest(args, chest);
            return;
        }

        Logger.LogInformation(
            "Dungeon reward chest {chest} seen for {playerId} floor {floor} cost {cost} contents {contents}",
            chest.ChestType, args.msg.PlayerId, info.LastDungeonFloor, chest.CostCoins, string.Join(", ", chest.Contents));

        if (chest.CannotOpen)
        {
            Logger.LogDebug("Dungeon reward chest {chest} for {playerId} cannot be opened, not charging", chest.ChestType, args.msg.PlayerId);
            return;
        }
        var now = DateTime.UtcNow;
        if (info.PendingDungeonChestCharge != null)
            // a new chest arrived while one was still pending - settle the old one against the
            // latest known purse before it is replaced, rather than silently dropping it
            EvaluatePending(args, info.Purse > 0 ? info.Purse : null, now);

        info.PendingDungeonChestCharge = new PendingDungeonChestCharge
        {
            ChestType = chest.ChestType,
            CostCoins = chest.CostCoins,
            // the post-evaluation purse is the correct baseline for the new pending charge, whether
            // or not a previous one was just settled above
            PurseAtOpen = info.Purse,
            SeenAt = now,
            Essences = ParseEssences(chest.Contents),
            Floor = Tasks.DungeonRewardAttribution.FloorOf(info.LastDungeonFloor) ?? info.LastDungeonFloor
        };
    }

    /// <summary>
    /// A Kuudra chest the player can still open becomes the pending charge, like a dungeon chest: a paid chest costs the
    /// coins of its key, which Hypixel buys when the chest is opened (see <see cref="Tasks.KuudraKeyCost"/>), and is
    /// confirmed by the purse dropping by them; a free chest only by its "FREE CHEST REWARDS" line. Either credits the
    /// chest's essence once confirmed, which is the only way Crimson Essence is counted: it goes to the essence storage.
    /// </summary>
    private void RememberKuudraChest(UpdateArgs args, RewardChest chest)
    {
        if (chest.CannotOpen || KuudraChestCoins(chest) is not { } coins)
            return;
        var info = args.currentState.ExtractedInfo;
        // a free chest is only confirmed by chat, it must not push out a paid chest still waiting for the purse
        if (coins == 0 && info.PendingDungeonChestCharge != null)
            return;
        var now = DateTime.UtcNow;
        if (info.PendingDungeonChestCharge != null)
            EvaluatePending(args, info.Purse > 0 ? info.Purse : null, now);
        info.PendingDungeonChestCharge = new PendingDungeonChestCharge
        {
            ChestType = chest.ChestType,
            CostCoins = coins,
            PurseAtOpen = info.Purse,
            SeenAt = now,
            Essences = ParseEssences(chest.Contents),
            Floor = chest.KuudraKey != null ? $"Kuudra T{chest.KuudraKey.Tier}" : "Kuudra",
            MaxCostCoins = coins == 0 ? 0 : chest.KuudraKey.MaxCoins,
            PurchasesAtOpen = PurchaseCoins(args),
            KuudraKeyTag = chest.KuudraKey?.Tag,
            KuudraKeysAtOpen = chest.KuudraKey == null ? 0 : args.currentState.ItemsCollectedRecently.GetValueOrDefault(chest.KuudraKey.Tag)
        };
    }

    /// <summary>Coins a Kuudra chest costs: its key's for the paid chest, 0 for the free one, null for a paid chest naming no key.</summary>
    private static long? KuudraChestCoins(RewardChest chest)
    {
        if (chest.ChestType == KuudraFreeChest)
            return 0;
        if (chest.ChestType != KuudraPaidChest || chest.KuudraKey == null)
            return null;
        return chest.KuudraKey.Coins;
    }

    /// <summary>
    /// Debug discovery log of every container title the player opens while on a Catacombs floor or at
    /// the Dungeon Hub (other than storage or Kuudra chests). The real format is now verified
    /// (reward chests are titled "Wood".."Bedrock" with an "Open Reward Chest" button, see
    /// <see cref="DungeonRewardChestParser"/>), so this only remains as a Debug aid - throttled to at
    /// most once per distinct title per player per <see cref="DiscoveryLogThrottle"/>.
    /// </summary>
    private void LogDungeonAreaContainerDiscovery(UpdateArgs args)
    {
        var chest = args.msg.Chest;
        var title = chest?.Name;
        if (string.IsNullOrEmpty(title) || chest.Items == null)
            return;
        if (title == KuudraPaidChest || title == KuudraFreeChest)
            return; // Kuudra, not a dungeon chest - excluded, see HandleInventory
        if (!StorageListener.IsNotStorage(chest))
            return; // the player's own storage, not a dungeon reward/menu container

        var location = args.currentState.ExtractedInfo.CurrentLocation;
        if (!Tasks.DungeonRewardAttribution.IsFloorZone(location) && Tasks.SkyblockZones.Canonical(location) != "Dungeon Hub")
            return;

        var playerId = args.msg.PlayerId ?? args.currentState.PlayerId;
        var throttleKey = (playerId, title);
        var now = DateTime.UtcNow;
        if (discoveryLogThrottle.TryGetValue(throttleKey, out var last) && now - last < DiscoveryLogThrottle)
            return;
        discoveryLogThrottle[throttleKey] = now;

        var itemDescriptions = new List<string>();
        foreach (var item in chest.Items)
        {
            if (itemDescriptions.Count >= DiscoveryLogMaxItems)
                break;
            var name = DungeonRewardChestParser.Strip(item?.ItemName ?? string.Empty);
            if (string.IsNullOrWhiteSpace(name))
                continue;
            if (name.Contains("Reward", StringComparison.Ordinal) || name.Contains("Open", StringComparison.Ordinal))
            {
                var lore = DungeonRewardChestParser.Strip(item.Description ?? string.Empty).Replace("\n", " | ");
                itemDescriptions.Add(string.IsNullOrEmpty(lore) ? name : $"{name} [{lore}]");
            }
            else
            {
                itemDescriptions.Add(name);
            }
        }
        Logger.LogDebug("Dungeon area container {title} for {playerId} at {location}: {items}",
            title, playerId, location, string.Join(", ", itemDescriptions));
    }

    private void HandleScoreboard(UpdateArgs args)
    {
        if (args.currentState.ExtractedInfo.PendingDungeonChestCharge == null)
            return;
        // parsed independently of CollectionListener.HandleScoreboard (which also reads Purse from
        // the same scoreboard) so this never depends on handler registration order.
        var purse = ScoreboardParser.ParsePurse(args.msg.Scoreboard);
        EvaluatePending(args, purse, DateTime.UtcNow);
    }

    /// <summary>
    /// Confirms or drops the pending charge: expires it after <see cref="PendingExpiry"/>, otherwise
    /// charges it once <paramref name="currentPurse"/> is a known reading (0/negative = unknown - see
    /// <see cref="ExtractedInfo.Purse"/> - never charge off an unknown reading, it would look like an
    /// arbitrarily large "drop") that fell by at least the chest's cost since it was opened.
    /// </summary>
    private void EvaluatePending(UpdateArgs args, long? currentPurse, DateTime now)
    {
        var info = args.currentState.ExtractedInfo;
        var pending = info.PendingDungeonChestCharge;
        if (pending == null)
            return;
        if (now - pending.SeenAt > PendingExpiry)
        {
            info.PendingDungeonChestCharge = null;
            return;
        }
        if (pending.CostCoins <= 0)
            return; // free chest: only the "<TIER> CHEST REWARDS" chat line confirms it (a purse drop would be meaningless)
        if (currentPurse is null or <= 0)
            return; // purse unknown - wait for a later valid reading, or expiry
        var drop = pending.PurseAtOpen - currentPurse.Value;
        if (IsKuudraPaidCharge(pending))
        {
            ChargeKuudraKey(args, pending, drop);
            return;
        }
        if (drop < pending.CostCoins)
            return; // purse has not dropped enough (yet) to confirm the purchase

        Charge(args, pending);
    }

    /// <summary>
    /// Charges a Kuudra paid chest once the purse dropped by the key's price: <see cref="KuudraKeyCoinsPaid"/> books the
    /// coins actually paid, between the full reputation and the listed price, and the open counts once as
    /// <see cref="Tasks.PseudoItems.KUUDRA_PAID_CHEST"/>. A larger drop waits (another purchase may still be told apart)
    /// and expires with the pending charge. A key that left the inventory was not bought: only the essence is credited.
    /// </summary>
    private void ChargeKuudraKey(UpdateArgs args, PendingDungeonChestCharge pending, long drop)
    {
        if (KeyCameFromTheInventory(args, pending))
        {
            CreditEssencesOnly(args, pending);
            return;
        }
        if (KuudraKeyCoinsPaid(pending, drop, PurchaseCoins(args)) is not { } paid)
            return;
        pending.CostCoins = paid;
        Tasks.ItemCountMath.Add(args.currentState.ItemsCollectedRecently, Tasks.PseudoItems.KUUDRA_PAID_CHEST, -1);
        Charge(args, pending);
    }

    /// <summary>
    /// Coins a purse drop of <paramref name="drop"/> paid for the pending key, null when it is no key purchase: Bazaar and
    /// auction purchases recorded since the chest was viewed are taken out first, the rest must lie between the key's full
    /// reputation price (<see cref="PendingDungeonChestCharge.CostCoins"/>) and its listed price.
    /// </summary>
    internal static long? KuudraKeyCoinsPaid(PendingDungeonChestCharge pending, long drop, long purchaseCoinsNow)
    {
        var purchasesSinceView = purchaseCoinsNow >= pending.PurchasesAtOpen
            ? purchaseCoinsNow - pending.PurchasesAtOpen
            : purchaseCoinsNow;
        var paid = drop - purchasesSinceView;
        return paid >= pending.CostCoins && paid <= pending.MaxCostCoins ? paid : null;
    }

    /// <summary>Bazaar and auction purchase coins collected so far (the evidence tags count coins spent).</summary>
    private static long PurchaseCoins(UpdateArgs args)
    {
        var collected = args.currentState.ItemsCollectedRecently;
        long bazaar = collected.GetValueOrDefault(Tasks.PseudoItems.BAZAAR_PURCHASE);
        long auction = collected.GetValueOrDefault(Tasks.PseudoItems.AUCTION_PURCHASE);
        return bazaar + auction;
    }
}
