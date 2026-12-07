using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>An item the player holds that they sold on the Bazaar before and have no sell offer for yet.</summary>
public readonly record struct SellableGoods(string Tag, string Name, int Count);

/// <summary>
/// What <see cref="StateObject.BazaarOffers"/> says about the player's Bazaar order slots. State only, no store read.
/// </summary>
public static class BazaarSlots
{
    /// <summary>Order slots every player starts with.</summary>
    public const int BaseOrderLimit = 14;
    /// <summary>Order slots with the Community Shop upgrade at Elizabeth (two week wait).</summary>
    public const int UpgradedOrderLimit = 21;

    /// <summary>
    /// The limit assumed while nothing shows otherwise: most players have the upgrade. UNVERIFIED per player: no menu sample
    /// (Your Bazaar Orders, Order options, the "Manage Orders" lore "You have N other orders", up to 20 seen) states the limit
    /// or the upgrade, see <see cref="ExtractedInfo.ObservedBazaarOrderLimit"/>. The count of open orders
    /// raises the limit when it is exceeded (<see cref="LimitFor"/>), so a wrong assumption never reports more than 100% use.
    /// </summary>
    public const int AssumedOrderLimit = UpgradedOrderLimit;

    /// <summary>Menu-made orders are stamped up to one row apart after the menu's own time.</summary>
    private static readonly TimeSpan MenuStampTolerance = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Orders occupying a slot: listed and not closed, and one of: in the latest orders menu (stamped at or before
    /// <see cref="StateObject.BazaarObservedAt"/>, whatever its age: a menu-only order is stamped when first seen), flagged
    /// expired (kept until claimed), holding unclaimed fills, or younger than 7 days.
    /// </summary>
    public static IReadOnlyList<Offer> OpenOrders(StateObject state, DateTime now)
        => (state?.BazaarOffers ?? []).Where(o => o != null && IsOpen(o, state, now)).ToList();

    public static int LimitFor(int openOrders, int? knownLimit = null) => Math.Max(knownLimit ?? AssumedOrderLimit, openOrders);

    /// <summary>
    /// The observed limit; null while unknown, and also when it says 14 but more orders are open (the observation is outdated,
    /// the player has the upgrade now), so the 21 assumption applies again.
    /// </summary>
    public static int? KnownLimit(ExtractedInfo info, int openOrders)
    {
        var observed = info?.ObservedBazaarOrderLimit;
        return observed == BaseOrderLimit && openOrders > BaseOrderLimit ? null : observed;
    }

    /// <summary>
    /// The player is known to have only the base limit and has not got more orders open than that, so the upgrade at
    /// Elizabeth is still to buy. Once a parser writes the field this also needs a "bought, waiting" state (the upgrade
    /// takes two weeks), or the advice nags through the wait.
    /// </summary>
    public static bool NeedsLimitUpgrade(ExtractedInfo info, int openOrders)
        => KnownLimit(info, openOrders) == BaseOrderLimit;

    /// <summary>
    /// Inventory items the player has sold on the Bazaar before (their tag is on one of their own sell offers, open or
    /// recently closed: the only own-goods signal in state), largest stacks first. Left out: items with an open sell offer
    /// (matched by tag, or by name for chat-placed orders without a tag) and items with an open or unclaimed buy order,
    /// which the player is collecting, not selling.
    /// </summary>
    public static List<SellableGoods> Sellable(StateObject state, DateTime now)
    {
        var sold = SoldProducts(state);
        var open = OpenOrders(state, now);
        return (state?.Inventory ?? [])
            .Where(i => i?.Tag != null && i.Count > 0 && sold.ContainsKey(i.Tag))
            .GroupBy(i => i.Tag)
            .Select(g => new SellableGoods(g.Key, sold[g.Key], g.Sum(i => i.Count ?? 0)))
            .Where(g => !HasSellOffer(open, g) && !BuyOrderTotals.For(state, g.Tag, g.Name, now).Any)
            .OrderByDescending(g => g.Count)
            .ToList();
    }

    private static bool IsOpen(Offer order, StateObject state, DateTime now)
    {
        if (order.ClosedAt != null)
            return false;
        return order.IsExpired || order.Created >= now - BuyOrderTotals.MaxOrderAge
            || order.FilledAmount > (order.ClaimedAmount ?? 0) || InLatestMenu(order, state);
    }

    private static bool InLatestMenu(Offer order, StateObject state)
        => state.BazaarObservedAt != default && order.Created <= state.BazaarObservedAt + MenuStampTolerance;

    private static bool HasSellOffer(IReadOnlyList<Offer> open, SellableGoods goods)
        => open.Any(o => o.IsSell && Matches(o, goods));

    private static bool Matches(Offer order, SellableGoods goods)
    {
        if (!string.IsNullOrEmpty(order.ItemTag))
            return order.ItemTag == goods.Tag;
        return string.Equals(BuyOrderTotals.Plain(order.ItemName), goods.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> SoldProducts(StateObject state)
        => (state?.BazaarOffers ?? []).Concat(state?.ClosedBazaarOffers ?? [])
            .Where(o => o != null && o.IsSell && !string.IsNullOrEmpty(o.ItemTag))
            .GroupBy(o => o.ItemTag)
            .ToDictionary(g => g.Key, g => BuyOrderTotals.Plain(g.Select(o => o.ItemName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))) ?? g.Key);
}
