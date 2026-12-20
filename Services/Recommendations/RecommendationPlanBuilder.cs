using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Sorts the recommendations of one evaluation into a <see cref="RecommendationPlan"/>.</summary>
internal static class RecommendationPlanBuilder
{
    public static RecommendationPlan Build(IEnumerable<Recommendation> items, IReadOnlyDictionary<string, RecommendationKindInfo> kinds,
        RecommendationPreferences preferences, IEnumerable<SuppressedRecommendation> hiddenKinds,
        IEnumerable<RecommendationProviderStatus> status, DateTime now)
    {
        var plan = new RecommendationPlan { GeneratedAt = now, ProviderStatus = status.ToList(), Suppressed = hiddenKinds.ToList() };
        var visible = new List<Recommendation>();
        foreach (var item in items)
            AddVisibleOrSuppressed(item, preferences, now, visible, plan.Suppressed);
        Fill(plan, visible, kinds, now);
        return plan;
    }

    private static void AddVisibleOrSuppressed(Recommendation item, RecommendationPreferences preferences, DateTime now,
        List<Recommendation> visible, List<SuppressedRecommendation> suppressed)
    {
        var entry = preferences.ItemSuppression(item.Kind, item.Id, now);
        if (entry == null)
        {
            visible.Add(item);
            return;
        }
        suppressed.Add(new SuppressedRecommendation
        {
            Kind = item.Kind, ItemId = item.Id, Title = item.Title, Reason = entry.Reason, SnoozedUntil = entry.SnoozedUntil
        });
    }

    private static void Fill(RecommendationPlan plan, List<Recommendation> visible, IReadOnlyDictionary<string, RecommendationKindInfo> kinds, DateTime now)
    {
        plan.Scans = visible.Where(i => i.Type == RecommendationTypes.Scan).ToList();
        var activeTasks = OrderActiveTasks(visible.Where(i => i.Type == RecommendationTypes.ActiveTask), now);
        plan.ActiveTask = activeTasks.FirstOrDefault();
        plan.ActiveTaskAlternatives = activeTasks.Skip(1).ToList();
        plan.TaskCompanions = visible.Where(i => i.Type == RecommendationTypes.Companion).ToList();
        plan.Companions = plan.TaskCompanions.Where(c => plan.ActiveTask != null && c.AttachTo == plan.ActiveTask.Id).ToList();
        plan.Investments = SortInvestments(visible.Where(i => i.Type == RecommendationTypes.Investment));
        plan.Checklist = SortChecklist(visible.Where(i => RecommendationTypes.IsChecklist(i.Type)), kinds, now);
        plan.NextEventAt = NextEventAt(plan, now);
    }

    private const string ActiveRateBasis = "active_hour";

    /// <summary>
    /// Shortest payback in calendar time first, so wall-clock investments (minion setups, greenhouse) and active-hour ones
    /// (upgrades) compare in one unit: a free investment with a gain (no upfront cost or grind payback) is first, then <c>PaybackDays</c>,
    /// or <c>PaybackHours / 24</c> when the rate is not per active hour. An active-hour item without <c>PaybackDays</c>
    /// (no tracked weekly hours) has no calendar time and sorts as unknown, last, like one without any payback.
    /// Ties go to the bigger <c>CoinsPerHour</c> (not converted to calendar time: it needs weekly hours that are not
    /// on the item), then the id, so the order is stable across sources. <c>PaybackHours</c> itself is not changed.
    /// </summary>
    internal static List<Recommendation> SortInvestments(IEnumerable<Recommendation> items)
        => items.OrderBy(PaybackSortKey)
            .ThenByDescending(i => i.Value?.CoinsPerHour ?? double.MinValue)
            .ThenBy(i => i.Id, StringComparer.Ordinal)
            .ToList();

    private static double PaybackSortKey(Recommendation item)
        => IsFreeWithGain(item.Value) ? 0 : CalendarPaybackDays(item.Value) ?? double.MaxValue;

    private static double? CalendarPaybackDays(ValueEstimate? value)
    {
        if (value == null)
            return null;
        if (value.PaybackDays is { } days)
            return days;
        return value.RateBasis == ActiveRateBasis ? null : value.PaybackHours / 24;
    }

    private static bool IsFreeWithGain(ValueEstimate? value)
        => value is { UpfrontCost: 0, CoinsPerHour: > 0 } && value.PaybackHours is not > 0;

    /// <summary>The earliest future due time of the checklist, scans and active tasks (a task waiting for a buy order is due later).</summary>
    internal static DateTime? NextEventAt(RecommendationPlan plan, DateTime now)
        => plan.Checklist.Concat(plan.Scans).Append(plan.ActiveTask).Concat(plan.ActiveTaskAlternatives)
            .SelectMany(i => new[] { i?.DueAt, i?.RefreshAt }).Where(t => t > now).Min();

    /// <summary>
    /// Due tasks first, then tasks waiting for buy orders. Within each group prefer affordable tasks with verified requirements.
    /// </summary>
    internal static List<Recommendation> OrderActiveTasks(IEnumerable<Recommendation> tasks, DateTime now)
        => tasks.OrderByDescending(i => i.IsDue(now))
            .ThenBy(i => i.Affordable == false)
            .ThenBy(i => ActiveTaskProvider.Unverified(i.Requirements, i.RequiredItems))
            .ThenByDescending(i => i.Value?.CoinsPerHour)
            .ToList();

    private const string PassiveRateBasis = "wall_hour";

    /// <summary>
    /// Due first; among them an item with a filled buy order to claim (<see cref="OpenBuyOrders.IsResumable"/>), then by
    /// profit of one cycle per active minute (unknown last), then by coins per hour.
    /// </summary>
    internal static List<Recommendation> SortChecklist(IEnumerable<Recommendation> items, IReadOnlyDictionary<string, RecommendationKindInfo> kinds, DateTime now)
        => items
            .OrderByDescending(i => i.IsDue(now))
            .ThenByDescending(OpenBuyOrders.IsResumable)
            .ThenByDescending(i => ProfitPerActiveMinute(i, kinds.GetValueOrDefault(i.Kind)) ?? double.MinValue)
            .ThenByDescending(i => i.Value?.CoinsPerHour ?? double.MinValue)
            .ThenBy(i => i.DueAt ?? DateTime.MinValue)
            .ThenBy(i => i.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// One-cycle profit divided by the attention it costs; null when either is unknown. Passive slots (Kat, forge) carry
    /// their cycle profit for display only: ranking them by it would put them above every item without one regardless of
    /// the amount, so they rank by their rate like before.
    /// </summary>
    internal static double? ProfitPerActiveMinute(Recommendation item, RecommendationKindInfo kind)
    {
        if (item.Value?.RateBasis == PassiveRateBasis)
            return null;
        var profit = item.Value?.OneOffProfit;
        var minutes = item.Value?.ActiveMinutes ?? kind?.DefaultActiveMinutesExpected;
        if (profit == null || minutes is not > 0 || !double.IsFinite(minutes.Value) || !double.IsFinite(profit.Value))
            return null;
        return profit / minutes;
    }
}
