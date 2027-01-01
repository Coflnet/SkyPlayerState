using System;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Bazaar;

/// <summary>
/// The player's Bazaar sell tax as the menu to pick a price applied it. Chat only shows the total after tax and the mod
/// often uploads the confirm menu without the price, a wrong rate then registers a price far off the real one.
/// </summary>
public static class BazaarSellTax
{
    private const string PriceMenu = "At what price are you selling?";
    /// <summary>One Bazaar Flipper tier, assumed while no menu shows the real rate.</summary>
    private const double Default = 0.01125;
    /// <summary>1.25% without an upgrade, each of the two Bazaar Flipper tiers takes off 0.125% (Community Shop menu, see CommunityShopReadsAccountLimit).</summary>
    private static readonly double[] Rates = [0.0125, Default, 0.01];
    private const double Tolerance = 0.000625;
    /// <summary>Totals (tenths of coins) below this are rounded too coarsely to tell the rates apart.</summary>
    private const long MinTotal = 10_000;
    private static readonly Regex OptionRegex = new(
        @"Selling: §a([\d,]+)§7x\s+§7Unit price: §6([\d,.]+) coins\s+§7Total: §6([\d,.]+) coins", RegexOptions.CultureInvariant);

    public static double FromRecentViews(StateObject state)
    {
        var option = state.RecentViews.Reverse().Where(v => v.Name == PriceMenu).Take(1).SelectMany(v => v.Items)
            .Select(i => OptionRegex.Match(i?.Description ?? "")).FirstOrDefault(m => m.Success && Coins(m, 3) >= MinTotal);
        if (option == null)
            return Default;
        var beforeTax = Coins(option, 1) / 10d * Coins(option, 2);
        var shown = 1 - Coins(option, 3) / beforeTax;
        return Rates.Where(rate => Math.Abs(rate - shown) < Tolerance).DefaultIfEmpty(Default).First();
    }

    private static long Coins(Match match, int group) => BazaarOrderListener.ParseCoins(match.Groups[group].Value);
}
