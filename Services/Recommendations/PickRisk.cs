using System;
using System.Collections.Generic;
using System.Globalization;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Which forge and Kat picks are risky, and why. Risky picks are only suggested when the player turned on the
/// <see cref="PassiveSlotProvider.RiskyPicks"/> kind. Rule, from the fields SkyCrafts reports:
/// <list type="bullet">
/// <item>margin (sell price after the auction fee or the Bazaar sell tax, minus craft cost, over craft cost) below <see cref="MinMargin"/>: a small price move wipes out the profit;</item>
/// <item>forge only: the output sells fewer than <see cref="MinVolumePerDay"/> per day: the player may not find a buyer;</item>
/// <item>forge only: the sell price is more than <see cref="MaxPriceDeviation"/> away from the item's median price (a spike
/// that is likely to revert, or a crash). The pick is then evaluated again at the usual price (<see cref="UsualPriceMargin"/>:
/// it sells at the lower of current and median price) and is only risky when the margin there is below
/// <see cref="MinMargin"/>. Below the median the current price is the lower one, so only the normal margin counts. The
/// ingredients have no median in SkyCrafts' data, so their cost stays at the current price.</item>
/// </list>
/// A pick without a sell price or craft cost is never called risky, and the price deviation is not applied without a
/// median. A volume of 0 IS applied: nothing sells per day, which is the thinnest market there is.
/// Kat has no volume or median (the task assumes a volume of 2), so only the margin counts there.
/// </summary>
public static class PickRisk
{
    public const double MinMargin = 0.05;
    public const double MinVolumePerDay = 5;
    public const double MaxPriceDeviation = 0.10;

    public static List<string> Reasons(ForgePick pick)
    {
        var reasons = new List<string>();
        if (pick == null || pick.CraftCost <= 0 || pick.SellPrice <= 0)
            return reasons;
        var margin = Margin(pick, pick.SellPrice);
        AddMargin(reasons, margin);
        if (pick.VolumePerDay < MinVolumePerDay)
            reasons.Add($"only ~{Number(pick.VolumePerDay)} sell per day");
        if (margin >= MinMargin && UsualPriceMargin(pick) is double usual && usual < MinMargin)
            reasons.Add($"sell price is {PassiveBudget.Percent(Deviation(pick), 0)} above its usual price, where the margin is only {PassiveBudget.Percent(usual, 1)}");
        return reasons;
    }

    public static List<string> Reasons(KatPick pick)
    {
        var reasons = new List<string>();
        var cost = pick == null ? 0 : pick.PurchaseCost + pick.MaterialCost + pick.UpgradeCost;
        if (cost > 0)
            AddMargin(reasons, pick.Profit / cost);
        return reasons;
    }

    /// <summary>
    /// The margin at the usual price when the sell price is more than <see cref="MaxPriceDeviation"/> above the median
    /// (the sale is counted at the median); null when nothing is adjusted: no prices, no median, within the band, or
    /// below the median (the current price is then the lower one and the normal margin applies).
    /// </summary>
    public static double? UsualPriceMargin(ForgePick pick)
    {
        if (pick == null || pick.CraftCost <= 0 || pick.SellPrice <= 0 || pick.MedianPrice <= 0)
            return null;
        if (Deviation(pick) <= MaxPriceDeviation)
            return null;
        return Margin(pick, pick.MedianPrice);
    }

    /// <summary>How far the sell price is from the median, as a signed share of the median; 0 without a median.</summary>
    public static double Deviation(ForgePick pick)
        => pick.MedianPrice > 0 ? (pick.SellPrice - pick.MedianPrice) / pick.MedianPrice : 0;

    private static double Margin(ForgePick pick, double sellPrice)
        => (PassiveBudget.NetSellPrice(pick, sellPrice) - pick.CraftCost) / pick.CraftCost;

    private static void AddMargin(List<string> reasons, double margin)
    {
        if (margin < MinMargin)
            reasons.Add($"margin is only {PassiveBudget.Percent(margin, 1)} (under {PassiveBudget.Percent(MinMargin, 0)})");
    }

    internal static string Number(double value) => value.ToString(value < 10 ? "0.#" : "0", CultureInfo.InvariantCulture);
}
