using System;
using System.Globalization;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// How much of the purse a passive slot recommendation (forge, Kat) may ask the player to spend: at most
/// <see cref="PurseShare"/>, so coins are left for other tasks. Unknown purse means no cap.
/// </summary>
public static class PassiveBudget
{
    /// <summary>The share of the purse one recommendation may spend.</summary>
    public const double PurseShare = 0.5;

    /// <summary>
    /// What an item sold on the auction house loses to listing fee and claim tax, about (1% to 2.5% plus the fee); the
    /// repo has no exact constant, so this is the conservative end.
    /// </summary>
    public const double AuctionFee = 0.035;

    /// <summary>What a pick's output sells for after the auction fee (the Bazaar price as it is).</summary>
    public static double NetSellPrice(ForgePick pick)
        => string.Equals(pick.SellsOn, "auction", StringComparison.OrdinalIgnoreCase) ? pick.SellPrice * (1 - AuctionFee) : pick.SellPrice;

    /// <summary>Coins the recommendation may spend, null (no cap) when the purse is unknown.</summary>
    public static long? Limit(RecommendationContext ctx) => ctx?.Purse is long purse ? (long)(purse * PurseShare) : null;

    /// <summary>"you spend 38.1M of your 76.8M purse (cap: 50%)", or the same with "purse unknown".</summary>
    public static string Describe(double spend, RecommendationContext ctx)
    {
        var amount = $"you spend {Coins(spend)}";
        if (ctx?.Purse is not long purse)
            return $"{amount} (purse unknown, no spending cap)";
        return $"{amount} of your {Coins(purse)} purse (cap: {Percent(PurseShare, 0)})";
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
