using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Shares the buy orders of each item out over the Bazaar buy steps of one recommendation (see <see cref="OpenBuyOrders"/>):
/// the unclaimed and the unfilled items are used up step by step, so two steps of the same item never both count the
/// same order. A step without a tag is matched to an item by name through the tags of the other steps and the orders.
/// </summary>
internal sealed class OrderPools
{
    private readonly RecommendationContext ctx;
    private readonly Dictionary<string, string> tagsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Pool> pools = new(StringComparer.Ordinal);

    public OrderPools(RecommendationContext ctx, IEnumerable<GuideStep> steps)
    {
        this.ctx = ctx;
        var named = steps.Select(s => s.Purchase).Where(p => p != null && !string.IsNullOrEmpty(p.Tag) && !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => (Name: p.Name.Trim(), p.Tag)).Concat(BuyOrderTotals.NamedTags(ctx.State));
        foreach (var (name, tag) in named)
            tagsByName.TryAdd(name, tag);
    }

    /// <summary>A fresh step with the orders of its item counted in: a claim step first when there is one to show, then the step itself (reduced, waiting or annotated) unless the unclaimed items cover it.</summary>
    public IEnumerable<GuideStep> Adjusted(GuideStep step)
    {
        if (!IsBazaarBuyToDo(step))
            return [step];
        var pool = PoolOf(step.Purchase);
        if (!pool.Totals.Any)
            return [step];
        var claim = pool.TakeClaimStep(step.Purchase, ctx);
        var main = step.Purchase.Amount is int need ? Allocate(step, need, pool) : OpenBuyOrders.Annotated(step, pool.UnfilledLeft);
        return Present(claim, main);
    }

    /// <summary>
    /// A waiting step against the current orders: what filled since it was counted (claimed or not, closed orders too)
    /// is credited, shared out like the orders over the waiting steps of the item; the rest still on order keeps it
    /// waiting, and what no order covers any more is to buy again. A step still waiting afterwards has used up every
    /// fill, so its new baseline is the current filled count, never lower than the old one (a filled count that drops
    /// for a moment must not credit the same fills again).
    /// </summary>
    public IEnumerable<GuideStep> Rechecked(GuideStep waiting)
    {
        var purchase = waiting.Purchase;
        var pool = PoolOf(purchase);
        var countedAt = purchase.OrderCountedAt ?? CountedAt(ctx);
        var filled = BuyOrderTotals.FilledSince(ctx.State, pool.Tag, pool.Name, countedAt);
        var credit = Credit(purchase, pool, filled);
        var claim = pool.TakeClaimStep(purchase, ctx);
        var mark = new OrderMark(Math.Max(purchase.OrderFilledBaseline ?? filled, filled), countedAt);
        var main = StillNeeded(waiting, purchase.OnOrder.Value + (purchase.Amount ?? 0) - credit, pool, mark);
        return Present(claim, main);
    }

    /// <summary>
    /// How long before the evaluation a wait counts as counted: an order closed within this time (a claim the lagging
    /// state did not show yet, or another pod's clock) is in the baseline and in every later reading alike.
    /// </summary>
    internal static readonly TimeSpan CountSlack = TimeSpan.FromMinutes(10);

    private static DateTime CountedAt(RecommendationContext ctx) => ctx.Now - CountSlack;

    /// <summary>
    /// Fills since the baseline, shared over the item's waiting steps. A step stored without a baseline (before it
    /// existed) is credited the unclaimed items instead, as it was then.
    /// </summary>
    private static int Credit(StepPurchase purchase, Pool pool, long filled)
    {
        if (purchase.OrderFilledBaseline is not long baseline)
            return pool.TakeClaimed(purchase.OnOrder.Value);
        pool.FillsLeft ??= Math.Max(0, filled - baseline);
        return pool.TakeFills(purchase.OnOrder.Value);
    }

    /// <summary>A claim step against the current orders: shown for what is unclaimed now, dropped when nothing is.</summary>
    public IEnumerable<GuideStep> Reclaimed(GuideStep claim)
    {
        var purchase = new StepPurchase { Name = OpenBuyOrders.ClaimName(claim) };
        return Present(PoolOf(purchase).TakeClaimStep(purchase, ctx), null);
    }

    private static IEnumerable<GuideStep> Present(GuideStep first, GuideStep second) => new[] { first, second }.Where(s => s != null);

    private static bool IsBazaarBuyToDo(GuideStep step)
        => step.Status == GuideStepStatus.Todo && step.Purchase?.Market == PurchaseMarkets.Bazaar && step.Purchase.OnOrder == null
           && (!string.IsNullOrEmpty(step.Purchase.Tag) || !string.IsNullOrWhiteSpace(step.Purchase.Name));

    /// <summary>Unclaimed first (owned), then unfilled up to what is left; the rest is still to buy.</summary>
    private GuideStep Allocate(GuideStep step, int need, Pool pool)
    {
        var credited = Math.Min(pool.ClaimLeft, need);
        pool.ClaimLeft -= credited;
        var remaining = need - credited;
        var onOrder = pool.TakeUnfilled(remaining);
        var toBuy = remaining - onOrder;
        if (remaining == 0)
            return null;
        if (onOrder > 0 && (toBuy == 0 || step.SupplyTag != null))
        {
            var countedAt = CountedAt(ctx);
            var mark = new OrderMark(BuyOrderTotals.FilledSince(ctx.State, pool.Tag, pool.Name, countedAt), countedAt);
            if (toBuy == 0)
                return OpenBuyOrders.Waiting(step, need, onOrder, mark);
            step.Purchase.OrderFilledBaseline = mark.FilledBaseline;
            step.Purchase.OrderCountedAt = mark.CountedAt;
        }
        return OpenBuyOrders.Reduced(step, need, toBuy, onOrder);
    }

    private static GuideStep StillNeeded(GuideStep waiting, int remaining, Pool pool, OrderMark mark)
    {
        if (remaining <= 0)
            return null;
        var onOrder = pool.TakeUnfilled(remaining);
        var toBuy = remaining - onOrder;
        if (toBuy > 0)
            return toBuy == waiting.Purchase.Amount && onOrder == waiting.Purchase.OnOrder
                ? waiting : OpenBuyOrders.BuyAgain(waiting, toBuy, onOrder, mark);
        return OpenBuyOrders.Waiting(waiting, waiting.Total ?? remaining, onOrder, mark);
    }

    private Pool PoolOf(StepPurchase purchase)
    {
        var name = purchase.Name?.Trim();
        var tag = !string.IsNullOrEmpty(purchase.Tag) ? purchase.Tag : name == null ? null : tagsByName.GetValueOrDefault(name);
        var key = tag ?? "name:" + name?.ToLowerInvariant();
        if (pools.TryGetValue(key, out var pool))
            return pool;
        return pools[key] = new Pool(tag, name, BuyOrderTotals.For(ctx.State, tag, name, ctx.Now));
    }

    private sealed class Pool(string tag, string name, BuyOrderTotals totals)
    {
        public string Tag { get; } = tag;
        public string Name { get; } = name;
        public BuyOrderTotals Totals { get; } = totals;
        public int ClaimLeft { get; set; } = totals.Unclaimed;
        public int UnfilledLeft { get; private set; } = totals.Unfilled;
        /// <summary>Fills since the waiting steps were counted that no step took yet; null before the first recheck.</summary>
        public long? FillsLeft { get; set; }
        private bool claimShown;

        public int TakeClaimed(int wanted)
        {
            var taken = Math.Min(ClaimLeft, wanted);
            ClaimLeft -= taken;
            return taken;
        }

        public int TakeFills(int wanted)
        {
            var taken = (int)Math.Min(FillsLeft ?? 0, wanted);
            FillsLeft -= taken;
            return taken;
        }

        /// <summary>Up to <paramref name="wanted"/> of the unfilled items not counted by an earlier step.</summary>
        public int TakeUnfilled(int wanted)
        {
            var taken = Math.Min(UnfilledLeft, wanted);
            UnfilledLeft -= taken;
            return taken;
        }

        /// <summary>The item's one claim step, for every unclaimed item; null once shown or without any.</summary>
        public GuideStep TakeClaimStep(StepPurchase purchase, RecommendationContext ctx)
        {
            if (claimShown || Totals.Unclaimed == 0)
                return null;
            claimShown = true;
            return OpenBuyOrders.ClaimStep(purchase, Totals.Unclaimed, ctx);
        }
    }
}

/// <summary>The filled count of an item's orders when a wait was counted (see <see cref="StepPurchase.OrderFilledBaseline"/>).</summary>
internal readonly record struct OrderMark(long FilledBaseline, DateTime CountedAt);
