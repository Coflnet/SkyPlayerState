using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// What the published (weighted, <see cref="BazaarTaskPrice"/>) coins per hour mean when selling: the rate with the
/// bazaar drops at their instant-sell price instead, and how long one hour's bazaar loot takes to sell through sell
/// offers given the weekly demand (<see cref="BazaarMarket.WeeklyInstaBuys"/>).
/// <para>
/// Assumption: the player fills <see cref="AssumedMarketShare"/> of the buyers' demand (other sellers compete for the rest),
/// so hours = rate per hour / (weekly instant buys / 168 x share). Only bazaar drops worth at least
/// <see cref="SignificantValueShare"/> of the bazaar loot count (auction items have no volume here): the figure is their
/// value weighted time, the slowest item the slowest of them.
/// </para>
/// </summary>
public static class TaskSellAnalysis
{
    public const double AssumedMarketShare = 0.1;
    public const double SignificantValueShare = 0.02;
    private const double HoursPerWeek = 168;

    public record Result(double? InstaSellCoinsPerHour, TaskSellTime SellTime, string Note);

    /// <param name="drops">The published drops (costs rows included, they keep their price).</param>
    /// <param name="coinsPerHour">The published rate.</param>
    /// <param name="scale">Published rate per unit of drop value (the saturation), so the difference matches the headline.</param>
    /// <param name="market">Bazaar market of the price lookup the drops were valued with.</param>
    public static Result For(IEnumerable<TaskDropRate> drops, double coinsPerHour, double scale, IReadOnlyDictionary<string, BazaarMarket> market)
    {
        var sold = BazaarGains(drops, market).ToList();
        if (sold.Count == 0)
            return new Result(null, null, null);
        var instaSell = coinsPerHour - scale * sold.Sum(s => s.Drop.ContributionPerHour - s.Drop.RatePerHour * s.Market.InstaSell);
        var sellTime = SellTimeOf(sold);
        return new Result(instaSell, sellTime, NoteOf(coinsPerHour, instaSell, sellTime));
    }

    private record Sold(TaskDropRate Drop, BazaarMarket Market);

    private static IEnumerable<Sold> BazaarGains(IEnumerable<TaskDropRate> drops, IReadOnlyDictionary<string, BazaarMarket> market)
    {
        foreach (var drop in drops ?? [])
        {
            if (drop?.ItemTag == null || drop.ContributionPerHour <= 0 || drop.RatePerHour <= 0)
                continue;
            if (market.TryGetValue(drop.ItemTag, out var item) && item.InstaSell > 0)
                yield return new Sold(drop, item);
        }
    }

    /// <summary>Hours to sell one hour's <paramref name="ratePerHour"/> at the assumed share of the weekly demand, null without demand.</summary>
    internal static double? HoursToSell(double ratePerHour, long weeklyInstaBuys)
    {
        if (weeklyInstaBuys <= 0)
            return null;
        return ratePerHour / (weeklyInstaBuys / HoursPerWeek * AssumedMarketShare);
    }

    private static TaskSellTime SellTimeOf(List<Sold> sold)
    {
        var timed = sold.Select(s => (s.Drop, Hours: HoursToSell(s.Drop.RatePerHour, s.Market.WeeklyInstaBuys)))
            .Where(t => t.Hours != null).Select(t => (t.Drop, Hours: t.Hours!.Value)).ToList();
        var value = timed.Sum(t => t.Drop.ContributionPerHour);
        if (value <= 0)
            return null;
        // a tiny drop sold in bulk (3,000 Huge Mushrooms worth 1 coin each) would dominate the weighted time otherwise
        var significant = timed.Where(t => t.Drop.ContributionPerHour >= SignificantValueShare * value).ToList();
        if (significant.Count == 0)
            return null;
        var slowest = significant.MaxBy(t => t.Hours);
        return new TaskSellTime
        {
            Hours = significant.Sum(t => t.Drop.ContributionPerHour * t.Hours) / significant.Sum(t => t.Drop.ContributionPerHour),
            SlowestItemTag = slowest.Drop.ItemTag,
            SlowestItemHours = slowest.Hours,
            AssumedMarketShare = AssumedMarketShare
        };
    }

    private static string NoteOf(double coinsPerHour, double instaSell, TaskSellTime sellTime)
    {
        var difference = instaSell - coinsPerHour;
        var note = $"At insta-sell: {SimpleTaskFormatProvider.FormatPriceShort(instaSell)}/h ({Signed(difference)})";
        if (sellTime == null)
            return note;
        note += $". Selling an hour's loot via sell offers takes about {Duration(sellTime.Hours)}";
        if (sellTime.SlowestItemTag != null)
            note += $" (slowest: {TaskItemNames.Readable(sellTime.SlowestItemTag)}, {Duration(sellTime.SlowestItemHours ?? 0)})";
        return note;
    }

    private static string Signed(double coins)
        => (coins < 0 ? "-" : "+") + SimpleTaskFormatProvider.FormatPriceShort(Math.Abs(coins));

    /// <summary>"under 1 min", "40 min", "3 h", "2 days".</summary>
    internal static string Duration(double hours)
    {
        if (hours < 1.0 / 60)
            return "under 1 min";
        if (hours < 1)
            return $"{Math.Round(hours * 60)} min";
        if (hours < 48)
            return $"{Math.Round(hours)} h";
        return $"{Math.Round(hours / 24)} days";
    }
}

/// <summary>How long one hour's bazaar loot of a task takes to sell through sell offers (see <see cref="TaskSellAnalysis"/>).</summary>
public class TaskSellTime
{
    /// <summary>Value weighted hours over the bazaar drops worth at least 2% of the bazaar loot.</summary>
    public double Hours { get; set; }
    /// <summary>The slowest drop worth at least 2% of the bazaar loot.</summary>
    public string SlowestItemTag { get; set; }
    public double? SlowestItemHours { get; set; }
    /// <summary>Share of the buyers' weekly demand the player is assumed to fill.</summary>
    public double AssumedMarketShare { get; set; }
}
