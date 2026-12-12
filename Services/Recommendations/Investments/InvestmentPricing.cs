using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Prices, names and ownership for investment options, from what the context already holds: the cached clean prices
/// (bazaar and lowest BIN by tag, <see cref="RecommendationContext.Prices"/>), the task parameters' item names and owned tags
/// (<see cref="TaskParams.OwnedItemTags"/>), and the worn gear and inventory tools of the state.
/// </summary>
public sealed class InvestmentPricing
{
    private readonly IReadOnlyDictionary<string, long> prices;
    private readonly IReadOnlyDictionary<string, string> names;
    private readonly HashSet<string> owned;
    private readonly IReadOnlyDictionary<string, long> buyPrices;

    public InvestmentPricing(IReadOnlyDictionary<string, long>? prices, IReadOnlyDictionary<string, string>? names, IEnumerable<string> owned,
        bool incomplete = false, IReadOnlyDictionary<string, long>? buyPrices = null)
    {
        this.prices = prices ?? new Dictionary<string, long>();
        this.names = names ?? new Dictionary<string, string>();
        this.owned = new HashSet<string>(owned.Where(t => !string.IsNullOrEmpty(t)), StringComparer.OrdinalIgnoreCase);
        Incomplete = incomplete;
        this.buyPrices = buyPrices ?? new Dictionary<string, long>();
    }

    /// <summary>Storage coverage is incomplete (<see cref="TaskParams.OwnedItemsIncomplete"/>): an item may be owned without showing up.</summary>
    public bool Incomplete { get; }

    public static async Task<InvestmentPricing> For(RecommendationContext ctx)
        => For(ctx, await ctx.TaskParams());

    internal static InvestmentPricing For(RecommendationContext ctx, TaskParams? parameters)
        => new(ctx.Prices, parameters?.Names, OwnedTags(ctx, parameters), parameters?.OwnedItemsIncomplete ?? true, ctx.BuyPrices);

    private static IEnumerable<string> OwnedTags(RecommendationContext ctx, TaskParams? parameters)
    {
        var gear = ctx.Info?.CurrentGear;
        var worn = gear?.Slots?.Values.Select(p => p.Tag) ?? [];
        var tools = gear?.ToolCandidates?.Select(p => p.Tag) ?? [];
        return (parameters?.OwnedItemTags ?? []).Concat(worn).Concat(tools);
    }

    /// <summary>Named equipment or an upgrade already counted as its base by the task snapshot.</summary>
    public bool Owns(string tag) => owned.Contains(tag);

    /// <summary>The clean price of one item, null when unknown or not positive.</summary>
    public double? Price(string tag) => tag != null && prices.TryGetValue(tag, out var price) && price > 0 ? price : null;

    /// <summary>What the player can buy now. A Bazaar item with no offer has no buy price.</summary>
    public double? BuyPrice(string tag) => buyPrices.ContainsKey(tag) ? BazaarBuyPrice(tag) : Price(tag);

    public double? BazaarBuyPrice(string tag) => buyPrices.TryGetValue(tag, out var price) && price > 0 ? price : null;

    /// <summary>The item list's name, else <paramref name="fallback"/> (e.g. a gear profile's name), else one made from the tag.</summary>
    public string Name(string tag, string? fallback = null)
    {
        if (tag != null && names.TryGetValue(tag, out var name) && !string.IsNullOrEmpty(name))
            return name;
        return string.IsNullOrEmpty(fallback) ? MinionCollectText.ItemName(tag ?? "") : fallback;
    }

    /// <summary>The total of the given prices, null when any of them is unknown.</summary>
    public static double? Total(IEnumerable<double?> parts)
    {
        double total = 0;
        foreach (var part in parts)
        {
            if (part is not { } value)
                return null;
            total += value;
        }
        return total;
    }

    public RequiredItem Item(string tag, string reason, double? price, string? name = null) => new()
    {
        ItemTag = tag,
        Name = Name(tag, name),
        Reason = reason,
        EstimatedPrice = price is { } p ? (long)Math.Round(p) : 0,
        Owned = Incomplete ? null : false
    };
}

/// <summary>The order of investment options: shortest payback first (unknown last), then the bigger gain, then the id.</summary>
public static class InvestmentRanking
{
    public static IEnumerable<InvestmentOption> Order(IEnumerable<InvestmentOption> options)
        => options.OrderBy(o => PaybackCalculator.Of(o).Hours ?? double.MaxValue)
            .ThenByDescending(o => o.DeltaCoinsPerHour ?? double.MinValue)
            .ThenBy(o => o.Id, StringComparer.Ordinal);

    internal static IEnumerable<InvestmentOption> TakeVisible(IEnumerable<InvestmentOption> options, string kind,
        RecommendationContext ctx, int limit)
        => ctx.TakeVisible(Order(options), kind, o => o.Id, limit);
}
