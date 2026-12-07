using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>A task upgrades are evaluated for, with the player's estimate of it (the personal rate when there is one).</summary>
public sealed record UpgradeTarget(string TaskName, TaskEstimate Estimate, bool IsCurrent)
{
    /// <summary>Coins per active hour the gain is scaled from (after the saturation penalty, like the displayed rate).</summary>
    public double Rate => Estimate.CoinsPerHour;
    public bool IsPersonal => Estimate.Source == "personal";
}

/// <summary>
/// Which tasks get upgrade advice: the task the player is doing (classifier's current task with activity in the last
/// <see cref="CurrentWindow"/>, after the first login) and the best visible active task candidate (<see cref="ActiveTaskProvider"/>),
/// at most <see cref="MaxTasks"/>, each only with a positive estimate. Reads only memoised task data of the context.
/// </summary>
public static class UpgradeTargets
{
    public const int MaxTasks = 2;
    public static readonly TimeSpan CurrentWindow = TimeSpan.FromHours(24);

    public static async Task<IReadOnlyList<UpgradeTarget>> Of(RecommendationContext ctx)
    {
        if (!ctx.HasTasks)
            return [];
        var estimates = (await ctx.TaskParams())?.ServerEstimates;
        if (estimates == null || estimates.Count == 0)
            return [];
        var names = new List<(string Name, bool Current)>();
        if (CurrentTask(ctx) is { } current)
            names.Add((current, true));
        if (await TopActiveTask(ctx) is { } top)
            names.Add((top, false));
        return names.DistinctBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .Select(n => Target(estimates, n.Name, n.Current))
            .OfType<UpgradeTarget>()
            .Take(MaxTasks)
            .ToList();
    }

    private static string? CurrentTask(RecommendationContext ctx)
    {
        var info = ctx.Info;
        if (string.IsNullOrEmpty(info?.CurrentTask))
            return null;
        // the last item of the running session is the latest activity; without one, when the task started
        var seenAt = info.CurrentSession?.LastItemTime is { } last && last != default ? last : info.CurrentTaskSince;
        return ctx.Now - seenAt <= CurrentWindow && !ctx.IsStale(seenAt) ? info.CurrentTask : null;
    }

    private static async Task<string?> TopActiveTask(RecommendationContext ctx)
        => (await ctx.AllTasks()).Where(ActiveTaskProvider.IsCandidate)
            .OrderByDescending(t => t.ProfitPerHour)
            .FirstOrDefault(t => ctx.Preferences.ItemSuppression(ActiveTaskProvider.Kind, ActiveTaskProvider.IdOf(t), ctx.Now) == null)
            ?.Name;

    private static UpgradeTarget? Target(Dictionary<string, TaskEstimate> estimates, string name, bool current)
    {
        var estimate = estimates.GetValueOrDefault(name)
            ?? estimates.FirstOrDefault(e => string.Equals(e.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        if (estimate == null || !double.IsFinite(estimate.CoinsPerHour) || estimate.CoinsPerHour <= 0)
            return null;
        return new UpgradeTarget(estimate.TaskName ?? name, estimate, current);
    }
}
