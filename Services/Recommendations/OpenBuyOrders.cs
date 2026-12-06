using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The player's Bazaar buy orders (<see cref="StateObject.BazaarOffers"/>, tracked from chat and the orders menu) count
/// toward what a buy step still needs. For a Bazaar buy step still to do:
/// <list type="bullet">
/// <item>filled but unclaimed items count as owned and get a step "Claim N× X from your Bazaar orders" before it;</item>
/// <item>items still unfilled on open orders are <see cref="StepPurchase.OnOrder"/>; <see cref="StepPurchase.Amount"/>
/// becomes what is left to buy beyond them;</item>
/// <item>when nothing is left to buy the step waits: "Waiting for your buy order: 24 of 64 Moondew left", status doing,
/// Amount 0, the purchase kept so a display can offer buying the rest instantly;</item>
/// <item>a step that does not know its amount (null) counts as covered by any order for its item.</item>
/// </list>
/// An item whose only open buy steps wait is not actionable: it is due <see cref="WaitingRecheck"/> later, so the focus
/// moves on, and <see cref="Recheck"/> makes it due again as soon as its orders are no longer open. Orders match by item
/// tag, or by name (case-insensitive) for orders whose tag is unknown; one item's orders count for its first step of
/// that item only.
/// </summary>
public static class OpenBuyOrders
{
    /// <summary>How far ahead a waiting item is due; also when the display asks again (<see cref="RecommendationPlan.NextEventAt"/>).</summary>
    public static readonly TimeSpan WaitingRecheck = TimeSpan.FromMinutes(3);
    internal const string WaitingPrefix = "Waiting for your buy order: ";
    private const string ClaimSuffix = " from your Bazaar orders";

    /// <summary>The player's buy orders for one item: unfilled on open orders, the size of those orders, filled but unclaimed.</summary>
    public readonly record struct Totals(int Unfilled, int Ordered, int Unclaimed)
    {
        public bool Any => Unfilled > 0 || Unclaimed > 0;
    }

    public static Totals For(StateObject state, string tag, string name)
    {
        var orders = (state?.BazaarOffers ?? []).Where(o => o != null && !o.IsSell && Matches(o, tag, name)).ToList();
        var filling = orders.Where(o => IsOpen(o) && o.Amount > o.FilledAmount).ToList();
        return new Totals(
            Clamp(filling.Sum(o => o.Amount - o.FilledAmount)),
            Clamp(filling.Sum(o => o.Amount)),
            Clamp(orders.Sum(o => Math.Max(0, o.FilledAmount - (o.ClaimedAmount ?? 0)))));
    }

    /// <summary>
    /// Counts the orders into the Bazaar buy steps of a freshly built item (call it once per item) and marks it waiting
    /// when that is all that is left. A claim step that comes first also becomes the item's click.
    /// </summary>
    public static void Apply(Recommendation item, RecommendationContext ctx)
    {
        if (item?.Steps == null || ctx?.State == null)
            return;
        var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        item.Steps = item.Steps.SelectMany(s => Adjusted(s, ctx, applied)).ToList();
        if (item.Steps.FirstOrDefault(s => s.Status != GuideStepStatus.Done) is { } first && IsClaimStep(first))
            item.OnClick = first.OnClick;
        if (IsWaiting(item))
            MarkWaiting(item, ctx);
    }

    /// <summary>
    /// An item of an earlier plan checked against the current orders: its waiting steps are updated (still waiting,
    /// claim, or done) and an item that no longer waits is due now. Returns <paramref name="item"/> itself when it has
    /// no waiting step, else a copy, so the cached plan is never changed.
    /// </summary>
    public static Recommendation Recheck(Recommendation item, RecommendationContext ctx)
    {
        if (item?.Steps == null || ctx?.State == null || !item.Steps.Any(IsWaitingStep))
            return item;
        var copy = item.ShallowCopy();
        copy.Steps = item.Steps.SelectMany(s => IsWaitingStep(s) ? Refreshed(s, ctx) : [s]).ToList();
        if (copy.LiveStatus?.StartsWith(WaitingPrefix, StringComparison.Ordinal) == true)
            copy.LiveStatus = null;
        if (IsWaiting(copy))
            MarkWaiting(copy, ctx);
        else if (IsWaiting(item))
            copy.DueAt = null;
        return copy;
    }

    /// <summary>It has a step waiting for a buy order and nothing else to buy or claim first.</summary>
    public static bool IsWaiting(Recommendation item)
    {
        var steps = item?.Steps ?? [];
        return steps.Any(IsWaitingStep) && !steps.Any(IsOpenBuyOrClaim);
    }

    /// <summary>It has a claim step still to do: an order it waited for (or one for its items) was filled.</summary>
    public static bool IsResumable(Recommendation item) => item?.Steps?.Any(s => IsClaimStep(s) && s.Status == GuideStepStatus.Todo) == true;

    internal static bool IsWaitingStep(GuideStep step)
        => step?.Purchase is { OnOrder: > 0, Amount: 0 } && step.Status == GuideStepStatus.Doing;

    private static bool IsOpenBuyOrClaim(GuideStep step)
        => step.Status == GuideStepStatus.Todo && (step.Purchase != null || IsClaimStep(step));

    private static bool IsClaimStep(GuideStep step)
        => step.Purchase == null && step.Text?.StartsWith("Claim ", StringComparison.Ordinal) == true
           && step.Text.Contains(ClaimSuffix, StringComparison.Ordinal);

    private static void MarkWaiting(Recommendation item, RecommendationContext ctx)
    {
        if (!(item.DueAt > ctx.Now))
            item.DueAt = ctx.Now + WaitingRecheck;
        item.LiveStatus ??= item.Steps.First(IsWaitingStep).Text;
    }

    // ── fresh steps ──

    private static IEnumerable<GuideStep> Adjusted(GuideStep step, RecommendationContext ctx, HashSet<string> applied)
    {
        if (!IsBazaarBuyToDo(step) || !applied.Add(Key(step.Purchase)))
            return [step];
        var totals = For(ctx.State, step.Purchase.Tag, step.Purchase.Name);
        if (!totals.Any)
            return [step];
        var claim = totals.Unclaimed > 0 ? ClaimStep(step.Purchase, totals.Unclaimed, ctx) : null;
        return new[] { claim, Remaining(step, totals) }.Where(s => s != null);
    }

    private static bool IsBazaarBuyToDo(GuideStep step)
        => step.Status == GuideStepStatus.Todo && step.Purchase?.Market == PurchaseMarkets.Bazaar && step.Purchase.OnOrder == null
           && Key(step.Purchase) != null;

    private static string Key(StepPurchase purchase) => string.IsNullOrEmpty(purchase.Tag) ? purchase.Name?.Trim() : purchase.Tag;

    /// <summary>The buy step for what the orders leave over, a waiting step when nothing is left, null when the unclaimed items cover it.</summary>
    private static GuideStep Remaining(GuideStep step, Totals totals)
    {
        var need = step.Purchase.Amount;
        var toBuy = need == null ? 0 : Math.Max(0, need.Value - totals.Unclaimed - totals.Unfilled);
        if (toBuy > 0)
            return Reduced(step, need.Value, toBuy, totals.Unfilled);
        return totals.Unfilled > 0 ? Waiting(step, totals) : null;
    }

    private static GuideStep Reduced(GuideStep step, int need, int toBuy, int unfilled)
    {
        var text = step.Text?.Replace($"{need}× ", $"{toBuy}× ") ?? "";
        step.Text = unfilled > 0 ? $"{text}, {unfilled} on order" : text;
        step.Purchase.Amount = toBuy;
        step.Purchase.OnOrder = unfilled > 0 ? unfilled : null;
        return step;
    }

    private static GuideStep Waiting(GuideStep step, Totals totals) => new()
    {
        Text = WaitingText(step.Purchase.Name, totals), OnClick = step.OnClick, Status = GuideStepStatus.Doing,
        Purchase = new StepPurchase
        {
            Tag = step.Purchase.Tag, Name = step.Purchase.Name, Amount = 0, OnOrder = totals.Unfilled, Market = step.Purchase.Market
        }
    };

    private static string WaitingText(string name, Totals totals) => $"{WaitingPrefix}{totals.Unfilled} of {totals.Ordered} {name} left";

    /// <summary>Claiming works from the Bazaar's order menu: /bz with a cookie, else in the Hub.</summary>
    private static GuideStep ClaimStep(StepPurchase purchase, int unclaimed, RecommendationContext ctx)
    {
        var inHub = !PassiveSlotSteps.CookieActive(ctx);
        var text = $"Claim {unclaimed}× {purchase.Name}{ClaimSuffix}";
        return new GuideStep
        {
            Text = inHub ? $"{text} at the Bazaar in the Hub" : text, OnClick = inHub ? null : "/bz", Status = GuideStepStatus.Todo
        };
    }

    // ── recheck ──

    /// <summary>
    /// A waiting step against the current orders: a claim step for what was filled since, then still waiting (current
    /// numbers); done when the orders are gone.
    /// </summary>
    private static IEnumerable<GuideStep> Refreshed(GuideStep step, RecommendationContext ctx)
    {
        var totals = For(ctx.State, step.Purchase.Tag, step.Purchase.Name);
        if (!totals.Any)
            return [NoLongerOpen(step.Purchase)];
        var claim = totals.Unclaimed > 0 ? ClaimStep(step.Purchase, totals.Unclaimed, ctx) : null;
        var waiting = totals.Unfilled > 0 ? Waiting(step, totals) : null;
        return new[] { claim, waiting }.Where(s => s != null);
    }

    private static GuideStep NoLongerOpen(StepPurchase purchase) => new()
    {
        Text = $"Your buy order for {purchase.Name} is no longer open", Status = GuideStepStatus.Done,
        Purchase = new StepPurchase { Tag = purchase.Tag, Name = purchase.Name, Amount = 0, Market = purchase.Market }
    };

    // ── orders ──

    /// <summary>Not expired, cancelled or closed: it can still fill.</summary>
    private static bool IsOpen(Offer order) => !order.IsExpired && order.ClosedAt == null;

    private static bool Matches(Offer order, string tag, string name)
    {
        if (!string.IsNullOrEmpty(order.ItemTag) && !string.IsNullOrEmpty(tag))
            return string.Equals(order.ItemTag, tag, StringComparison.Ordinal);
        return !string.IsNullOrWhiteSpace(name) && string.Equals(Plain(order.ItemName), name.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static string Plain(string name) => name == null ? null : MenuTitleNormalizer.StripColors(name).Trim();

    private static int Clamp(long value) => (int)Math.Clamp(value, 0, int.MaxValue);
}
