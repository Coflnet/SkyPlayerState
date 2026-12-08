using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Bazaar.Client.Api;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// 7-day median sell-offer (instant-buy) price of every bazaar product, for <see cref="BazaarTaskPrice"/>.
/// <para>
/// Source: SkyBazaar's <c>/api/bazaar/movement?hours=h</c> (generated client, <c>IBazaarApi.GetMovementAsync</c>)
/// answers every product's price from its 2-hourly history partition <c>h</c> hours back in one call
/// (<c>PreviousPrice</c> is the instant-buy price without <c>usebuyOrders</c>). That partition table keeps 7 days.
/// One sample every <see cref="SampleSpacing"/> (27 over the window) is kept, keyed by its partition time, so the
/// hourly background refresh fetches only the samples it does not hold yet (one every 6 hours after the startup
/// backfill) and drops those that left the window. Estimates read <see cref="Current"/> and never call the client.
/// </para>
/// A product needs <see cref="MinSamples"/> samples (a day) for a median; without one the caller uses the current price.
/// </summary>
public class BazaarWeeklyMedians(IBazaarApi bazaarApi, ILogger<BazaarWeeklyMedians> logger)
{
    internal static readonly TimeSpan Window = TimeSpan.FromDays(7);
    internal static readonly TimeSpan SampleSpacing = TimeSpan.FromHours(6);
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(1);
    internal const int MinSamples = 4;
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(10);
    private readonly PeriodicRefresh refresh = new(RefreshInterval);
    // only touched by the single-flight refresh
    private readonly Dictionary<DateTime, Dictionary<string, double>> samples = new();
    private volatile IReadOnlyDictionary<string, double> current = new Dictionary<string, double>();

    /// <summary>Fewest products a sample needs to count (a partition still being written holds fewer).</summary>
    internal int MinSampleEntries { get; set; } = TaskPriceService.DefaultMinSourceEntries;

    /// <summary>Median sell-offer price per product with at least <see cref="MinSamples"/> samples.</summary>
    public IReadOnlyDictionary<string, double> Current => current;

    /// <summary>Starts a background refresh when due; never waits for it (the returned task is for tests).</summary>
    public Task RefreshIfDue(DateTime now) => refresh.RunIfDue(now, () => Update(now));

    /// <summary>The partition times sampled at <paramref name="now"/>: 6-hour aligned, newest at least 6 hours back, all within 7 days.</summary>
    internal static List<DateTime> SampleTimes(DateTime now)
    {
        var anchor = new DateTime(now.Ticks / SampleSpacing.Ticks * SampleSpacing.Ticks, now.Kind);
        var times = new List<DateTime>();
        for (var time = anchor - SampleSpacing; now - time < Window; time -= SampleSpacing)
            times.Add(time);
        return times;
    }

    /// <summary>
    /// The <c>hours</c> argument selecting the partition at <paramref name="time"/>: SkyBazaar rounds now - hours down
    /// to 2 hours, which lands on <paramref name="time"/> for any clock difference under 30 minutes.
    /// </summary>
    internal static int HoursBack(DateTime time, DateTime now) => (int)Math.Floor((now - time).TotalHours - 0.5);

    private async Task Update(DateTime now)
    {
        var wanted = SampleTimes(now);
        foreach (var old in samples.Keys.Except(wanted).ToList())
            samples.Remove(old);
        foreach (var time in wanted.Where(t => !samples.ContainsKey(t)))
            await TryFetch(time, now);
        current = Medians(samples.Values);
    }

    private async Task TryFetch(DateTime time, DateTime now)
    {
        try
        {
            using var cts = new CancellationTokenSource(FetchTimeout);
            var movement = await bazaarApi.GetMovementAsync(HoursBack(time, now), false, 0, cts.Token);
            if (movement == null || movement.Count < MinSampleEntries)
                return;
            samples[time] = movement.Where(m => m?.ItemId != null && m.PreviousPrice > 0)
                .GroupBy(m => m.ItemId).ToDictionary(g => g.Key, g => g.First().PreviousPrice);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "bazaar price sample of {time} unavailable, retrying next refresh", time);
        }
    }

    internal static Dictionary<string, double> Medians(IEnumerable<Dictionary<string, double>> samples)
    {
        var byProduct = new Dictionary<string, List<double>>();
        foreach (var (product, price) in samples.SelectMany(s => s))
        {
            if (!byProduct.TryGetValue(product, out var prices))
                byProduct[product] = prices = new List<double>();
            prices.Add(price);
        }
        return byProduct.Where(p => p.Value.Count >= MinSamples).ToDictionary(p => p.Key, p => LowerMedian(p.Value));
    }

    /// <summary>Lower median, like <see cref="PriceHistory"/>: always a price that was observed.</summary>
    private static double LowerMedian(List<double> values)
    {
        values.Sort();
        return values[(values.Count - 1) / 2];
    }
}
