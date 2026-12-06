using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The player's Bazaar buy orders (<see cref="BuyOrderTotals"/>) count toward what the buy steps of an item still need.
/// The orders of one item are shared out over all its Bazaar buy steps still to do, in step order:
/// <list type="bullet">
/// <item>filled but unclaimed items count as owned; one step "Claim N× X from your Bazaar orders" comes before the first
/// step of the item;</item>
/// <item>unfilled items on open orders cover what is left, up to the step's need (<see cref="StepPurchase.OnOrder"/>);
/// <see cref="StepPurchase.Amount"/> becomes what is left to buy beyond them ("Buy 40× X, 24 on order");</item>
/// <item>with nothing left to buy the step waits: "Waiting for your buy order: 24 of 64 Moondew left", status doing,
/// Amount 0, the purchase kept so a display can offer buying the rest instantly;</item>
/// <item>a step whose need is unknown (Amount null: composter fill, a task's own /bz click) keeps its instruction with
/// "(N on order)" appended, never waits, and does not keep an item from waiting on another step of the same item.</item>
/// </list>
/// An item whose only open buy steps wait is not actionable: it is due <see cref="WaitingRecheck"/> later and says so in
/// <see cref="Recommendation.LiveStatus"/>, and <see cref="Recheck"/> rebuilds its waiting steps from the current orders
/// (claim, wait, or buy again when the order is gone), making it due as soon as it no longer waits. Steps are matched to
/// orders by tag; a step without a tag gets one from a step or order that names the same item.
/// </summary>
public static class OpenBuyOrders
{
    /// <summary>How far ahead a waiting item is due; also when the display asks again (<see cref="RecommendationPlan.NextEventAt"/>).</summary>
    public static readonly TimeSpan WaitingRecheck = TimeSpan.FromMinutes(3);
    internal const string WaitingPrefix = "Waiting for your buy order: ";
    private const string ClaimSuffix = " from your Bazaar orders";
    private static readonly Regex ClaimText = new(@"^Claim (\d+)× (.+) from your Bazaar orders", RegexOptions.Compiled);

    /// <summary>
    /// Counts the orders into the Bazaar buy steps of a freshly built item (call it once per item) and marks it waiting
    /// when that is all that is left. A claim step that comes first also becomes the item's click.
    /// </summary>
    public static void Apply(Recommendation item, RecommendationContext ctx)
    {
        if (item?.Steps == null || ctx?.State == null)
            return;
        var pools = new OrderPools(ctx, item.Steps);
        item.Steps = item.Steps.SelectMany(pools.Adjusted).ToList();
        Finish(item, ctx);
    }

    /// <summary>
    /// An item of an earlier plan checked against the current orders: each waiting step is rebuilt as a buy step of what
    /// it still needed (its <see cref="StepPurchase.OnOrder"/>) and counted again, so it becomes a claim, keeps waiting or
    /// is to buy again; claim steps of those items are replaced. Returns <paramref name="item"/> itself when it has no
    /// waiting step, else a copy, so the cached plan is never changed.
    /// </summary>
    public static Recommendation Recheck(Recommendation item, RecommendationContext ctx)
    {
        if (item?.Steps == null || ctx?.State == null || !item.Steps.Any(IsWaitingStep))
            return item;
        var copy = item.ShallowCopy();
        var waiting = item.Steps.Where(IsWaitingStep).ToList();
        var pools = new OrderPools(ctx, item.Steps, ClaimedBefore(item.Steps));
        copy.Steps = item.Steps.Where(s => !IsClaimFor(s, waiting))
            .SelectMany(s => IsWaitingStep(s) ? pools.Adjusted(AsBuyStep(s)) : [s]).ToList();
        if (copy.LiveStatus?.StartsWith(WaitingPrefix, StringComparison.Ordinal) == true)
            copy.LiveStatus = null;
        Finish(copy, ctx);
        if (!IsWaiting(copy) && IsWaiting(item))
            copy.DueAt = null;
        return copy;
    }

    /// <summary>It has a step waiting for a buy order and nothing else to buy or claim first.</summary>
    public static bool IsWaiting(Recommendation item)
    {
        var steps = item?.Steps ?? [];
        return steps.Any(IsWaitingStep) && !steps.Any(s => Blocks(s, steps));
    }

    /// <summary>It has a claim step still to do: an order it waited for (or one for its items) was filled.</summary>
    public static bool IsResumable(Recommendation item) => item?.Steps?.Any(s => IsClaimStep(s) && s.Status == GuideStepStatus.Todo) == true;

    /// <summary>The steps a queue entry keeps so <see cref="IsWaiting"/>, <see cref="IsResumable"/> and <see cref="Recheck"/> work on it; null without any.</summary>
    internal static List<GuideStep> OrderSteps(List<GuideStep> steps)
    {
        var kept = (steps ?? []).Where(s => s.Purchase != null || IsClaimStep(s)).ToList();
        return kept.Count == 0 ? null : kept;
    }

    internal static bool IsWaitingStep(GuideStep step)
        => step?.Purchase is { OnOrder: > 0, Amount: 0 } && step.Status == GuideStepStatus.Doing;

    private static void Finish(Recommendation item, RecommendationContext ctx)
    {
        if (item.Steps.FirstOrDefault(s => s.Status != GuideStepStatus.Done) is { } first && IsClaimStep(first))
            item.OnClick = first.OnClick;
        if (!IsWaiting(item))
            return;
        if (!(item.DueAt > ctx.Now))
            item.DueAt = ctx.Now + WaitingRecheck;
        item.LiveStatus ??= item.Steps.First(IsWaitingStep).Text;
    }

    /// <summary>A step still to do that keeps the item actionable: a claim, or a buy that is not just the unknown-amount twin of a waiting step.</summary>
    private static bool Blocks(GuideStep step, List<GuideStep> steps)
    {
        if (step.Status != GuideStepStatus.Todo)
            return false;
        if (IsClaimStep(step))
            return true;
        if (step.Purchase == null)
            return false;
        return step.Purchase.Amount != null || !steps.Any(w => IsWaitingStep(w) && SameItem(w.Purchase, step.Purchase));
    }

    private static bool SameItem(StepPurchase a, StepPurchase b)
    {
        if (!string.IsNullOrEmpty(a.Tag) && !string.IsNullOrEmpty(b.Tag))
            return a.Tag == b.Tag;
        return string.Equals(a.Name?.Trim(), b.Name?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    // ── claim steps ──

    private static bool IsClaimStep(GuideStep step) => step.Purchase == null && step.Text != null && ClaimText.IsMatch(step.Text);

    /// <summary>A claim step of the item of one of the <paramref name="waiting"/> steps.</summary>
    private static bool IsClaimFor(GuideStep step, List<GuideStep> waiting)
        => IsClaimStep(step) && waiting.Any(w => string.Equals(ClaimName(step), w.Purchase.Name?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string ClaimName(GuideStep claim) => ClaimText.Match(claim.Text).Groups[2].Value.Trim();

    /// <summary>Per item name, the unclaimed count the item's claim steps already credited when it was built.</summary>
    private static Dictionary<string, int> ClaimedBefore(List<GuideStep> steps)
        => steps.Where(IsClaimStep).Select(s => ClaimText.Match(s.Text))
            .GroupBy(m => m.Groups[2].Value.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(m => int.Parse(m.Groups[1].Value)), StringComparer.OrdinalIgnoreCase);

    internal static GuideStep ClaimStep(StepPurchase purchase, int unclaimed, RecommendationContext ctx)
    {
        var inHub = !PassiveSlotSteps.CookieActive(ctx);
        var text = $"Claim {unclaimed}× {purchase.Name}{ClaimSuffix}";
        return new GuideStep
        {
            Text = inHub ? $"{text} at the Bazaar in the Hub" : text, OnClick = inHub ? null : "/bz", Status = GuideStepStatus.Todo
        };
    }

    // ── step shapes ──

    /// <summary>A waiting step as the buy step of what it still needed; no click means the Bazaar is in the Hub.</summary>
    private static GuideStep AsBuyStep(GuideStep waiting)
    {
        var need = waiting.Purchase.OnOrder.Value;
        var text = $"Buy {need}× {waiting.Purchase.Name}";
        return new GuideStep
        {
            Text = waiting.OnClick == null ? $"{text} at the Bazaar in the Hub" : text, OnClick = waiting.OnClick, Status = GuideStepStatus.Todo,
            Purchase = new StepPurchase { Tag = waiting.Purchase.Tag, Name = waiting.Purchase.Name, Amount = need, Market = waiting.Purchase.Market }
        };
    }

    internal static GuideStep Reduced(GuideStep step, int need, int toBuy, int onOrder)
    {
        var text = step.Text?.Replace($"{need}× ", $"{toBuy}× ") ?? "";
        step.Text = onOrder > 0 ? $"{text}, {onOrder} on order" : text;
        step.Purchase.Amount = toBuy;
        step.Purchase.OnOrder = onOrder > 0 ? onOrder : null;
        return step;
    }

    internal static GuideStep Waiting(GuideStep step, int onOrder, BuyOrderTotals totals) => new()
    {
        Text = $"{WaitingPrefix}{totals.Unfilled} of {totals.Ordered} {step.Purchase.Name} left", OnClick = step.OnClick,
        Status = GuideStepStatus.Doing,
        Purchase = new StepPurchase
        {
            Tag = step.Purchase.Tag, Name = step.Purchase.Name, Amount = 0, OnOrder = onOrder, Market = step.Purchase.Market
        }
    };

    /// <summary>An instruction whose amount is unknown keeps its text and says how much is on order; it never waits.</summary>
    internal static GuideStep Annotated(GuideStep step, int unfilled)
    {
        if (unfilled > 0)
            step.Text = $"{step.Text} ({unfilled} on order)";
        return step;
    }
}
