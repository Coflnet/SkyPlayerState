using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The player's Bazaar buy orders for one item (<see cref="StateObject.BazaarOffers"/>, from chat and the orders menu):
/// items still unfilled on open orders, the size of those orders, and filled items not claimed yet (on any order).
/// Orders match by item tag, or by name (case-insensitive, colours stripped) when the order's tag is unknown. An order
/// is open while it is not expired, not closed and younger than <see cref="MaxOrderAge"/>: Hypixel expires orders after
/// 7 days without a chat line, and a cancel whose refund did not match leaves an order behind.
/// </summary>
public readonly record struct BuyOrderTotals(int Unfilled, int Ordered, int Unclaimed)
{
    public static readonly TimeSpan MaxOrderAge = TimeSpan.FromDays(7);

    public bool Any => Unfilled > 0 || Unclaimed > 0;

    public static BuyOrderTotals For(StateObject state, string tag, string name, DateTime now)
    {
        var orders = BuyOrders(state).Where(o => Matches(o, tag, name)).ToList();
        var filling = orders.Where(o => IsFilling(o, now)).ToList();
        return new BuyOrderTotals(
            Clamp(filling.Sum(o => o.Amount - o.FilledAmount)),
            Clamp(filling.Sum(o => o.Amount)),
            Clamp(orders.Sum(UnclaimedOf)));
    }

    /// <summary>
    /// Per item tag of <paramref name="required"/>, what the orders bring in: unfilled on open orders plus filled but
    /// unclaimed, at most the required count. Budget math counts these as stock, so placing the orders the advisor asked
    /// for does not change its pick. An order bigger than the requirement was not placed for it (a flip order) and does
    /// not count; orders without a tag are left out.
    /// </summary>
    public static Dictionary<string, int> IncomingByTag(StateObject state, DateTime now, IReadOnlyDictionary<string, int> required)
        => BuyOrders(state).Where(o => !string.IsNullOrEmpty(o.ItemTag) && o.Amount <= required.GetValueOrDefault(o.ItemTag))
            .GroupBy(o => o.ItemTag)
            .ToDictionary(g => g.Key, g => Math.Min(required[g.Key], Clamp(g.Sum(o => Incoming(o, now)))));

    /// <summary>
    /// Filled items of the item's buy orders: every order still listed plus those closed at or after
    /// <paramref name="since"/> (claiming a whole order or cancelling one moves it to the closed orders), claimed or not.
    /// The difference of two readings with the same <paramref name="since"/> is what filled in between.
    /// </summary>
    public static long FilledSince(StateObject state, string tag, string name, DateTime since)
        => BuyOrders(state).Concat(ClosedSince(state, since))
            .DistinctBy(o => (o.Created, o.ItemName, o.Amount))
            .Where(o => Matches(o, tag, name))
            .Sum(o => o.FilledAmount);

    /// <summary>In-game name to tag, from the orders that know both.</summary>
    public static IEnumerable<(string Name, string Tag)> NamedTags(StateObject state)
        => BuyOrders(state).Where(o => !string.IsNullOrEmpty(o.ItemTag) && !string.IsNullOrWhiteSpace(o.ItemName))
            .Select(o => (Plain(o.ItemName), o.ItemTag));

    private static IEnumerable<Offer> BuyOrders(StateObject state) => (state?.BazaarOffers ?? []).Where(o => o != null && !o.IsSell);

    private static IEnumerable<Offer> ClosedSince(StateObject state, DateTime since)
        => (state?.ClosedBazaarOffers ?? []).Where(o => o != null && !o.IsSell && o.ClosedAt >= since);

    private static long Incoming(Offer order, DateTime now) => (IsFilling(order, now) ? order.Amount - order.FilledAmount : 0) + UnclaimedOf(order);

    /// <summary>Can still fill: not expired, closed or older than <see cref="MaxOrderAge"/>, and not full.</summary>
    private static bool IsFilling(Offer order, DateTime now)
        => !order.IsExpired && order.ClosedAt == null && order.Created >= now - MaxOrderAge && order.Amount > order.FilledAmount;

    private static long UnclaimedOf(Offer order) => Math.Max(0, order.FilledAmount - (order.ClaimedAmount ?? 0));

    private static bool Matches(Offer order, string tag, string name)
    {
        if (!string.IsNullOrEmpty(order.ItemTag) && !string.IsNullOrEmpty(tag))
            return string.Equals(order.ItemTag, tag, StringComparison.Ordinal);
        return !string.IsNullOrWhiteSpace(name) && string.Equals(Plain(order.ItemName), name.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    internal static string Plain(string name) => name == null ? null : MenuTitleNormalizer.StripColors(name).Trim();

    private static int Clamp(long value) => (int)Math.Clamp(value, 0, int.MaxValue);
}
