using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The hover text of a forge or Kat recommendation (<see cref="Recommendation.Summary"/>, shown as the hover of the HUD
/// title): input cost, output price, profit, the risk and what the player spends against the purse. At most
/// <see cref="MaxLines"/> lines; lines whose data is unknown are left out.
/// </summary>
public static class PassiveSummary
{
    public const int MaxLines = 8;
    private const string Red = "§c";

    /// <param name="reservedLines">Lines the caller appends afterwards (the sacks hint), so the total stays within <see cref="MaxLines"/>.</param>
    public static string Forge(IReadOnlyList<PassiveSlotSteps.SlotShare> shares, RecommendationContext ctx, bool riskyAllowed, int reservedLines = 0)
    {
        var lines = ForgePickLines(shares[0].Pick, riskyAllowed);
        var plan = $"Plan: {SlotsText(shares)}, {PassiveBudget.Describe(shares.Sum(s => s.BuyCost), ctx)}";
        var others = shares.Skip(1).Select(s => $"Also {s.Slots}× {s.Pick.ItemName}: profit {Profit(s.Pick)} per craft");
        lines.AddRange(others.Take(Math.Max(0, MaxLines - reservedLines - lines.Count - 1)));
        lines.Add(plan);
        return string.Join("\n", lines);
    }

    public static string Kat(KatPick kat, double spend, bool petOwned, RecommendationContext ctx, bool riskyAllowed)
    {
        var upgraded = kat.PurchaseCost + kat.MaterialCost + kat.UpgradeCost + kat.Profit;
        var cost = kat.PurchaseCost + kat.MaterialCost + kat.UpgradeCost;
        var lines = new List<string>
        {
            $"Pet: {(petOwned ? "already in your inventory" : PassiveBudget.Coins(kat.PurchaseCost) + " on the auction house")}",
            $"Materials {PassiveBudget.Coins(kat.MaterialCost)} + Kat fee {PassiveBudget.Coins(kat.UpgradeCost)}",
            $"Upgraded pet is worth ~{PassiveBudget.Coins(upgraded)}",
            $"Profit {PassiveBudget.Coins(kat.Profit)}{MarginText(kat.Profit, cost)}{(kat.Hours > 0 ? ", ready in " + PassiveBudget.Duration(kat.Hours * 3600) : "")}",
        };
        AddRisk(lines, PickRisk.Reasons(kat), riskyAllowed);
        lines.Add($"Plan: {PassiveBudget.Describe(spend, ctx)}");
        return string.Join("\n", lines);
    }

    private static List<string> ForgePickLines(ForgePick pick, bool riskyAllowed)
    {
        var lines = new List<string>();
        if (pick.Ingredients.Count > 0)
            lines.Add($"Per craft: {IngredientsText(pick)}");
        if (pick.SellPrice > 0)
            lines.Add($"Sells for {PassiveBudget.Coins(pick.SellPrice)} each ({pick.SellsOn ?? "market"}, ~{PickRisk.Number(pick.VolumePerDay)}/day)");
        if (UsualPriceLine(pick) is { } usual)
            lines.Add(usual);
        var profit = PassiveBudget.NetSellPrice(pick) - pick.CraftCost;
        lines.Add($"Profit {Profit(pick)} per craft{MarginText(profit, pick.CraftCost)}, ready in {PassiveBudget.Duration(pick.DurationSeconds)}");
        AddRisk(lines, PickRisk.Reasons(pick), riskyAllowed);
        return lines;
    }

    /// <summary>
    /// "Price adjusted: 25% above its usual 960K, margin there 7.5%" when the risk check counted the sale at the usual
    /// price (<see cref="PickRisk.UsualPriceMargin"/>); null otherwise.
    /// </summary>
    private static string UsualPriceLine(ForgePick pick)
    {
        if (PickRisk.UsualPriceMargin(pick) is not double margin)
            return null;
        var deviation = PassiveBudget.Percent(PickRisk.Deviation(pick), 0);
        return $"Price adjusted: {deviation} above its usual {PassiveBudget.Coins(pick.MedianPrice)}, margin there {PassiveBudget.Percent(margin, 1)}";
    }

    private static string IngredientsText(ForgePick pick)
    {
        var parts = pick.Ingredients.Select(i => $"{i.Count}× {i.Name ?? TaskItemNames.Readable(i.ItemId)}{(i.Cost > 0 ? $" ({PassiveBudget.Coins(i.Cost)})" : "")}");
        var total = pick.CraftCost > 0 ? $" = {PassiveBudget.Coins(pick.CraftCost)}" : "";
        return string.Join(" + ", parts) + total;
    }

    private static void AddRisk(List<string> lines, List<string> reasons, bool riskyAllowed)
    {
        if (reasons.Count > 0 && riskyAllowed)
            lines.Add($"{Red}Risky: {string.Join("; ", reasons)}");
    }

    private static string SlotsText(IReadOnlyList<PassiveSlotSteps.SlotShare> shares)
    {
        var slots = shares.Sum(s => s.Slots);
        return $"{slots} slot{(slots == 1 ? "" : "s")}";
    }

    private static string MarginText(double profit, double cost) => cost > 0 ? $" ({PassiveBudget.Percent(profit / cost, 1)})" : "";

    /// <summary>The profit of one craft after the auction fee, "unknown" without prices.</summary>
    private static string Profit(ForgePick pick)
        => pick.SellPrice > 0 && pick.CraftCost > 0 ? PassiveBudget.Coins(PassiveBudget.NetSellPrice(pick) - pick.CraftCost) : "unknown";
}
