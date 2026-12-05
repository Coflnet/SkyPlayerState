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
        return TakeVisible(ordered, ctx).Select(t => ToRecommendation(t, ctx)).ToList();
    }

    /// <summary>
    /// The best <see cref="MaxResults"/> tasks the player has not snoozed or disabled, plus the hidden ones ranked
    /// among them, which the engine lists as suppressed (so hiding the best task promotes the next one).
    /// </summary>
    private static List<TaskResult> TakeVisible(IEnumerable<TaskResult> ordered, RecommendationContext ctx)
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

    private static Recommendation ToRecommendation(TaskResult task, RecommendationContext ctx)
    {
        var doing = IsDoing(task, ctx);
        var steps = Steps(task, doing, ctx);
        var onClick = task.OnClick ?? task.Breakdown?.Warp;
        return new Recommendation
        {
            Kind = Kind,
            Id = IdOf(task),
            Type = RecommendationTypes.ActiveTask,
            Title = task.Name,
            Summary = MenuTitleNormalizer.StripColors(task.Message ?? ""),
            OnClick = HasTravel(task) ? TravelStep.NextClick(steps, onClick) : onClick,
            TaskName = task.Name,
            Value = ValueOf(task),
            Steps = steps,
            LiveStatus = doing ? $"In progress, {SimpleTaskFormatProvider.FormatPriceShort(task.ProfitPerHour)}/h expected" : null,
            Requirements = task.Breakdown?.Requirements,
            RequiredItems = task.Breakdown?.RequiredItems,
            Affordable = Affordable(task.Breakdown?.MissingItemsCost, ctx.Purse),
            DataState = DataStates.Fresh
        };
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

    private static bool HasTravel(TaskResult task) => !string.IsNullOrEmpty(task.Breakdown?.Warp);

    /// <summary>
    /// The task's steps; with a known warp a travel step comes first and replaces the task's own step that only
    /// repeats the warp.
    /// </summary>
    private static List<GuideStep> Steps(TaskResult task, bool doing, RecommendationContext ctx)
    {
        var status = doing ? GuideStepStatus.Doing : GuideStepStatus.Todo;
        var warp = task.Breakdown?.Warp;
        var own = (task.Breakdown?.Steps ?? [])
            .Where(s => string.IsNullOrEmpty(warp) || s.OnClick != warp)
            .Select(s => new GuideStep { Text = s.Text, OnClick = s.OnClick, Status = status });
        if (!HasTravel(task))
            return own.ToList();
        var destination = TravelStep.For(task.Breakdown.Island, warp);
        return own.Prepend(TravelStep.Step(destination, ctx)).ToList();
    }
}
