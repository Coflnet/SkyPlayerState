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
        if (breakdown == null || doing || task.HasPersonalHistory || breakdown.Source == PlayerData)
            return [];
        var bazaar = bazaarTags ?? new HashSet<string>();
        var inHub = !PassiveSlotSteps.CookieActive(ctx);
        var steps = new List<GuideStep>();
        steps.AddRange((breakdown.RequiredItems ?? []).Where(i => i.Owned == false).Select(i => GetStep(i, bazaar, inHub)));
        steps.AddRange(ConsumableSteps(breakdown.Costs ?? [], ctx, bazaar, inHub));
        return steps;
    }

    private static IEnumerable<GuideStep> ConsumableSteps(IEnumerable<DropInfo> costs, RecommendationContext ctx,
        IReadOnlySet<string> bazaar, bool inHub)
    {
        var supplies = costs.Where(c => !c.AccountingOnly && c.RatePerHour > 0 && !PseudoItems.IsPseudo(c.ItemTag)).ToList();
        if (supplies.Count == 0)
            yield break;
        var inventory = ctx.Inventory;
        var covered = new HashSet<string>();
        foreach (var cost in supplies)
        {
            if (covered.Contains(cost.ItemTag))
                continue;
            var alternatives = FishingEvidence.ConsumableAlternatives(cost.ItemTag);
            if (!alternatives.Any())
            {
                yield return ConsumableStep(cost, ctx, bazaar, inHub);
                continue;
            }

            covered.UnionWith(alternatives);
            var observed = supplies.Where(c => alternatives.Contains(c.ItemTag))
                .OrderByDescending(c => c.RatePerHour).ToList();
            var stocked = observed.FirstOrDefault(c => inventory.GetValueOrDefault(c.ItemTag) > 0);
            // A specific bait can be part of the method's catch rate. Only salts are freely interchangeable.
            var stockedTag = stocked?.ItemTag;
            if (stockedTag == null && FishingEvidence.Salts.Contains(cost.ItemTag))
                stockedTag = alternatives.FirstOrDefault(tag => inventory.GetValueOrDefault(tag) > 0);
            if (stockedTag != null)
            {
                var name = stocked == null ? TaskItemNames.Readable(stockedTag) : ReadableName(stocked);
                yield return new GuideStep { Text = $"Use your {name}", Status = GuideStepStatus.Done };
                continue;
            }

            // Community rates split usage between options. Favor the most used option, or reuse an existing order.
            var need = SupplyNeed(observed.Sum(c => c.RatePerHour));
            var pick = observed[0];
            if (observed.Count > 1)
                pick = observed.FirstOrDefault(c => bazaar.Contains(c.ItemTag)
                    && BuyOrderTotals.For(ctx.State, c.ItemTag, ReadableName(c), ctx.Now).Any) ?? pick;
            yield return Consumable(pick, need, bazaar.Contains(pick.ItemTag), inHub, ctx);
        }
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
        var step = Consumable(cost, SupplyNeed(cost.RatePerHour), bazaar.Contains(cost.ItemTag), inHub, ctx);
        if (cost.ItemTag != null && ctx.Inventory.GetValueOrDefault(cost.ItemTag) >= 1)
            step.Status = GuideStepStatus.Done;
        return step;
    }

    /// <summary>Items used up in <see cref="NewcomerSupplyMinutes"/> at <paramref name="ratePerHour"/>.</summary>
    internal static double SupplyNeed(double ratePerHour) => ratePerHour * NewcomerSupplyMinutes / 60;

    private static GuideStep Consumable(DropInfo cost, double need, bool onBazaar, bool inHub, RecommendationContext ctx)
    {
        var count = (int)Math.Ceiling(need);
        var name = ReadableName(cost);
        var buy = need >= 1 && onBazaar;
        var text = buy ? $"Buy {count}× {name} (enough for {NewcomerSupplyMinutes} minutes)" : $"Have {count}× {name} ready";
        var step = Todo(buy && inHub ? $"{text} at the Bazaar in the Hub" : text, buy && !inHub ? $"/bz {name}" : null);
        step.SupplyTag = cost.ItemTag;
        // A rare supply still costs one unit. Keep "have one" out of the shopping list unless crediting an order.
        if (buy || onBazaar && BuyOrderTotals.For(ctx.State, cost.ItemTag, name, ctx.Now).Any)
            step.Purchase = new StepPurchase { Tag = cost.ItemTag, Name = name, Amount = count, Market = PurchaseMarkets.Bazaar };
        return step;
    }

    private static string ReadableName(DropInfo drop)
        => string.IsNullOrEmpty(drop.Name) || drop.Name == drop.ItemTag ? TaskItemNames.Readable(drop.ItemTag) : drop.Name;

    private static GuideStep Todo(string text, string onClick) => new() { Text = text, OnClick = onClick, Status = GuideStepStatus.Todo };
}
