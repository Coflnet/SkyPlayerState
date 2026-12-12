using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// How many Lunar Moths a period's (or an aggregate's) loot stands for: one Moondew is used up per moth and a published
/// figure is per moth, so <see cref="LunarMothTrappingTask"/> charges its bait and counts its time from this count.
/// <para>
/// Every moth drops the same number of each of the three enchanted flowers, "2 + 1 every 11 Farming Fortune" (wiki
/// Lunar_Moth, checked 2026-12-08), so the smallest of the three flower counts (a "flower triplet", compacted flowers counted
/// as 160 enchanted ones) divided by the flowers per moth is the moth count. The fortune of the player is not known here:
/// <see cref="FlowersPerMoth"/> assumes 825 Farming Fortune (77 per moth, the moth-by-moth summaries of 2026-12-08; other
/// players showed 50-99). Three more signals bound it from below or fill in where no flowers were seen:
/// </para>
/// <list type="bullet">
/// <item>Sunset I drops from 35% of the moths, at most one book each: the books are a hard floor, and books well above what
/// the flower count explains (more than <see cref="SunsetTolerance"/> standard deviations) count as moths whose flowers were
/// not seen, at 1/0.35 each. A trap backlog collected in seconds often holds only books (12 Sunset I in 6 s).</item>
/// <item>Lunar Moth shards only come from lassoed moths and Hunting Fortune adds more per moth, so a shard is no moth
/// counter, but <see cref="MaxShardsPerMoth"/> per moth bounds the count from below (production: 2-3 per summary).</item>
/// </list>
/// The estimator is continuous in the counts, which are decayed doubles in the aggregates.
/// </summary>
internal static class LunarMothCount
{
    internal const string Sunset = "ENCHANTMENT_ULTIMATE_SUNSET_1";
    internal const string Shard = "SHARD_LUNAR_MOTH";
    /// <summary>Enchanted flowers per moth at the assumed 825 Farming Fortune (2 + 825 / 11).</summary>
    internal const double FlowersPerMoth = 77;
    internal const double FlowersPerCompacted = 160;
    internal const double SunsetChance = 0.35;
    internal const double MaxShardsPerMoth = 3;
    /// <summary>Standard deviations of the Sunset roll the books may exceed the flower count's expectation by before they add moths.</summary>
    internal const double SunsetTolerance = 1;

    private static readonly string[] FlowerNames = ["SUNFLOWER", "MOONFLOWER", "WILD_ROSE"];

    public static double Of(IReadOnlyDictionary<string, int> items)
        => items == null ? 0 : Of(tag => items.GetValueOrDefault(tag));

    public static double Of(IReadOnlyDictionary<string, double> items)
        => items == null ? 0 : Of(tag => items.GetValueOrDefault(tag));

    private static double Of(Func<string, double> count)
    {
        var flowerMoths = FlowerTriplets(count) / FlowersPerMoth;
        var books = Math.Max(0, count(Sunset));
        var shardFloor = Math.Max(0, count(Shard)) / MaxShardsPerMoth;
        return new[] { flowerMoths, books, MothsFromBooks(books, flowerMoths), shardFloor }.Max();
    }

    /// <summary>
    /// Moths the books stand for once the books the flower count explains (plus <see cref="SunsetTolerance"/> standard
    /// deviations of the 35% roll) are taken off; with no flowers seen that is books / 0.35.
    /// </summary>
    private static double MothsFromBooks(double books, double flowerMoths)
    {
        var tolerance = SunsetTolerance * Math.Sqrt(flowerMoths * SunsetChance * (1 - SunsetChance));
        return Math.Max(0, books - tolerance) / SunsetChance;
    }

    /// <summary>The smallest of the three flower counts in enchanted flowers (spent enchanted flowers compacted in the same period included).</summary>
    private static double FlowerTriplets(Func<string, double> count)
        => FlowerNames.Min(flower => Math.Max(0, count("ENCHANTED_" + flower) + FlowersPerCompacted * count("COMPACTED_" + flower)));
}
