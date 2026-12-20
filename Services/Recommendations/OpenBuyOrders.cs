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
/// <item>with nothing left to buy the step waits: "Waiting for your buy order: 24 of 64 Moondew still to fill", status
/// doing, Amount 0, Done/Total its progress, the purchase kept so a display can offer buying the rest instantly;</item>
/// <item>a step whose need is unknown (Amount null: composter fill, a task's own /bz click) keeps its instruction with
/// "(N on order)" appended, never waits, and does not keep an item from waiting on another step of the same item.</item>
/// </list>
/// An item whose only open buy steps wait is not actionable: it is due <see cref="WaitingRecheck"/> later and says so in
/// <see cref="Recommendation.LiveStatus"/>. <see cref="Recheck"/> credits what filled since (claimed or not), so a
/// waiting step becomes a claim, keeps waiting on the rest, or is to buy again when no order covers it any more, and
/// claim steps follow what is unclaimed now. Steps are matched to orders by tag; a step without a tag gets one from a
/// step or order that names the same item.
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
    /// An item of an earlier plan checked against the current orders: its waiting steps and its claim steps still to do
    /// are counted again (see <see cref="OrderPools.Rechecked"/>). Returns <paramref name="item"/> itself when it has
    /// neither, else a copy, so the cached plan is never changed.
    /// </summary>
    public static Recommendation Recheck(Recommendation item, RecommendationContext ctx)
    {
        if (item?.Steps == null || ctx?.State == null || !item.Steps.Any(NeedsRecheck))
            return item;
        var copy = item.ShallowCopy();
        var pools = new OrderPools(ctx, item.Steps);
        copy.Steps = item.Steps.SelectMany(s => Rechecked(s, pools)).ToList();
        if (copy.LiveStatus?.StartsWith(WaitingPrefix, StringComparison.Ordinal) == true)
            copy.LiveStatus = null;
        // A cancelled buy order can turn a covered supply back into an upfront expense.
        if (item.Kind == ActiveTaskProvider.Kind && item.Value != null && !item.IsSlim && item.Steps.Any(HasSupplyOrder))
        {
            copy.Value = item.Value.ShallowCopy();
            var gearCost = item.RequiredItems?.Where(i => i.Owned == false).Sum(i => i.EstimatedPrice);
            ActiveTaskProvider.SetUpfrontCost(copy, gearCost, ctx);
        }
        KeepClickWithoutClaim(item, copy);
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
    public static bool IsResumable(Recommendation item) => item?.Steps?.Any(IsOpenClaim) == true;

    /// <summary>The steps a queue entry keeps so <see cref="IsWaiting"/>, <see cref="IsResumable"/> and <see cref="Recheck"/> work on it; null without any.</summary>
    internal static List<GuideStep> OrderSteps(List<GuideStep> steps)
    {
        var kept = (steps ?? []).Where(s => s.Purchase != null || IsClaimStep(s)).ToList();
        return kept.Count == 0 ? null : kept;
    }

    internal static bool IsWaitingStep(GuideStep step)
        => step?.Purchase is { OnOrder: > 0, Amount: 0 } && step.Status == GuideStepStatus.Doing;

    private static bool HasSupplyOrder(GuideStep step) => step.SupplyTag != null && step.Purchase?.OnOrder > 0;

    private static bool NeedsRecheck(GuideStep step) => IsWaitingStep(step) || HasSupplyOrder(step) || IsOpenClaim(step);

    private static IEnumerable<GuideStep> Rechecked(GuideStep step, OrderPools pools)
    {
        if (IsWaitingStep(step) || HasSupplyOrder(step))
            return pools.Rechecked(step);
        return IsOpenClaim(step) ? pools.Reclaimed(step) : [step];
    }

    private static void Finish(Recommendation item, RecommendationContext ctx)
    {
        if (FirstOpen(item) is { } first && IsClaimStep(first))
            item.OnClick = first.OnClick;
        if (!IsWaiting(item))
            return;
        if (!(item.DueAt > ctx.Now))
            item.DueAt = ctx.Now + WaitingRecheck;
        item.LiveStatus ??= item.Steps.First(IsWaitingStep).Text;
    }

    /// <summary>The claim click of the item goes with its claim step: the next open step's click takes over.</summary>
    private static void KeepClickWithoutClaim(Recommendation before, Recommendation after)
    {
        if (FirstOpen(before) is not { } first || !IsClaimStep(first) || before.OnClick != first.OnClick)
            return;
        if (FirstOpen(after) is { } next && !IsClaimStep(next) && next.OnClick != null)
            after.OnClick = next.OnClick;
    }

    private static GuideStep FirstOpen(Recommendation item) => item.Steps?.FirstOrDefault(s => s.Status != GuideStepStatus.Done);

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

    private static bool IsOpenClaim(GuideStep step) => IsClaimStep(step) && step.Status == GuideStepStatus.Todo;

    internal static string ClaimName(GuideStep claim) => ClaimText.Match(claim.Text).Groups[2].Value.Trim();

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

    /// <summary>The need count in the text becomes <paramref name="toBuy"/> (only a whole number, not the end of a bigger one), then the note of what is on order.</summary>
    internal static GuideStep Reduced(GuideStep step, int need, int toBuy, int onOrder)
    {
        var count = new Regex($@"(?<!\d){need}× ");
        var text = count.Replace(step.Text ?? "", $"{toBuy}× ", 1);
        step.Text = WithOnOrder(text, onOrder);
        step.Purchase.Amount = toBuy;
        step.Purchase.OnOrder = onOrder > 0 ? onOrder : null;
        return step;
    }

    /// <summary>A waiting step whose orders no longer cover it: what is left to buy, at the place its click went (no click: the Bazaar in the Hub).</summary>
    internal static GuideStep BuyAgain(GuideStep waiting, int toBuy, int onOrder, OrderMark mark)
    {
        var text = $"Buy {toBuy}× {waiting.Purchase.Name}";
        return new GuideStep
        {
            SupplyTag = waiting.SupplyTag,
            Text = WithOnOrder(waiting.OnClick == null ? $"{text} at the Bazaar in the Hub" : text, onOrder), OnClick = waiting.OnClick,
            Status = GuideStepStatus.Todo,
            Purchase = new StepPurchase
            {
                Tag = waiting.Purchase.Tag, Name = waiting.Purchase.Name, Amount = toBuy, OnOrder = onOrder > 0 ? onOrder : null,
                Market = waiting.Purchase.Market, OrderFilledBaseline = mark.FilledBaseline, OrderCountedAt = mark.CountedAt
            }
        };
    }

    private static string WithOnOrder(string text, int onOrder) => onOrder > 0 ? $"{text}, {onOrder} on order" : text;

    /// <summary>The step's own share of the orders: <paramref name="onOrder"/> of its <paramref name="need"/> still to fill.</summary>
    internal static GuideStep Waiting(GuideStep step, int need, int onOrder, OrderMark mark) => new()
    {
        SupplyTag = step.SupplyTag,
        Text = $"{WaitingPrefix}{onOrder} of {need} {step.Purchase.Name} still to fill", OnClick = step.OnClick,
        Status = GuideStepStatus.Doing, Done = need - onOrder, Total = need,
        Purchase = new StepPurchase
        {
            Tag = step.Purchase.Tag, Name = step.Purchase.Name, Amount = 0, OnOrder = onOrder, Market = step.Purchase.Market,
            OrderFilledBaseline = mark.FilledBaseline, OrderCountedAt = mark.CountedAt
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
