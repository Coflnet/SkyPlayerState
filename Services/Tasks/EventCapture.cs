using System;
using System.Collections.Generic;
using System.Linq;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>One folded period's share of one event: the seconds folded while it ran and its drops foreign to the task.</summary>
public sealed record EventShare(string EventKey, double Seconds, IReadOnlyDictionary<string, int> Loot, double LootScale = 1);

/// <summary>
/// What a folded period of a task that does not own an event adds to that event's separate pool (see
/// <see cref="EventOnlyLoot"/>): the event's foreign drops and the seconds the event ran during the period. The bonus rate is
/// the drops' value over these seconds only, so it is not diluted by the hours outside the event.
/// <para>
/// "The event ran" is taken from the event window at the period's time (<see cref="SkyblockEvent.Check"/>, sampled across
/// the period, with the mayor of the running term), not from the drops: most periods during an event yield none of a
/// rare-ish drop (a 10 minute mining period finds a Glossy Gemstone or not), so counting only periods with drops would
/// inflate the rate. Drops never prove the event either (that counted only the periods with drops as event time, which biases
/// the rate upward, and let bought candy make a period count as event time).
/// </para>
/// <para>
/// When the window is uncertain for any part of the period (unknown mayor, a Foxy extra event, an unknown minister, the lag
/// after a term change) the period adds nothing, neither seconds nor drops: dropping both sides of the ratio leaves the rate
/// unbiased, it only costs data.
/// </para>
/// </summary>
public static class EventCapture
{
    private static readonly TimeSpan SampleStep = TimeSpan.FromMinutes(1);
    private const int MaxSamples = 240;

    /// <summary>
    /// The period's shares of every event the task does not own that ran during it. <paramref name="items"/> are the period's
    /// items after the received-from-market/trade subtraction (see <see cref="TaskPeriodFolder.SubtractReceived"/>), so bought
    /// event items are not drops; <paramref name="seconds"/> are the period's folded seconds (before the ramp weight).
    /// </summary>
    public static List<EventShare> Of(Period period, IReadOnlyDictionary<string, int> items, MethodTask task, double seconds,
        MayorSnapshot mayor)
    {
        var result = new List<EventShare>();
        if (task == null || period == null || seconds <= 0)
            return result;
        foreach (var set in EventOnlyLoot.Sets)
        {
            var share = ShareOf(set, period, items ?? new Dictionary<string, int>(), task, seconds, mayor);
            if (share != null)
                result.Add(share);
        }
        return result;
    }

    private static EventShare ShareOf(EventLootSet set, Period period, IReadOnlyDictionary<string, int> items, MethodTask task,
        double seconds, MayorSnapshot mayor)
    {
        if (set.IsOwnedBy(task))
            return null;
        var coverage = CoverageOf(set.WindowFor(task), period.StartTime, period.EndTime, mayor);
        if (!coverage.Certain || coverage.Fraction <= 0)
            return null;
        return new EventShare(set.Key, seconds * coverage.Fraction, EventOnlyLoot.ForeignLoot(set, items, task));
    }

    /// <summary>The share of a period during which an event plainly ran, and whether the window was certain all along.</summary>
    internal readonly record struct Coverage(double Fraction, bool Certain);

    /// <summary>
    /// Share of <paramref name="start"/>..<paramref name="end"/> during which the event plainly ran (see
    /// <see cref="EventState.Active"/>), sampled at most every minute. The Spooky candy days are one real hour, so a period
    /// often straddles their start or end.
    /// </summary>
    public static double ActiveFraction(EventLootSet set, DateTime start, DateTime end, MayorSnapshot mayor)
        => CoverageOf(set.Window, start, end, mayor).Fraction;

    internal static Coverage CoverageOf(SkyblockEvent window, DateTime start, DateTime end, MayorSnapshot mayor)
    {
        var duration = end - start;
        var samples = duration <= TimeSpan.Zero ? 1 : (int)Math.Clamp(Math.Ceiling(duration / SampleStep), 1, MaxSamples);
        var running = 0;
        var certain = true;
        for (var i = 0; i < samples; i++)
        {
            var at = duration <= TimeSpan.Zero ? start : start + duration * ((i + 0.5) / samples);
            var availability = window.Check(at, mayor);
            if (EventState.IsPlainlyRunning(availability))
                running++;
            else if (availability.Available)
                certain = false;
        }
        return new Coverage((double)running / samples, certain);
    }

    /// <summary>
    /// Caps the drops of each share at <paramref name="factor"/> times the value the pool's own rate predicts for the share's
    /// seconds, like the normal fold winsorizes against the bucket rate: one outlier period (a lucky or foreign haul) must not
    /// dominate a pool. Without a pool rate to compare to (new or thin pool) the shares stay as they are.
    /// </summary>
    internal static List<EventShare> Winsorized(List<EventShare> shares, MethodTask task, BucketAggregate pooled,
        Dictionary<string, double> prices, double factor, double minPoolHours)
    {
        return shares.Select(share => Winsorized(share, task, pooled?.Events.GetValueOrDefault(share.EventKey), prices, factor,
            minPoolHours)).ToList();
    }

    private static EventShare Winsorized(EventShare share, MethodTask task, EventAggregate pool, Dictionary<string, double> prices,
        double factor, double minPoolHours)
    {
        if (pool == null || pool.WSeconds / 3600.0 < minPoolHours)
            return share;
        var cap = factor * EventBonuses.Rate(task, pool, prices) * share.Seconds / 3600.0;
        var value = share.Loot.Sum(e => TaskEstimator.UnitValue(e.Key, prices) * e.Value);
        return cap > 0 && value > cap ? share with { LootScale = cap / value } : share;
    }
}

/// <summary>
/// Merged, decayed view of one event's pool in one task and bucket: weighted seconds folded while the event ran per player
/// and the weighted counts of its drops.
/// </summary>
public class EventAggregate
{
    public Dictionary<string, double> PlayerSeconds = new();
    public Dictionary<string, double> ItemCounts = new(StringComparer.OrdinalIgnoreCase);

    public double WSeconds => PlayerSeconds.Values.Sum();

    /// <summary>Players with event time, the evidence gate of the bonus (like the rate's contributors).</summary>
    public int Contributors => PlayerSeconds.Count(p => p.Value > 0);

    internal void Add(EventAggregate other, double weight = 1)
    {
        PlayerTotals.AddInto(PlayerSeconds, other.PlayerSeconds, weight);
        PlayerTotals.AddInto(ItemCounts, other.ItemCounts, weight);
    }
}

/// <summary>
/// Storage of the event pools in the day rows (<see cref="TaskBucketAggregateRow.EventPlayerSeconds"/>,
/// <see cref="TaskBucketAggregateRow.EventItemCounts"/>): flat maps keyed "eventKey|player" and "eventKey|TAG", so the
/// rows keep the driver's plain <c>map&lt;text, double&gt;</c> type. Rows written before the pools existed have null maps and
/// add nothing.
/// </summary>
public static class EventPool
{
    private const char Separator = '|';

    internal static string Entry(string eventKey, string suffix) => eventKey + Separator + suffix;

    internal static bool TrySplit(string entry, out string eventKey, out string suffix)
    {
        var at = entry?.IndexOf(Separator) ?? -1;
        eventKey = at > 0 ? entry[..at] : null;
        suffix = at > 0 ? entry[(at + 1)..] : null;
        return at > 0;
    }

    /// <summary>Adds one period's shares times the ramp <paramref name="weight"/> to the pending maps.</summary>
    internal static void Add(Dictionary<string, double> playerSeconds, Dictionary<string, double> itemCounts,
        string playerUuid, IEnumerable<EventShare> shares, double weight)
    {
        var player = playerUuid ?? "unknown";
        foreach (var share in shares)
        {
            var key = Entry(share.EventKey, player);
            playerSeconds[key] = playerSeconds.GetValueOrDefault(key) + share.Seconds * weight;
            foreach (var (tag, count) in share.Loot)
            {
                var item = Entry(share.EventKey, tag);
                itemCounts[item] = itemCounts.GetValueOrDefault(item) + count * share.LootScale * weight;
            }
        }
    }

    /// <summary>Adds a day row's pools, scaled by its decay <paramref name="weight"/>, to the merged aggregate.</summary>
    internal static void AddRow(BucketAggregate agg, TaskBucketAggregateRow row, double weight)
    {
        AddEntries(agg, row.EventPlayerSeconds, weight, e => e.PlayerSeconds);
        AddEntries(agg, row.EventItemCounts, weight, e => e.ItemCounts);
    }

    private static void AddEntries(BucketAggregate agg, Dictionary<string, double> entries, double weight,
        Func<EventAggregate, Dictionary<string, double>> target)
    {
        if (entries == null)
            return;
        foreach (var (entry, value) in entries)
        {
            if (!TrySplit(entry, out var eventKey, out var suffix))
                continue;
            var map = target(EventOf(agg, eventKey));
            map[suffix] = map.GetValueOrDefault(suffix) + value * weight;
        }
    }

    private static EventAggregate EventOf(BucketAggregate agg, string eventKey)
    {
        if (!agg.Events.TryGetValue(eventKey, out var pool))
            agg.Events[eventKey] = pool = new EventAggregate();
        return pool;
    }

    /// <summary>Adds the pools of <paramref name="source"/> to <paramref name="merged"/> (stat buckets merged into the global view).</summary>
    internal static void Merge(BucketAggregate merged, BucketAggregate source)
    {
        foreach (var (eventKey, pool) in source.Events)
            EventOf(merged, eventKey).Add(pool);
    }
}
