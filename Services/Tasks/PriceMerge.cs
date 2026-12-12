using System.Collections.Generic;
using Coflnet.Sky.Bazaar.Client.Model;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The one place that merges bazaar and clean (auction) prices into the lookup used for valuing items.
/// A bazaar product is valued at <see cref="BazaarTaskPrice"/> (70% 7-day median sell offer, 30% current instant-sell,
/// capped at 2x the instant-sell price, 1.2x for sack items) when that is positive, clean prices only fill tags the bazaar has no price for, and the
/// <see cref="VanillaPriceOverrides"/> blacklist is valued at the NPC sell price whatever the market says.
/// </summary>
public static class PriceMerge
{
    /// <param name="bazaar">Current bazaar prices.</param>
    /// <param name="clean">Auction clean prices.</param>
    /// <param name="copperValue">Coins per copper.</param>
    /// <param name="sellOfferMedians">7-day median sell-offer price per product (<see cref="BazaarWeeklyMedians"/>), null when unknown.</param>
    /// <param name="npcSellPrices">NPC sell prices of the blacklist (<see cref="NpcSellPrices"/>), null for the fallbacks.</param>
    public static Dictionary<string, double> Merge(IEnumerable<ItemPrice> bazaar,
        IReadOnlyDictionary<string, double> clean, double copperValue,
        IReadOnlyDictionary<string, double>? sellOfferMedians = null, IReadOnlyDictionary<string, double>? npcSellPrices = null)
    {
        var prices = new Dictionary<string, double>();
        AddBazaar(prices, bazaar, sellOfferMedians);
        AddCleanForMissing(prices, clean);
        VanillaPriceOverrides.Apply(prices, npcSellPrices);
        // copper is no market item: value it from the SkyMart derivation
        prices[PseudoItems.COPPER] = copperValue;
        // kill coins are coins: 1 each, so the published drop line shows their contribution
        prices[PseudoItems.KILL_COINS] = 1;
        return prices;
    }

    private static void AddBazaar(Dictionary<string, double> prices, IEnumerable<ItemPrice> bazaar,
        IReadOnlyDictionary<string, double>? sellOfferMedians)
    {
        if (bazaar == null)
            return;
        foreach (var item in bazaar)
        {
            if (item?.ProductId == null)
                continue;
            var price = BazaarTaskPrice.Of(MedianOf(item.ProductId, sellOfferMedians), item.BuyPrice, item.SellPrice, SackItems.Contains(item.ProductId));
            // a product without any order comes as 0, which would value the item as worthless
            if (price > 0)
                prices[item.ProductId] = price;
        }
    }

    private static double? MedianOf(string productId, IReadOnlyDictionary<string, double>? sellOfferMedians)
        => sellOfferMedians != null && sellOfferMedians.TryGetValue(productId, out var median) ? median : null;

    private static void AddCleanForMissing(Dictionary<string, double> prices, IReadOnlyDictionary<string, double> clean)
    {
        if (clean == null)
            return;
        foreach (var item in clean)
        {
            if (item.Value > 0 && !prices.ContainsKey(item.Key))
                prices[item.Key] = item.Value;
        }
    }
}
