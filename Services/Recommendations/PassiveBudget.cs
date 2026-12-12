using System;
using System.Globalization;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// How much of the purse a passive slot recommendation (forge, Kat) may ask the player to spend: at most
/// <see cref="PurseShare"/>, so coins are left for other tasks. An unknown purse counts as <see cref="AssumedPurse"/>.
/// </summary>
public static class PassiveBudget
{
    /// <summary>The share of the purse one recommendation may spend.</summary>
    public const double PurseShare = 0.5;

    /// <summary>The purse assumed while the real one is unknown, so the cap is half of it.</summary>
    public const long AssumedPurse = 10_000_000;

    /// <summary>
    /// What an item sold on the auction house loses to listing fee and claim tax, about (1% to 2.5% plus the fee); the
    /// repo has no exact constant, so this is the conservative end.
    /// </summary>
    public const double AuctionFee = 0.035;

    /// <summary>What a pick's output sells for after the auction fee or the Bazaar sell tax.</summary>
    public static double NetSellPrice(ForgePick pick) => NetSellPrice(pick, pick.SellPrice);

    /// <summary>
    /// The Bazaar's sell tax without the Bazaar Flipper reduction (1.25%; the order listener estimates with the reduced
    /// 1.125%), the conservative end.
    /// </summary>
    public const double BazaarSellTax = 0.0125;

    /// <summary><paramref name="sellPrice"/> after the auction fee or the Bazaar sell tax, wherever the pick sells.</summary>
    public static double NetSellPrice(ForgePick pick, double sellPrice)
        => sellPrice * (1 - (SellsOnAuction(pick) ? AuctionFee : BazaarSellTax));

    private static bool SellsOnAuction(ForgePick pick) => string.Equals(pick.SellsOn, "auction", StringComparison.OrdinalIgnoreCase);

    /// <summary>Coins the recommendation may spend: a share of the purse, of <see cref="AssumedPurse"/> when it is unknown.</summary>
    public static long Limit(RecommendationContext ctx) => (long)((ctx?.Purse ?? AssumedPurse) * PurseShare);

    /// <summary>"you spend 38.1M of your 76.8M purse (cap: 50%)", or "... (purse unknown, assuming 10M; cap: 50%)".</summary>
    public static string Describe(double spend, RecommendationContext ctx)
    {
        var amount = $"you spend {Coins(spend)}";
        var cap = $"cap: {Percent(PurseShare, 0)}";
        if (ctx?.Purse is not long purse)
            return $"{amount} (purse unknown, assuming {Coins(AssumedPurse)}; {cap})";
        return $"{amount} of your {Coins(purse)} purse ({cap})";
    }

    public static string Coins(double value) => SimpleTaskFormatProvider.FormatPriceShort(value);

    public static string Percent(double fraction, int decimals)
        => (fraction * 100).ToString(decimals == 0 ? "0" : "0." + new string('0', decimals), CultureInfo.InvariantCulture) + "%";

    /// <summary>"3 h", "45 min".</summary>
    public static string Duration(double seconds)
    {
        var span = TimeSpan.FromSeconds(seconds);
        if (span.TotalHours >= 48)
            return $"{span.TotalDays.ToString("0.#", CultureInfo.InvariantCulture)} d";
        if (span.TotalHours >= 1)
            return $"{span.TotalHours.ToString("0.#", CultureInfo.InvariantCulture)} h";
        return $"{Math.Max(1, Math.Round(span.TotalMinutes))} min";
    }
}
