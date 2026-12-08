using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// "Top players make ~X/h": how far the <see cref="TopPercentile"/> of the per player rates of an aggregate
/// (<see cref="BucketAggregate.PlayerSeconds"/>, <see cref="BucketAggregate.PlayerCoins"/>) lies above the pooled rate of
/// the same players, added to the community headline. The headline pools all players (sum of coins over sum of hours),
/// which for Crimson Fishing was ~4.4M/h while the top 5% of players made ~20M/h.
/// <para>
/// The per player values are the observed value of the folded periods (common items, residual and rare coins, after the
/// winsor cap and the ramp, see <see cref="PlayerTotals"/>). They exclude the formula costs the headline subtracts and the
/// promoted undeclared coins it adds. The figure therefore adds the offset (top rate minus pooled rate) to the headline
/// instead of scaling it by their ratio: a time based formula cost (bait per hour) is the same for both rates and cancels
/// out of the offset, and a pooled rate near 0 (cost heavy tasks such as Garden Visitors or Kuudra chests) can not blow
/// the figure up the way a ratio would.
/// </para>
/// </summary>
public static class TopPlayersRate
{
    /// <summary>Hours (weighted, decayed) a player needs to count: a short session's rate is mostly luck.</summary>
    internal const double MinPlayerHours = 1;
    /// <summary>Eligible players needed: with fewer the percentile is one or two players' luck.</summary>
    internal const int MinPlayers = 20;
    /// <summary>The percentile of the per player rates that is published.</summary>
    internal const double TopPercentile = 0.95;

    /// <summary>The top percentile rate minus the pooled rate of the eligible players (coins/h), and how many there were.</summary>
    internal record Spread(double Offset, int SampleSize);

    /// <summary>The published figure and its sample size, nulls when there is none.</summary>
    internal record Figure(double? CoinsPerHour, int? SampleSize)
    {
        public static readonly Figure None = new(null, null);
    }

    /// <summary>
    /// The spread of the per player rates in <paramref name="agg"/>, null with fewer than <see cref="MinPlayers"/> players of
    /// at least <see cref="MinPlayerHours"/> or a pooled rate of at most 0.
    /// </summary>
    internal static Spread SpreadOf(BucketAggregate agg)
    {
        var eligible = EligiblePlayers(agg);
        if (eligible.Count < MinPlayers)
            return null;
        var pooled = eligible.Sum(p => p.Coins) / eligible.Sum(p => p.Hours);
        if (pooled <= 0)
            return null;
        var top = Percentile(eligible.Select(p => p.Coins / p.Hours).ToList(), TopPercentile);
        return new Spread(top - pooled, eligible.Count);
    }

    /// <summary>
    /// <paramref name="communityRate"/> plus the offset of <paramref name="spread"/>, published only above <paramref name="headline"/>
    /// (the coins/hour the estimate shows) and only for a community rate above 0.
    /// </summary>
    internal static Figure FigureOf(Spread spread, double communityRate, double headline)
    {
        if (spread == null || communityRate <= 0)
            return Figure.None;
        var top = communityRate + spread.Offset;
        return top > headline ? new Figure(top, spread.SampleSize) : Figure.None;
    }

    /// <summary>
    /// The per player totals of <paramref name="task"/> over all stat buckets of <paramref name="snapshot"/> (the window
    /// and decay of the headline's global tier), in an aggregate that holds only them. Null when the task has no bucket.
    /// </summary>
    internal static BucketAggregate MergedPlayers(Dictionary<(string, byte), BucketAggregate> snapshot, string task)
    {
        BucketAggregate merged = null;
        for (byte b = 0; b < StatScoreService.BucketCount; b++)
        {
            if (!snapshot.TryGetValue((task, b), out var agg))
                continue;
            merged ??= new BucketAggregate { TaskName = task, Bucket = 255 };
            PlayerTotals.AddInto(merged.PlayerSeconds, agg.PlayerSeconds);
            PlayerTotals.AddInto(merged.PlayerCoins, agg.PlayerCoins);
        }
        return merged;
    }

    /// <summary>Players with at least <see cref="MinPlayerHours"/>, with their hours and coins.</summary>
    internal static List<(double Hours, double Coins)> EligiblePlayers(BucketAggregate agg)
    {
        if (agg == null)
            return [];
        return agg.PlayerSeconds
            .Select(e => (Hours: e.Value / 3600.0, Coins: agg.PlayerCoins.GetValueOrDefault(e.Key)))
            .Where(p => p.Hours >= MinPlayerHours && double.IsFinite(p.Coins))
            .ToList();
    }

    /// <summary>
    /// The <paramref name="p"/> percentile of <paramref name="values"/> with linear interpolation between the closest ranks
    /// (rank p * (n - 1) of the sorted values, as Excel's PERCENTILE.INC). NaN for no values.
    /// </summary>
    internal static double Percentile(IReadOnlyCollection<double> values, double p)
    {
        if (values.Count == 0)
            return double.NaN;
        var sorted = values.OrderBy(v => v).ToArray();
        var rank = Math.Clamp(p, 0, 1) * (sorted.Length - 1);
        var low = (int)Math.Floor(rank);
        var high = (int)Math.Ceiling(rank);
        return sorted[low] + (rank - low) * (sorted[high] - sorted[low]);
    }
}
