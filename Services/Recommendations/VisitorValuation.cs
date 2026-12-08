using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>What accepting one visitor offer is worth, in coins. Unknown parts are null, never 0.</summary>
/// <param name="Offer">The offer that was valued.</param>
/// <param name="CopperValue">Copper reward in coins.</param>
/// <param name="RewardItemsValue">The priceable item rewards after the sell fee. Rewards without a price (see <paramref name="UnpricedRewards"/>) are not in it, so it is a lower bound.</param>
/// <param name="UnpricedRewards">Names of the rewards that have no price.</param>
/// <param name="Cost">The requested items at their price; null when one of them has no price (then <see cref="Profit"/> is null as well).</param>
/// <param name="UnpricedRequired">Names of the requested items that have no usable price.</param>
public sealed record VisitorValue(VisitorOffer Offer, double CopperValue, double RewardItemsValue, IReadOnlyList<string> UnpricedRewards,
    double? Cost, IReadOnlyList<string> UnpricedRequired)
{
    public double? Profit => Cost == null ? null : CopperValue + RewardItemsValue - Cost;
}

/// <summary>
/// Values visitor offers: copper reward times the coins per copper plus the priceable item rewards (minus the sell fee)
/// minus the price of the requested items. Item names come from the menu, so they are resolved to price tags here.
/// A requested item the player still has to buy (the menu said "Missing items to accept!", or does not say) costs the
/// bazaar instant-buy price, and a bazaar product without a buy offer has no price. An item the player already has
/// (the menu said "Click to give!") costs the market price it could be sold for, the value given up.
/// </summary>
public sealed class VisitorValuation(IReadOnlyDictionary<string, long> prices, IReadOnlyDictionary<string, long> buyPrices, double coinsPerCopper)
{
    /// <summary>Menu names whose tag is not the name in capitals with underscores. UNVERIFIED against the live item list.</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Enchanted Cocoa Beans"] = "ENCHANTED_COCOA",
        ["Mutant Nether Wart"] = "MUTANT_NETHER_STALK",
        ["Enchanted Nether Wart"] = "ENCHANTED_NETHER_STALK",
        ["Nether Wart"] = "NETHER_STALK",
        ["Enchanted Red Mushroom Block"] = "ENCHANTED_HUGE_MUSHROOM_2",
        ["Enchanted Brown Mushroom Block"] = "ENCHANTED_HUGE_MUSHROOM_1",
        ["Tasty Cheese"] = "CHEESE_FUEL",
        ["Enchanted Lily Pad"] = "ENCHANTED_WATER_LILY",
    };

    /// <summary>The readable-name map of a price list, built once per list (a context shares one list between all its evaluations).</summary>
    private static readonly ConditionalWeakTable<IReadOnlyDictionary<string, long>, Dictionary<string, string>> ReadableMaps = new();

    public VisitorValue Value(VisitorOffer offer)
    {
        var buy = offer.CanAccept != true;
        var required = offer.Required.Select(i => (Item: i, Price: RequiredPrice(i.Name, buy))).ToList();
        var rewards = offer.RewardItems.Select(i => (Item: i, Price: RewardPrice(i.Name))).ToList();
        var unpricedRequired = required.Where(r => r.Price == null).Select(r => r.Item.Name).ToList();
        double? cost = unpricedRequired.Count > 0 ? null : required.Sum(r => r.Item.Count * r.Price!.Value);
        return new VisitorValue(offer, offer.Copper * coinsPerCopper, rewards.Sum(r => r.Item.Count * (r.Price ?? 0)),
            rewards.Where(r => r.Price == null).Select(r => r.Item.Name).ToList(), cost, unpricedRequired);
    }

    /// <summary>The price of a requested item: instant-buy when it has to be bought, else the market price it is worth.</summary>
    public double? RequiredPrice(string name, bool buy)
    {
        var tag = TagOf(name);
        if (tag == null)
            return null;
        if (buy && buyPrices.TryGetValue(tag, out var buyPrice))
            return buyPrice > 0 ? buyPrice : null;
        return MarketPrice(tag);
    }

    /// <summary>The coins a reward item sells for after the fee (bazaar tax for bazaar products, auction fee otherwise); null without a price.</summary>
    public double? RewardPrice(string name)
    {
        var tag = TagOf(name);
        var price = tag == null ? null : MarketPrice(tag);
        if (price == null)
            return null;
        return price * (1 - (buyPrices.ContainsKey(tag!) ? PassiveBudget.BazaarSellTax : PassiveBudget.AuctionFee));
    }

    private double? MarketPrice(string tag)
        => prices.TryGetValue(tag, out var price) && price > 0 ? price : null;

    /// <summary>The tag of a menu name whose tag is not its name in capitals with underscores, null for any other name.</summary>
    public static string? AliasOf(string name) => Aliases.GetValueOrDefault(name.Trim());

    /// <summary>The price tag a menu name stands for, null when none is known.</summary>
    public string? TagOf(string name)
    {
        if (AliasOf(name) is { } alias)
            return alias;
        var snake = name.Trim().ToUpperInvariant().Replace(' ', '_').Replace("'", "");
        if (prices.ContainsKey(snake) || buyPrices.ContainsKey(snake))
            return snake;
        return ReadableMaps.GetValue(prices, ReadableNames).GetValueOrDefault(name.Trim());
    }

    private static Dictionary<string, string> ReadableNames(IReadOnlyDictionary<string, long> prices)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in prices.Keys)
            result.TryAdd(TaskItemNames.Readable(tag), tag);
        return result;
    }
}
