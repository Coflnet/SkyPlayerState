using System;
using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Synthetic "item" tags injected into <c>ItemsCollected</c>/<c>ItemsCollectedRecently</c> alongside
/// real drops, so the existing collection/classification/folding pipeline can carry non-drop economic
/// signals (money spent buying, money spent on a fixed cost) without every caller needing its own
/// special case. Two kinds:
/// <list type="bullet">
/// <item>
/// <b>EVIDENCE</b> tags (<see cref="BAZAAR_PURCHASE"/>, <see cref="AUCTION_PURCHASE"/>) - a positive
/// count equal to coins SPENT buying something (a Bazaar/Auction House purchase shows up as
/// "collected" the exact same way a real drop does, once the bought item lands in the inventory).
/// Coin value for profit/valuation purposes is always 0 (buying something is not profit - see
/// <see cref="TryGetCoinValue"/> and <see cref="CoinValueRegistry.Value"/>, which must not count this
/// as an unpriced resource either), but the classifier still needs to be able to tell "the player
/// mostly bought stuff" apart from "the player mostly grinded stuff" in the SAME window, so
/// <see cref="ClassifierWeight"/> weighs each of these 1 coin per unit (i.e. by coins spent) purely
/// for tie-breaking, never for coin totals.
/// </item>
/// <item>
/// <b>COST</b> tags (<see cref="DUNGEON_CHEST_COST"/>) - a NEGATIVE count of coins actually spent on
/// a fixed, real cost of doing a task (e.g. opening a dungeon chest). Unlike evidence tags this DOES
/// represent real economic activity, so its coin value is 1 per unit everywhere (profit accounting,
/// <see cref="CoinValueRegistry"/>, classifier weighting) - the sign of the (already negative) count
/// is what turns it into a cost rather than a gain. Defined now for a follow-up change that will
/// produce periods carrying it; nothing yet writes this tag into ItemsCollected.
/// </item>
/// </list>
/// Every task/breakdown that renders raw <c>ItemsCollected</c> to a player (MethodTask.ComputeFromPlayerData)
/// must exclude EVIDENCE tags entirely (they are not drops) and render COST tags as a cost line, not
/// a drop - see the pseudo-tag filtering there. Pseudo tags only ever "belong" to the hidden
/// accounting tasks in HiddenTasks.cs, but a real task's period can legitimately contain them too
/// (e.g. a farmer who also bought seeds on the Bazaar during the same window).
/// </summary>
public static class PseudoItems
{
    public const string BAZAAR_PURCHASE = "BAZAAR_PURCHASE";
    public const string AUCTION_PURCHASE = "AUCTION_PURCHASE";
    /// <summary>EVIDENCE tag, +1 per completed dungeon run (from the "The Catacombs - Floor X" chat header). Worth 0 coins.</summary>
    public const string DUNGEON_RUN = "DUNGEON_RUN";
    /// <summary>EVIDENCE tag, increased by the shard count when Safari loot share is observed. Worth 0 coins and never a drop.</summary>
    public const string SAFARI_LOOT_SHARE = "SAFARI_LOOT_SHARE";
    /// <summary>
    /// EVIDENCE tag, +1 per completed Crystal Nucleus run. Only the merged run period carries it (see
    /// <see cref="NucleusRunRouter"/>), never a raw fragment, so the classifier can never pick the task by itself. Worth 0 coins.
    /// </summary>
    public const string NUCLEUS_RUN = "NUCLEUS_RUN";
    /// <summary>
    /// EVIDENCE tag, -1 per Kuudra paid chest whose key was bought on opening (confirmed by the purse, see
    /// DungeonRewardListener). Worth 0 coins. Negative like a consumed item: the Kuudra tiers keep it as an observed cost
    /// (TaskPeriodFolder.FilterOwnedItems) and row trimming always keeps negative counts, so BaseKuudraTask.ScaledFormulaCost
    /// can count the confirmed opens in either rate mode.
    /// </summary>
    public const string KUUDRA_PAID_CHEST = "KUUDRA_PAID_CHEST";
    /// <summary>
    /// EVIDENCE tag, -1 per Catacombs reward chest opened for coins (charged by DungeonRewardListener). Worth 0 coins.
    /// Negative like <see cref="KUUDRA_PAID_CHEST"/>, so row trimming keeps it: the floors publish paid chests per run from it.
    /// </summary>
    public const string DUNGEON_PAID_CHEST = "DUNGEON_PAID_CHEST";
    public const string DUNGEON_CHEST_COST = "DUNGEON_CHEST_COST";
    /// <summary>
    /// COST tag, minus the coins a started slayer quest cost (tier price, halved by Aatrox's SLASHED Pricing), see
    /// <see cref="Services.SlayerQuestListener"/>. Only slayer tasks keep it (<see cref="MethodTask.CarriesCost"/>): a quest
    /// started at Maddox in the Hub Tavern must not charge whatever the Tavern period is classified as.
    /// </summary>
    public const string SLAYER_QUEST_COST = "SLAYER_QUEST_COST";
    /// <summary>
    /// Copper (Garden currency) earned, +N per scoreboard increase. NOT evidence/cost: it is a real currency valued in
    /// coins via <see cref="CopperValue"/> (derived from SkyMart prices). Prefixed so it can never clash with a real item tag.
    /// </summary>
    public const string COPPER = "SKYBLOCK_COPPER";
    /// <summary>
    /// EVIDENCE tag, +N coins per purse increase between two scoreboard readings in a mob grind zone (see
    /// Services.KillCoinTracker). Worth 0 coins and no activity: only a mob grind task turns it into <see cref="KILL_COINS"/>
    /// at fold time, and only in a period without <see cref="COIN_SOURCE"/> or purchase evidence (see <see cref="KillCoins"/>).
    /// </summary>
    public const string PURSE_GAIN = "PURSE_GAIN";
    /// <summary>
    /// EVIDENCE tag, +1 per sign of a coin source other than kills in a mob grind zone (a bazaar, auction, NPC shop, trade or
    /// bank view, a coin chat line, an implausible purse jump). Worth 0 coins and no activity; it keeps the period's
    /// <see cref="PURSE_GAIN"/> from counting.
    /// </summary>
    public const string COIN_SOURCE = "COIN_SOURCE";
    /// <summary>
    /// Coins mobs dropped (purse gains of a mob grind period, see <see cref="KillCoins"/>). Not a pseudo tag: a real gain worth
    /// exactly 1 coin per unit (<see cref="CoinValueRegistry.TryGetNonMarketValue"/>), only ever created by the fold.
    /// </summary>
    public const string KILL_COINS = "KILL_COINS";

    private static readonly HashSet<string> EvidenceTags = new(StringComparer.OrdinalIgnoreCase)
    {
        BAZAAR_PURCHASE,
        AUCTION_PURCHASE,
        DUNGEON_RUN,
        SAFARI_LOOT_SHARE,
        NUCLEUS_RUN,
        KUUDRA_PAID_CHEST,
        DUNGEON_PAID_CHEST,
        PURSE_GAIN,
        COIN_SOURCE
    };

    /// <summary>
    /// Positive run counters a task publishes a per hour rate of. Worth 0 coins, so row trimming would rank them last and
    /// drop them from busy rows; <see cref="TrimRules"/> keeps them.
    /// </summary>
    private static readonly HashSet<string> RunCounterTags = new(StringComparer.OrdinalIgnoreCase) { DUNGEON_RUN };

    /// <summary>True for a run counter tag (<see cref="DUNGEON_RUN"/>) that aggregate rows must never trim.</summary>
    public static bool IsRunCounter(string tag) => tag != null && RunCounterTags.Contains(tag);

    private static readonly HashSet<string> CostTags = new(StringComparer.OrdinalIgnoreCase)
    {
        DUNGEON_CHEST_COST,
        SLAYER_QUEST_COST
    };

    /// <summary>True for the Bazaar/Auction purchase evidence tags (coins spent buying, not a drop and not activity).</summary>
    public static bool IsPurchase(string tag) =>
        string.Equals(tag, BAZAAR_PURCHASE, StringComparison.OrdinalIgnoreCase)
        || string.Equals(tag, AUCTION_PURCHASE, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True for tags whose count is coins, not activity: purchases and the kill coin evidence. The classifier counts
    /// none of them as collected items.
    /// </summary>
    public static bool IsNoActivity(string tag) => IsPurchase(tag) || IsKillCoinEvidence(tag);

    /// <summary>True for <see cref="PURSE_GAIN"/> and <see cref="COIN_SOURCE"/>: coins seen in a mob grind zone, no item collected.</summary>
    public static bool IsKillCoinEvidence(string tag) =>
        string.Equals(tag, PURSE_GAIN, StringComparison.OrdinalIgnoreCase)
        || string.Equals(tag, COIN_SOURCE, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for any pseudo tag (evidence or cost), used to keep them out of user-facing drop breakdowns.</summary>
    public static bool IsPseudo(string tag) => IsEvidence(tag) || IsCost(tag);

    /// <summary>True for an EVIDENCE pseudo tag (coins spent buying something) - see class doc.</summary>
    public static bool IsEvidence(string tag) => tag != null && EvidenceTags.Contains(tag);

    /// <summary>True for a COST pseudo tag (a real, negative-count coin cost) - see class doc.</summary>
    public static bool IsCost(string tag) => tag != null && CostTags.Contains(tag);

    /// <summary>
    /// Coin value for one unit of a pseudo tag: 0 for evidence, 1 for cost. Returns false (and leaves
    /// <paramref name="value"/> at 0) for a real item tag, so callers fall back to their own market
    /// price lookup - this never claims to know the value of a real drop.
    /// </summary>
    public static bool TryGetCoinValue(string tag, out double value)
    {
        if (IsEvidence(tag))
        {
            value = 0;
            return true;
        }
        if (IsCost(tag))
        {
            value = 1;
            return true;
        }
        value = 0;
        return false;
    }

    /// <summary>
    /// Weight used by <see cref="TaskClassifier"/> when tie-breaking which task a window belongs to.
    /// Pseudo tags (both evidence and cost) weigh 1 coin per unit - since their COUNT already IS
    /// coins (spent or cost), that lets a purchase-dominated window out-weigh a small real grind
    /// without needing a market price. Copper weighs 0: it is item-match evidence only, its coin value must not
    /// pull a crop period with one served visitor over to Garden Visitors. Real item tags fall back to <paramref name="prices"/>.
    /// </summary>
    public static double ClassifierWeight(string tag, Dictionary<string, double>? prices) =>
        tag == COPPER ? 0 : IsPseudo(tag) ? 1 : (prices?.GetValueOrDefault(tag) ?? 0);
}
