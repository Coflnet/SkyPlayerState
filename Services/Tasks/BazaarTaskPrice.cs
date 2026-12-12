namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The price task valuation uses for a bazaar product (user decisions 2026-12-08): 70% of the 7-day median sell-offer
/// price plus 30% of the current instant-sell (buy-order) price, never above <see cref="MaxInstaSellMultiple"/> times the
/// instant-sell price, and never above <see cref="MaxSackInstaSellMultiple"/> times it for an item the sacks hold
/// (<see cref="SackItems"/>): sack contents are usually instant-sold. Bazaar terms: a sell offer is what a seller lists
/// at (the instant-buy price, <c>ItemPrice.BuyPrice</c>), a buy order what buyers bid (the instant-sell price,
/// <c>ItemPrice.SellPrice</c>). The median keeps one listing from moving a task, the caps keep thin or wide-spread
/// products near what selling them really brings.
/// <para>
/// Fallbacks: without a 7-day median the current sell-offer price stands in for it; without any sell-offer price the
/// current instant-sell price alone; without an instant-sell price the sell-offer reference alone (uncapped, there is
/// nothing to cap against); with neither 0 (the caller then uses the auction clean price).
/// </para>
/// The same price values gains and costs (bait, keys, eyes): it sits between the two sides of the book, so a cost is not
/// understated against the gain it buys.
/// </summary>
public static class BazaarTaskPrice
{
    public const double SellOfferWeight = 0.7;
    public const double InstaSellWeight = 0.3;
    public const double MaxInstaSellMultiple = 2.0;
    public const double MaxSackInstaSellMultiple = 1.2;

    /// <param name="sellOfferMedian">7-day median sell-offer price, null or non-positive when unknown.</param>
    /// <param name="currentSellOffer">Current sell-offer (instant-buy) price, 0 without sell offers.</param>
    /// <param name="currentInstaSell">Current instant-sell (buy-order) price, 0 without buy orders.</param>
    /// <param name="isSackItem">True for an item the sacks hold (<see cref="SackItems"/>).</param>
    public static double Of(double? sellOfferMedian, double currentSellOffer, double currentInstaSell, bool isSackItem = false)
    {
        var sellOffer = sellOfferMedian > 0 ? sellOfferMedian.Value : currentSellOffer;
        if (sellOffer <= 0)
            return currentInstaSell > 0 ? currentInstaSell : 0;
        if (currentInstaSell <= 0)
            return sellOffer;
        var weighted = SellOfferWeight * sellOffer + InstaSellWeight * currentInstaSell;
        return System.Math.Min(weighted, CapMultiple(isSackItem) * currentInstaSell);
    }

    public static double CapMultiple(bool isSackItem) => isSackItem ? MaxSackInstaSellMultiple : MaxInstaSellMultiple;
}
