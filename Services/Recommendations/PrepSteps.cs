using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The steps a newcomer must take before the task's own steps: gear known not to be owned and the consumables of the first
/// <see cref="NewcomerSupplyMinutes"/> minutes (a player who has not done the task yet should try it before stocking up).
/// A player who is doing the task now or has history with it (<c>Breakdown.Source == "player_data"</c>) gets none: that
/// shows they have the gear and know the consumables, and it also keeps the negative rates of player data costs out. What is
/// unknown (<see cref="RequiredItem.Owned"/> null) or already there produces nothing. Without a booster cookie the Bazaar
/// and the Auction House are only reachable in the Hub, so the step names the place and has no click.
/// </summary>
public static class PrepSteps
{
    private const string PlayerData = "player_data";

    /// <summary>How long the consumables a newcomer is told to buy last.</summary>
    public const int NewcomerSupplyMinutes = 15;

    public static List<GuideStep> For(TaskResult task, RecommendationContext ctx, IReadOnlySet<string> bazaarTags, bool doing)
    {
        var breakdown = task?.Breakdown;
        if (breakdown == null || doing || breakdown.Source == PlayerData)
            return [];
        var bazaar = bazaarTags ?? new HashSet<string>();
        var inHub = !PassiveSlotSteps.CookieActive(ctx);
        var steps = new List<GuideStep>();
        steps.AddRange((breakdown.RequiredItems ?? []).Where(i => i.Owned == false).Select(i => GetStep(i, bazaar, inHub)));
        steps.AddRange((breakdown.Costs ?? []).Where(c => !c.AccountingOnly && c.RatePerHour > 0 && !PseudoItems.IsPseudo(c.ItemTag))
            .Select(c => ConsumableStep(c, ctx, bazaar, inHub)));
        return steps;
    }

    /// <summary>The Bazaar's product ids from the task parameters; empty when they are unknown.</summary>
    public static HashSet<string> BazaarTags(TaskParams parameters)
        => parameters?.BazaarPrices?.Select(p => p.ProductId).Where(id => id != null).ToHashSet(StringComparer.Ordinal)
           ?? new HashSet<string>(StringComparer.Ordinal);

    private static GuideStep GetStep(RequiredItem item, IReadOnlySet<string> bazaar, bool inHub)
    {
        var name = MethodTask.RequiredItemLabel(item);
        var label = item.Placeable ? $"a {name} (if none is placed yet)" : name;
        if (item.Source != null)
            return SourceStep($"Get {label}: {item.Source.Text}", item.Source.Click, inHub);
        var onBazaar = bazaar.Contains(item.ItemTag);
        var market = onBazaar ? PurchaseMarkets.Bazaar : PurchaseMarkets.AuctionHouse;
        if (inHub)
            return Get($"Get {label} at the {(onBazaar ? "Bazaar" : "Auction House")} in the Hub", null, item, name, market);
        return Get($"Get {label}", onBazaar ? $"/bz {name}" : $"/ahs {name}", item, name, market);
    }

    /// <summary>
    /// A "Get X" step for one piece of gear (amount 1, so a buy order for it is counted like any other); the purchase
    /// carries the item's own name, never the placeable suffix of the text.
    /// </summary>
    private static GuideStep Get(string text, string onClick, RequiredItem item, string name, string market)
    {
        var step = Todo(text, onClick);
        step.Purchase = new StepPurchase { Tag = item.ItemTag, Name = name, Amount = 1, Market = market };
        return step;
    }

    /// <summary>A source's own click stays, except a Bazaar or Auction House command that does not work without a cookie.</summary>
    private static GuideStep SourceStep(string text, string click, bool inHub)
    {
        if (!inHub || !IsMarketCommand(click))
            return Todo(text, click);
        var place = click.StartsWith("/bz", StringComparison.Ordinal) ? "Bazaar" : "Auction House";
        return Todo(text.Contains("in the Hub", StringComparison.Ordinal) ? text : $"{text} (the {place} is in the Hub)", null);
    }

    private static bool IsMarketCommand(string click)
        => click != null && (click.StartsWith("/bz", StringComparison.Ordinal) || click.StartsWith("/ahs", StringComparison.Ordinal));

    /// <summary>
    /// Done once the inventory or the sacks hold any: bags and storage are not seen and the sack ledger is a lower bound,
    /// so a part of the amount proves nothing is missing.
    /// A need below 1 in <see cref="NewcomerSupplyMinutes"/> is just "have one".
    /// </summary>
    private static GuideStep ConsumableStep(DropInfo cost, RecommendationContext ctx, IReadOnlySet<string> bazaar, bool inHub)
    {
        var name = ReadableName(cost);
        var need = SupplyNeed(cost.RatePerHour);
        var step = Consumable(cost, name, need, bazaar.Contains(cost.ItemTag), inHub);
        if (InInventory(ctx, cost.ItemTag) >= 1)
            step.Status = GuideStepStatus.Done;
        return step;
    }

    /// <summary>Items used up in <see cref="NewcomerSupplyMinutes"/> at <paramref name="ratePerHour"/>.</summary>
    internal static double SupplyNeed(double ratePerHour) => ratePerHour * NewcomerSupplyMinutes / 60;

    private static GuideStep Consumable(DropInfo cost, string name, double need, bool onBazaar, bool inHub)
    {
        var count = (int)Math.Ceiling(need);
        if (need < 1 || !onBazaar)
            return Todo($"Have {count}× {name} ready", null);
        var text = $"Buy {count}× {name} (enough for {NewcomerSupplyMinutes} minutes)";
        if (inHub)
            return Buy($"{text} at the Bazaar in the Hub", null, cost.ItemTag, name, count);
        return Buy(text, $"/bz {name}", cost.ItemTag, name, count);
    }

    private static GuideStep Buy(string text, string onClick, string tag, string name, int count)
    {
        var step = Todo(text, onClick);
        step.Purchase = new StepPurchase { Tag = tag, Name = name, Amount = count, Market = PurchaseMarkets.Bazaar };
        return step;
    }

    private static string ReadableName(DropInfo drop)
        => string.IsNullOrEmpty(drop.Name) || drop.Name == drop.ItemTag ? TaskItemNames.Readable(drop.ItemTag) : drop.Name;

    /// <summary>Items of the tag in the inventory and the sack ledger; storage and bags are not known.</summary>
    private static long InInventory(RecommendationContext ctx, string tag)
        => tag == null ? 0 : PassiveSlotSteps.InventoryCounts(ctx.State).GetValueOrDefault(tag);

    private static GuideStep Todo(string text, string onClick) => new() { Text = text, OnClick = onClick, Status = GuideStepStatus.Todo };
}
