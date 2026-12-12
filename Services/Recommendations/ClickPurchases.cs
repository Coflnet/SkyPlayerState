using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Purchase info for task steps that only carry a <c>/bz &lt;name&gt;</c> click (composter, task steps): the tag is found
/// from the in-game name through the items-names api. Without a known tag there is no purchase, the click stays.
/// </summary>
internal static class ClickPurchases
{
    private const string BazaarPrefix = "/bz ";

    private sealed record Built(List<Coflnet.Sky.Bazaar.Client.Model.ItemPrice> Bazaar, IReadOnlyDictionary<string, string> Map);

    /// <summary>Per names dictionary (a new one per refresh), so the map is built once per refresh and not per evaluation.</summary>
    private static readonly ConditionalWeakTable<Dictionary<string, string>, Built> Maps = new();

    /// <summary>
    /// In-game name (any case) to item tag. Several tags can share a display name; the one sold on the Bazaar wins (the
    /// click is /bz), else the first. Built once per names and prices refresh.
    /// </summary>
    public static IReadOnlyDictionary<string, string> TagsByName(TaskParams parameters)
    {
        var names = parameters?.Names;
        if (names == null)
            return new Dictionary<string, string>();
        if (Maps.TryGetValue(names, out var built) && ReferenceEquals(built.Bazaar, parameters.BazaarPrices))
            return built.Map;
        built = new Built(parameters.BazaarPrices, Build(names, parameters.BazaarPrices));
        Maps.AddOrUpdate(names, built);
        return built.Map;
    }

    private static Dictionary<string, string> Build(Dictionary<string, string> names, List<Coflnet.Sky.Bazaar.Client.Model.ItemPrice> prices)
    {
        var bazaar = prices?.Select(p => p.ProductId).ToHashSet() ?? [];
        return names.Where(n => !string.IsNullOrEmpty(n.Value))
            .GroupBy(n => n.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (g.FirstOrDefault(n => bazaar.Contains(n.Key)).Key ?? g.First().Key), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The Bazaar purchase of a <c>/bz name</c> click (no amount: the step names none), null for any other click or an unknown name.</summary>
    public static StepPurchase For(string click, IReadOnlyDictionary<string, string> tags)
    {
        if (click == null || !click.StartsWith(BazaarPrefix, StringComparison.Ordinal) || click.Length == BazaarPrefix.Length)
            return null;
        var name = click[BazaarPrefix.Length..];
        if (!tags.TryGetValue(name, out var tag))
            return null;
        return new StepPurchase { Tag = tag, Name = name, Amount = null, Market = PurchaseMarkets.Bazaar };
    }
}
