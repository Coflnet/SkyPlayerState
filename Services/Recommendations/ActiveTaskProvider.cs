using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The best active task by coins per hour among those that are accessible and whose requirements are not known to
/// be unmet (unknown requirements do not block, as everywhere else in the task system); the next best follow as
/// alternatives. Tasks the known purse cannot equip are marked <see cref="Recommendation.Affordable"/> false, not hidden.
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
        if (!ctx.HasTasks)
            return [];
        var tasks = await ctx.AllTasks();
        var ordered = tasks.Where(IsCandidate).OrderByDescending(t => t.ProfitPerHour);
        var parameters = await ctx.TaskParams();
        var bazaar = PrepSteps.BazaarTags(parameters);
        var tags = ClickPurchases.TagsByName(parameters);
        return TakeVisible(ordered, ctx).Select(t => ToRecommendation(t, ctx, bazaar, tags)).ToList();
    }

    /// <summary>
    /// The best <see cref="MaxResults"/> tasks the player has not snoozed or disabled, plus the hidden ones ranked
    /// among them, which the engine lists as suppressed (so hiding the best task promotes the next one).
    /// </summary>
    internal static List<TaskResult> TakeVisible(IEnumerable<TaskResult> ordered, RecommendationContext ctx)
    {
        var result = new List<TaskResult>();
        var visible = 0;
        foreach (var task in ordered.TakeWhile(_ => visible < MaxResults))
        {
            if (ctx.Preferences.ItemSuppression(Kind, IdOf(task), ctx.Now) == null)
                visible++;
            result.Add(task);
        }
        return result;
    }

    /// <summary>Active (not passive or limited), accessible, requirements not known unmet, positive coins per hour.</summary>
    internal static bool IsCandidate(TaskResult task)
        => task.Type == TaskType.Active && !task.MostlyPassive && task.IsAccessible
           && task.Breakdown?.RequirementsMet != false && task.ProfitPerHour > 0;

    internal static string IdOf(TaskResult task) => $"{Kind}:{task.Name}";

    private static Recommendation ToRecommendation(TaskResult task, RecommendationContext ctx, IReadOnlySet<string> bazaar,
        IReadOnlyDictionary<string, string> tags)
    {
        var doing = IsDoing(task, ctx);
        var prep = PrepSteps.For(task, ctx, bazaar, doing);
        var steps = Steps(task, doing, ctx, prep, tags);
        var onClick = task.OnClick ?? task.Breakdown?.Warp;
        var item = new Recommendation
        {
            Kind = Kind,
            Id = IdOf(task),
            Type = RecommendationTypes.ActiveTask,
            Title = task.Name,
            Summary = MenuTitleNormalizer.StripColors(task.Message ?? ""),
            OnClick = ClickOf(task, steps, prep, onClick),
            TaskName = task.Name,
            Value = ValueOf(task),
            Steps = steps,
            LiveStatus = doing ? $"In progress, {SimpleTaskFormatProvider.FormatPriceShort(task.ProfitPerHour)}/h expected" : null,
            Requirements = task.Breakdown?.Requirements,
            RequiredItems = task.Breakdown?.RequiredItems,
            Affordable = Affordable(task.Breakdown?.MissingItemsCost, ctx.Purse),
            DataState = DataStates.Fresh
        };
        OpenBuyOrders.Apply(item, ctx);
        return item;
    }

    private static ValueEstimate ValueOf(TaskResult task) => new()
    {
        CoinsPerHour = task.ProfitPerHour,
        RateBasis = "active_hour",
        UpfrontCost = task.Breakdown?.MissingItemsCost,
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
