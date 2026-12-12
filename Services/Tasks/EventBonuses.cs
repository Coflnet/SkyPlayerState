using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The event bonuses of one task at estimate time (see <see cref="EventOnlyLoot"/>): per event it does not own, the value of
/// the event's stored drops at live prices over the hours folded while the event ran. Which bonuses count in the rate is the
/// caller's <see cref="EventSelection"/>; by default those of the events running now, so a bonus is gone the moment its event
/// ends. Every bonus with data is listed with a note, counted or not.
/// <para>
/// Community data only: the per player rows keep no event drops. An event runs a few real hours (the Spooky candy days are
/// one), so one player's own event sample is too thin to rate; the community bonus is added to the personal rate too.
/// </para>
/// </summary>
public static class EventBonuses
{
    /// <summary>Players with event time a pool needs before its bonus is used, like the rate's contributor gate.</summary>
    internal const int MinContributors = 3;

    /// <summary>
    /// Weighted event hours a pool needs before its bonus is used: a few minutes of event time is a sample of one lucky or
    /// unlucky stretch, not a rate.
    /// </summary>
    internal const double MinEventHours = 1;

    /// <summary>
    /// Players a bucket's pool needs to beat the global pool of the task: a bucket is a thin slice of the data, so it must
    /// be much better evidenced than the minimum before it overrides the pool of everyone.
    /// </summary>
    internal const int MinBucketContributors = 10;

    /// <summary>The bonuses, the per hour rate of the included ones (before saturation) and their drops.</summary>
    internal sealed record Result(List<TaskEventBonus> Bonuses, double IncludedRate, List<TaskDropRate> Drops)
    {
        public static Result Empty => new([], 0, []);
    }

    /// <summary>
    /// The bonuses of <paramref name="task"/> from the event pools of <paramref name="bucketAgg"/> (when it has enough players,
    /// null for the global tier) else <paramref name="globalAgg"/>. <paramref name="saturation"/> scales the published per
    /// hour figures like the task's rate.
    /// </summary>
    internal static Result For(MethodTask task, BucketAggregate bucketAgg, BucketAggregate globalAgg,
        Dictionary<string, double> prices, EventSelection selection, double saturation)
    {
        if (task == null || selection == null)
            return Result.Empty;
        var result = Result.Empty;
        var included = 0.0;
        foreach (var set in EventOnlyLoot.Sets)
        {
            var pool = PoolOf(set, task, bucketAgg, globalAgg);
            var rate = Rate(task, pool, prices);
            if (rate <= 0)
                continue;
            var state = selection.States.Get(set.Key);
            var include = selection.Includes(state);
            result.Bonuses.Add(Bonus(set, task, pool, rate * saturation, state, include, prices));
            if (!include)
                continue;
            included += rate;
            result.Drops.AddRange(Drops(task, pool, prices));
        }
        return result with { IncludedRate = included };
    }

    /// <summary>
    /// The bucket's pool of the event when many players (<see cref="MinBucketContributors"/>) are behind it, else the global
    /// one when it has the minimum evidence (<see cref="MinContributors"/> players, <see cref="MinEventHours"/> hours), else null.
    /// </summary>
    internal static EventAggregate PoolOf(EventLootSet set, MethodTask task, BucketAggregate bucketAgg, BucketAggregate globalAgg)
    {
        if (set.IsOwnedBy(task))
            return null;
        return Evidenced(bucketAgg, set.Key, MinBucketContributors) ?? Evidenced(globalAgg, set.Key, MinContributors);
    }

    private static EventAggregate Evidenced(BucketAggregate agg, string eventKey, int minContributors)
        => agg?.Events.GetValueOrDefault(eventKey) is { } pool && pool.Contributors >= minContributors
            && pool.WSeconds / 3600.0 >= MinEventHours ? pool : null;

    /// <summary>Coins per hour of the pool's drops (still foreign to the task) at live prices over its event hours.</summary>
    internal static double Rate(MethodTask task, EventAggregate pool, Dictionary<string, double> prices)
    {
        var hours = (pool?.WSeconds ?? 0) / 3600.0;
        if (hours <= 0)
            return 0;
        return ForeignCounts(task, pool).Sum(e => TaskEstimator.UnitValue(e.Key, prices) * e.Value) / hours;
    }

    /// <summary>
    /// The positive counts the bonus values. A tag the task now lists as a regular drop is its loot again (folded into the
    /// normal counts from then on), so older pool entries of it do not count twice.
    /// </summary>
    private static IEnumerable<KeyValuePair<string, double>> ForeignCounts(MethodTask task, EventAggregate pool)
        => pool.ItemCounts.Where(e => e.Value > 0 && EventOnlyLoot.IsForeign(e.Key, task));

    private static TaskEventBonus Bonus(EventLootSet set, MethodTask task, EventAggregate pool, double coinsPerHour,
        EventState state, bool included, Dictionary<string, double> prices)
    {
        var items = ForeignCounts(task, pool).OrderByDescending(e => TaskEstimator.UnitValue(e.Key, prices) * e.Value)
            .Select(e => e.Key).ToList();
        return new TaskEventBonus
        {
            Event = set.Key,
            Name = set.Name,
            CoinsPerHour = coinsPerHour,
            Items = items,
            Active = state?.Active ?? false,
            StatusKnown = state?.Known ?? false,
            Included = included,
            EndsAt = state?.EndsAt,
            NextStartAt = state?.NextStartAt,
            TrackedHours = pool.WSeconds / 3600.0,
            Contributors = pool.Contributors,
            Note = Note(set.Name, coinsPerHour, items, state, included)
        };
    }

    /// <summary>The task details line of one bonus, see <see cref="TaskEventBonus.Note"/>.</summary>
    internal static string Note(string eventName, double coinsPerHour, IEnumerable<string> items, EventState state, bool included)
    {
        var amount = $"+{SimpleTaskFormatProvider.FormatPriceShort(coinsPerHour)}/h";
        if (state?.Active == true)
            return $"{eventName} active: {amount} from {string.Join(", ", items.Select(ItemName))} ({(included ? "included" : "not included")})";
        if (included)
            return $"{eventName} drops ({amount}) included on request: event not running";
        if (state?.Known == false)
            return $"{eventName} drops ({amount}) not included: could not check whether the event runs";
        return $"{eventName} drops ({amount}) not included: event ended";
    }

    /// <summary>"GLOSSY_GEMSTONE" as "Glossy Gemstone", for notes (no item name lookup here).</summary>
    internal static string ItemName(string tag)
        => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tag.Replace('_', ' ').ToLowerInvariant());

    /// <summary>
    /// The included pool's drops for the published list, each at its rate over the event hours. Not saturation scaled: like the
    /// regular drops (<see cref="TaskEstimator.BuildDrops"/>) the list shows what the activity yields, only the coins per hour
    /// figures carry the saturation.
    /// </summary>
    private static IEnumerable<TaskDropRate> Drops(MethodTask task, EventAggregate pool, Dictionary<string, double> prices)
    {
        var hours = pool.WSeconds / 3600.0;
        return ForeignCounts(task, pool).Select(e => new TaskDropRate
        {
            ItemTag = e.Key,
            RatePerHour = e.Value / hours,
            PriceEach = TaskEstimator.LivePrice(e.Key, prices),
            ContributionPerHour = e.Value / hours * TaskEstimator.UnitValue(e.Key, prices),
            Kind = TaskDropRate.EventKind
        });
    }
}
