using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks.Gear;

/// <summary>
/// How a task's NET revenue splits by what drives it, as signed fractions summing to 1 (the community rate is
/// net of costs, so the shares must be too): Bulk is common drops minus the recipe cost they need (scales with the
/// bulk factor), Rare the magic find affected drops, Throughput the unitemized coins minus consumed items such as
/// keys or bait (scales with actions per hour), Fixed the drops taken as the same with every setup, such as mob, chest and
/// corpse loot. Taken from the merged all-bucket aggregate, so it holds even when the community estimate publishes no drop list (fewer than 3 contributors). Itemized is false without
/// observed revenue;
/// NetPositive is false when the aggregate nets nothing or a loss, so no setup can be scaled from it.
/// </summary>
public readonly record struct RevenueShares(double Bulk, double Rare, double Throughput, bool Itemized, bool NetPositive = true,
    double Fixed = 0)
{
    /// <summary>No observed revenue: everything is assumed to scale like the common drops.</summary>
    public static RevenueShares Unknown => new(1, 0, 0, false);

    /// <summary>Observed revenue that nets zero or less.</summary>
    public static RevenueShares NoNetRevenue => new(0, 0, 0, true, false);

    /// <summary>
    /// Shares from the aggregate, priced live like <see cref="TaskEstimator.RateParts"/>: positive item value of
    /// <paramref name="rareDropTags"/> is rare, any value of <paramref name="fixedDropTags"/> fixed, other
    /// positive item value bulk, negative item value (consumed
    /// items) a throughput cost, the recipe cost (<see cref="MethodTask.ScaledFormulaCost"/>) a bulk cost except for fixed items, and the
    /// drift-scaled rare and residual pools rare and throughput revenue.
    /// </summary>
    public static RevenueShares FromAggregate(MethodTask? task, BucketAggregate? aggregate,
        Dictionary<string, double>? prices, IReadOnlyCollection<string>? rareDropTags,
        IReadOnlyCollection<string>? fixedDropTags = null)
    {
        if (aggregate == null || aggregate.WSeconds <= 0)
            return Unknown;
        var parts = TaskEstimator.RateParts(task!, aggregate, prices!); // both handle null
        var rareTags = new HashSet<string>(rareDropTags ?? [], StringComparer.OrdinalIgnoreCase);
        var fixedTags = new HashSet<string>(fixedDropTags ?? [], StringComparer.OrdinalIgnoreCase);
        double rareItems = 0, bulkItems = 0, itemCosts = 0, fixedItems = 0;
        foreach (var (tag, count) in aggregate.ItemCounts)
        {
            var value = count * (prices?.GetValueOrDefault(tag) ?? 0);
            if (fixedTags.Contains(tag))
                fixedItems += value;
            else if (value < 0)
                itemCosts -= value;
            else if (rareTags.Contains(tag))
                rareItems += value;
            else
                bulkItems += value;
        }
        var fixedPool = FixedPoolCoins(task, aggregate, prices, parts, fixedTags);
        var fixedCost = FixedFormulaCost(task, aggregate, prices, fixedTags);
        return FromComponents(bulkItems, rareItems, parts.ScaledRareCoins - fixedPool, parts.ScaledResidualCoins,
            parts.FormulaCost - fixedCost, itemCosts, fixedItems + fixedPool - fixedCost);
    }

    /// <summary>The estimated cost of fixed items, such as the corpse keys nobody was seen using: as fixed as the loot they open.</summary>
    private static double FixedFormulaCost(MethodTask? task, BucketAggregate aggregate, Dictionary<string, double>? prices,
        HashSet<string> fixedTags)
    {
        if (task == null || fixedTags.Count == 0)
            return 0;
        var owned = TaskEstimator.OwnedCounts(task, aggregate.ItemCounts);
        return task.FormulaCostLines(owned, aggregate.WSeconds / 3600, tag => TaskEstimator.UnitValue(tag, prices!))
            .Where(line => fixedTags.Contains(line.Tag)).Sum(line => line.Value);
    }

    /// <summary>The part of the rare pool, where expensive drops such as a Shattered Locket are kept, that is fixed loot.</summary>
    private static double FixedPoolCoins(MethodTask? task, BucketAggregate aggregate, Dictionary<string, double>? prices,
        TaskEstimator.AggregateRateParts parts, HashSet<string> fixedTags)
        => fixedTags.Count == 0 ? 0
            : TaskEstimator.RarePoolItemCoins(aggregate, prices!, parts.DriftScale, task)
                .Where(e => fixedTags.Contains(e.Key)).Sum(e => e.Value);

    /// <summary>The share math on coin totals (any common time basis); costs are positive numbers.</summary>
    public static RevenueShares FromComponents(double bulkItems, double rareItems, double rarePool, double residualPool,
        double formulaCost, double itemCosts, double fixedItems = 0)
    {
        var bulk = bulkItems - formulaCost;
        var rare = rareItems + rarePool;
        var throughput = residualPool - itemCosts;
        var activity = Math.Abs(bulkItems) + Math.Abs(rareItems) + Math.Abs(rarePool) + Math.Abs(residualPool)
                       + Math.Abs(formulaCost) + Math.Abs(itemCosts) + Math.Abs(fixedItems);
        if (activity <= 0 || !double.IsFinite(activity))
            return Unknown;
        var net = bulk + rare + throughput + fixedItems;
        if (!(net > 0) || !double.IsFinite(net))
            return NoNetRevenue;
        return new RevenueShares(bulk / net, rare / net, throughput / net, true, Fixed: fixedItems / net);
    }
}
