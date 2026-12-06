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
    private readonly IReadOnlyDictionary<string, int> claimedBefore;
    private readonly Dictionary<string, Pool> pools = new(StringComparer.Ordinal);

    /// <param name="claimedBefore">Per item name, unclaimed items an earlier build already credited (a recheck counts only newer fills toward the need).</param>
    public OrderPools(RecommendationContext ctx, IEnumerable<GuideStep> steps, IReadOnlyDictionary<string, int> claimedBefore = null)
    {
        this.ctx = ctx;
        this.claimedBefore = claimedBefore ?? new Dictionary<string, int>();
        var named = steps.Select(s => s.Purchase).Where(p => p != null && !string.IsNullOrEmpty(p.Tag) && !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => (Name: p.Name.Trim(), p.Tag)).Concat(BuyOrderTotals.NamedTags(ctx.State));
        foreach (var (name, tag) in named)
            tagsByName.TryAdd(name, tag);
    }

    /// <summary>The step with the orders of its item counted in: a claim step first when there is one to show, then the step itself (reduced, waiting or annotated) unless the unclaimed items cover it.</summary>
    public IEnumerable<GuideStep> Adjusted(GuideStep step)
    {
        if (!IsBazaarBuyToDo(step))
            return [step];
        var pool = PoolOf(step.Purchase);
        if (!pool.Totals.Any)
            return [step];
        var claim = pool.TakeClaimStep(step.Purchase, ctx);
        var main = step.Purchase.Amount is int need ? Allocate(step, need, pool) : OpenBuyOrders.Annotated(step, pool.UnfilledLeft);
        return new[] { claim, main }.Where(s => s != null);
    }

    private static bool IsBazaarBuyToDo(GuideStep step)
        => step.Status == GuideStepStatus.Todo && step.Purchase?.Market == PurchaseMarkets.Bazaar && step.Purchase.OnOrder == null
           && (!string.IsNullOrEmpty(step.Purchase.Tag) || !string.IsNullOrWhiteSpace(step.Purchase.Name));

    /// <summary>Unclaimed first (owned), then unfilled up to what is left; the rest is still to buy.</summary>
    private static GuideStep Allocate(GuideStep step, int need, Pool pool)
    {
        var credited = Math.Min(pool.ClaimLeft, need);
        pool.ClaimLeft -= credited;
        var remaining = need - credited;
        var onOrder = Math.Min(pool.UnfilledLeft, remaining);
        pool.UnfilledLeft -= onOrder;
        var toBuy = remaining - onOrder;
        if (toBuy > 0)
            return OpenBuyOrders.Reduced(step, need, toBuy, onOrder);
        return onOrder > 0 ? OpenBuyOrders.Waiting(step, onOrder, pool.Totals) : null;
    }

    private Pool PoolOf(StepPurchase purchase)
    {
        var name = purchase.Name?.Trim();
        var tag = !string.IsNullOrEmpty(purchase.Tag) ? purchase.Tag : name == null ? null : tagsByName.GetValueOrDefault(name);
        var key = tag ?? "name:" + name?.ToLowerInvariant();
        if (pools.TryGetValue(key, out var pool))
            return pool;
        var totals = BuyOrderTotals.For(ctx.State, tag, name, ctx.Now);
        var credit = Math.Max(0, totals.Unclaimed - (name == null ? 0 : claimedBefore.GetValueOrDefault(name)));
        return pools[key] = new Pool(totals) { ClaimLeft = credit, UnfilledLeft = totals.Unfilled };
    }

    private sealed class Pool(BuyOrderTotals totals)
    {
        public BuyOrderTotals Totals { get; } = totals;
        public int ClaimLeft { get; set; }
        public int UnfilledLeft { get; set; }
        private bool claimShown;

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
