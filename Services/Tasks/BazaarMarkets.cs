using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Coflnet.Sky.Bazaar.Client.Model;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>One bazaar product's instant-sell price and how many units buyers took in the last 7 days.</summary>
/// <param name="InstaSell">Current instant-sell (buy-order) price, 0 without buy orders.</param>
/// <param name="WeeklyInstaBuys">
/// Units bought in the last 7 days (SkyBazaar <c>DailyBuyVolume</c> x 7, from Hypixel's <c>buyMovingWeek</c>): the demand
/// that fills sell offers.
/// </param>
public record BazaarMarket(double InstaSell, long WeeklyInstaBuys);

/// <summary>
/// The bazaar market data of a merged price lookup, kept next to it so the estimator (which only receives the
/// <see cref="PriceSet.Prices"/> dictionary) can read it without another parameter through every call: the lookup is
/// attached to that dictionary instance when the set is built. A dictionary built elsewhere (tests, fixtures) has none.
/// </summary>
public static class BazaarMarkets
{
    private static readonly IReadOnlyDictionary<string, BazaarMarket> Empty = new Dictionary<string, BazaarMarket>();
    private static readonly ConditionalWeakTable<Dictionary<string, double>, IReadOnlyDictionary<string, BazaarMarket>> ByPrices = new();

    public static Dictionary<string, BazaarMarket> From(IEnumerable<ItemPrice> bazaar)
    {
        var result = new Dictionary<string, BazaarMarket>();
        foreach (var item in bazaar ?? [])
        {
            if (item?.ProductId != null)
                result[item.ProductId] = new BazaarMarket(item.SellPrice > 0 ? item.SellPrice : 0, (long)item.DailyBuyVolume * 7);
        }
        return result;
    }

    public static void Attach(Dictionary<string, double> prices, IReadOnlyDictionary<string, BazaarMarket> market)
        => ByPrices.AddOrUpdate(prices, market);

    /// <summary>The market data attached to <paramref name="prices"/>, empty when none is.</summary>
    public static IReadOnlyDictionary<string, BazaarMarket> Of(Dictionary<string, double>? prices)
        => prices != null && ByPrices.TryGetValue(prices, out var market) ? market : Empty;
}
