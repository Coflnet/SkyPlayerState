using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Accessible active tasks with no known unmet requirements, ranked by affordability, verified requirements and coins per hour.
/// Tasks the known purse cannot equip can still appear as alternatives, marked <see cref="Recommendation.Affordable"/> false.
/// </summary>
public class ActiveTaskProvider : IRecommendationProvider
{
    public const string Kind = "active_task";
    private const int MaxResults = 6;
    /// <summary>The current task counts as being done when it saw activity this recently.</summary>
    private static readonly TimeSpan DoingWindow = TimeSpan.FromMinutes(15);

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Active task", Group = "Tasks", OpenEndedActiveMinutes = 60, NeedsTaskList = true },
    ];

    public async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        return (await ctx.ActiveTasks()).Select(c => c.Item).ToList();
    }

    internal record Candidate(TaskResult Task, Recommendation Item);

    /// <summary>Keep the top tasks including hidden entries for the suppressed list. Reserve a place for a due
    /// task when all the leaders are waiting for Bazaar orders.</summary>
    internal static async Task<List<Candidate>> Candidates(RecommendationContext ctx)
    {
        if (!ctx.HasTasks)
            return [];
        var tasks = await ctx.AllTasks();
        var parameters = await ctx.TaskParams();
        var bazaar = PrepSteps.BazaarTags(parameters);
        var tags = ClickPurchases.TagsByName(parameters);
        var purse = ctx.Purse;
        var ranked = tasks.Where(IsCandidate)
            .OrderBy(t => GearAffordable(t, purse) == false)
            .ThenBy(t => Unverified(t.Breakdown?.Requirements, t.Breakdown?.RequiredItems))
            .ThenByDescending(t => t.ProfitPerHour);
        var result = new List<Candidate>();
        var visible = 0;
        var hasDue = false;
        foreach (var task in ranked)
        {
            var item = ToRecommendation(task, ctx, bazaar, tags);
            var hidden = ctx.Preferences.ItemSuppression(Kind, item.Id, ctx.Now) != null;
            if (visible == MaxResults)
            {
                if (hidden || !item.IsDue(ctx.Now))
                    continue;
                result[^1] = new(task, item);
                break;
            }
            result.Add(new(task, item));
            if (!hidden)
            {
                hasDue |= item.IsDue(ctx.Now);
                if (++visible == MaxResults && hasDue)
                    break;
            }
        }
        return result.OrderByDescending(c => c.Item.IsDue(ctx.Now)).ToList();
    }

    /// <summary>Active (not passive or limited), accessible, requirements not known unmet, positive coins per hour.</summary>
    internal static bool IsCandidate(TaskResult task)
        => task.Type == TaskType.Active && !task.MostlyPassive && task.IsAccessible
           && task.Breakdown?.RequirementsMet != false && task.ProfitPerHour > 0 && !IsIslandTracker(task);

    /// <summary>Island trackers are catch-all earners that duplicate the periods of the specific method, they only belong in the task list.</summary>
    private static bool IsIslandTracker(TaskResult task) => task.Breakdown?.Category == "Island";

    internal static string IdOf(TaskResult task) => $"{Kind}:{task.Name}";

    private static Recommendation ToRecommendation(TaskResult task, RecommendationContext ctx, IReadOnlySet<string> bazaar,
        IReadOnlyDictionary<string, string> tags)
    {
        var doing = IsDoing(task, ctx);
        var prep = PrepSteps.For(task, ctx, bazaar, doing);
        var steps = Steps(task, doing, ctx, prep, tags);
        var onClick = task.OnClick ?? task.Breakdown?.Warp;
        var cost = HasUnpricedGear(task.Breakdown?.RequiredItems) ? null : task.Breakdown?.MissingItemsCost;
        var item = new Recommendation
        {
            Kind = Kind,
            Id = IdOf(task),
            Type = RecommendationTypes.ActiveTask,
            Title = task.Name,
            Summary = MenuTitleNormalizer.StripColors(task.Message ?? ""),
            OnClick = ClickOf(task, steps, prep, onClick),
            TaskName = task.Name,
            ExpiresAt = task.AvailableUntil,
            Value = ValueOf(task, cost),
            Steps = steps,
            LiveStatus = doing ? $"In progress, {SimpleTaskFormatProvider.FormatPriceShort(task.ProfitPerHour)}/h expected" : null,
            Requirements = task.Breakdown?.Requirements,
            RequiredItems = task.Breakdown?.RequiredItems,
            Affordable = GearAffordable(task, ctx.Purse),
            DataState = DataStates.Fresh
        };
        OpenBuyOrders.Apply(item, ctx);
        return item;
    }

    // No declared requirement is different from a hard requirement we could not verify.
    internal static bool Unverified(IEnumerable<TaskRequirement> requirements, IEnumerable<RequiredItem> gear)
        => requirements?.Any(r => r.Hard && r.Met == null) == true || gear?.Any(i => i.Owned == null) == true;

    internal static bool HasUnpricedGear(IEnumerable<RequiredItem>? items)
        => items?.Any(i => i.Owned == null || i.Owned == false && (i.EstimatedPrice <= 0 || i.Source != null && i.Source.ShopPrice != i.EstimatedPrice)) == true;

    // An alternative source (e.g. 50 Pests instead of an auction purchase) can make a market price optional.
    private static bool? GearAffordable(TaskResult task, long? purse)
    {
        var gear = task.Breakdown?.RequiredItems;
        if (!HasUnpricedGear(gear))
            return Affordable(task.Breakdown?.MissingItemsCost, purse);
        var known = gear!.Where(i => i.Owned == false && i.Source == null && i.EstimatedPrice > 0).Sum(i => i.EstimatedPrice);
        return known > purse ? false : null;
    }

    private static ValueEstimate ValueOf(TaskResult task, long? cost) => new()
    {
        CoinsPerHour = task.ProfitPerHour,
        RateBasis = "active_hour",
        UpfrontCost = cost,
        Basis = task.Breakdown?.Source,
        Confidence = task.Breakdown?.TrackedHours > 1 ? "high" : "medium"
    };

    /// <summary>False when the known purse is below the cost of the missing gear; null when either is unknown.</summary>
    internal static bool? Affordable(long? missingItemsCost, long? purse)
    {
        if (missingItemsCost == null || purse == null)
            return null;
        return missingItemsCost <= purse;
    }

    /// <summary>
    /// The player is doing this task now: it is the classifier's current task and the session saw activity recently,
    /// after the first login (activity before it may stem from an anonymous session).
    /// </summary>
    internal static bool IsDoing(TaskResult task, RecommendationContext ctx)
    {
        var info = ctx.Info;
        if (info?.CurrentTask == null || !string.Equals(info.CurrentTask, task.Name, StringComparison.OrdinalIgnoreCase))
            return false;
        var seenAt = info.CurrentSession?.LastItemTime ?? info.CurrentTaskSince;
        return ctx.Now - seenAt < DoingWindow && !ctx.IsStale(seenAt);
    }

    /// <summary>
    /// The click of the first step still to do. A prep step without a click gives none (the task warp would skip it); a
    /// task without prep or travel keeps its own click.
    /// </summary>
    private static string ClickOf(TaskResult task, List<GuideStep> steps, List<GuideStep> prep, string onClick)
    {
        if (!HasTravel(task) && prep.Count == 0)
            return onClick;
        var first = steps.FirstOrDefault(s => s.Status != GuideStepStatus.Done);
        return prep.Contains(first) ? first.OnClick : TravelStep.NextClick(steps, onClick);
    }

    private static bool HasTravel(TaskResult task) => HasTravel(task.Breakdown);

    private static bool HasTravel(MethodBreakdown breakdown) => !string.IsNullOrEmpty(breakdown?.Warp);

    /// <summary>
    /// The steps in order: what this player still has to get (<see cref="PrepSteps"/>), the travel step, then the task's own
    /// steps. With a known warp the travel step replaces the task's own step that only repeats the warp, and the static
    /// "Get X first" lines are dropped, as the prep steps say it for what the player is actually missing.
    /// </summary>
    private static List<GuideStep> Steps(TaskResult task, bool doing, RecommendationContext ctx, List<GuideStep> prep,
        IReadOnlyDictionary<string, string> tags)
    {
        var status = doing ? GuideStepStatus.Doing : GuideStepStatus.Todo;
        var warp = task.Breakdown?.Warp;
        var steps = new List<GuideStep>(prep);
        if (HasTravel(task))
            steps.Add(WarpStep(TravelStep.For(task.Breakdown.Island, warp), ctx));
        var own = (task.Breakdown?.Steps ?? [])
            .Where(s => !s.FromRequiredItem && (string.IsNullOrEmpty(warp) || s.OnClick != warp));
        if (HasTravel(task))
            own = TravelCoverage.WithoutRepeatedTravel(own, task.Breakdown);
        steps.AddRange(own.Select(s => OwnStep(s, task.Breakdown, status, tags, ctx)));
        return steps;
    }

    /// <summary>The warp step, remembering where it leads so the focus can recheck it against the player's location.</summary>
    private static GuideStep WarpStep(TravelDestination destination, RecommendationContext ctx)
    {
        var step = TravelStep.Step(destination, ctx);
        step.Travel = new StepTravel { Island = destination.Island, Zones = destination.Zones?.ToList() };
        return step;
    }

    private static GuideStep OwnStep(TaskStep step, MethodBreakdown breakdown, string status, IReadOnlyDictionary<string, string> tags,
        RecommendationContext ctx)
    {
        var travel = HasTravel(breakdown) ? TravelCoverage.GoToTravel(step, breakdown) : null;
        return new GuideStep
        {
            Text = step.Text, OnClick = step.OnClick, Purchase = ClickPurchases.For(step.OnClick, tags), Travel = travel,
            Status = travel != null && TravelCoverage.IsInAnyZone(travel.Zones, ctx) ? GuideStepStatus.Done : status
        };
    }
}
