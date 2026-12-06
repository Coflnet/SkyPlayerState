using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Removes what a task's own steps say about travel when the recommendation has a "Warp to ..." step already:
/// the "Go to {Where}" step for the island's own arrival zone, and a leading "Warp to X, then ..." clause of the
/// how-to sentences (the remainder stays) and a bare "go to the &lt;zone&gt;" of one of the task's zones, which the
/// Go-to step says. A "Go to {sub-area}" step stays, without the island, and is done when the player's scoreboard
/// zone is any zone of the task.
/// </summary>
public static class TravelCoverage
{
    private static readonly Regex LeadingWarp = new(
        @"^warp to (?:the )?(?<dest>.+?)(?:\s*\([^)]*\))?(?:,?\s+(?:and\s+then|and|then)\s+(?<rest>.+)|\s*\.)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TrailingWarp = new(
        @"^(?<rest>.+?)\s+and warp to (?:the )?(?<dest>[^.,]+)\.$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GoToSentence = new(
        @"^go to (?:the )?(?<zone>.+?)\.?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IEnumerable<TaskStep> WithoutRepeatedTravel(IEnumerable<TaskStep> steps, MethodBreakdown breakdown)
    {
        var all = steps.ToList();
        var goToKept = !IsArrivalZone(breakdown) && all.Any(s => IsGoTo(s, breakdown));
        foreach (var step in all)
        {
            if (IsGoTo(step, breakdown) && IsArrivalZone(breakdown))
                continue;
            var rewritten = Rewrite(step, breakdown, goToKept);
            if (rewritten != null)
                yield return rewritten;
        }
    }

    /// <summary>
    /// What a "Go to {sub-area}" step is done by: the player's current scoreboard zone being any zone of the task.
    /// Null for every other step.
    /// </summary>
    public static StepTravel GoToTravel(TaskStep step, MethodBreakdown breakdown)
        => IsGoTo(step, breakdown) || IsGoToSentence(step.Text, breakdown)
            ? new StepTravel { Island = breakdown.Island, Zones = TaskZones(breakdown), ZoneOnly = true }
            : null;

    /// <summary>True when the player's fresh scoreboard zone is one of <paramref name="zones"/>.</summary>
    public static bool IsInAnyZone(IEnumerable<string> zones, RecommendationContext ctx)
        => zones != null && zones.Any(z => TravelStep.IsInZone(z, ctx));

    /// <summary>The zones the task can be done in: its own list, always including <see cref="MethodBreakdown.Where"/>.</summary>
    internal static List<string> TaskZones(MethodBreakdown breakdown)
    {
        var zones = (breakdown.Zones ?? []).ToList();
        if (!string.IsNullOrEmpty(breakdown.Where) && !zones.Contains(breakdown.Where))
            zones.Insert(0, breakdown.Where);
        return zones;
    }

    private static TaskStep Rewrite(TaskStep step, MethodBreakdown breakdown, bool goToKept)
    {
        if (IsGoTo(step, breakdown))
            return Copy(step, $"Go to {breakdown.Where}.");
        var text = WithoutWarpClause(step.Text, breakdown);
        if (IsGoToSentence(text, breakdown) && (goToKept || NamesArrival(GoToZone(text), breakdown)))
            return null;
        if (text == step.Text)
            return step;
        return text == null ? null : Copy(step, text);
    }

    private static TaskStep Copy(TaskStep step, string text) => new()
    {
        Number = step.Number, Text = text, OnClick = step.OnClick, FromRequiredItem = step.FromRequiredItem
    };

    private static bool IsGoTo(TaskStep step, MethodBreakdown breakdown)
    {
        if (string.IsNullOrEmpty(breakdown?.Where) || step.Text == null)
            return false;
        var island = SkyblockZones.IslandDisplayName(breakdown.Island);
        var plain = $"Go to {breakdown.Where}.";
        return step.Text == plain || (island != null && step.Text == $"Go to {breakdown.Where} in {island}.")
            || (breakdown.Island != null && step.Text == $"Go to {breakdown.Where} in {breakdown.Island}.");
    }

    private static bool IsArrivalZone(MethodBreakdown breakdown) => NamesArrival(breakdown.Where, breakdown);

    /// <summary>The name is the task's island or the zone its warp lands in: the warp step already gets the player there.</summary>
    private static bool NamesArrival(string name, MethodBreakdown breakdown)
        => name != null && (name == breakdown.Island || name == SkyblockZones.IslandDisplayName(breakdown.Island)
            || name == SkyblockZones.ArrivalZone(breakdown.Island));

    private static string GoToZone(string text) => GoToSentence.Match(text ?? "").Groups["zone"].Value;

    /// <summary>A bare "go to (the) &lt;zone&gt;" of one of the task's zones: the Go-to step already says it.</summary>
    private static bool IsGoToSentence(string text, MethodBreakdown breakdown)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        var match = GoToSentence.Match(text);
        if (!match.Success)
            return false;
        var zone = Normalise(match.Groups["zone"].Value);
        return TaskZones(breakdown).Any(z => Normalise(z) == zone);
    }

    /// <summary>The sentence without a travel clause to the task's island; null when nothing is left, unchanged when it has none.</summary>
    internal static string WithoutWarpClause(string text, MethodBreakdown breakdown)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        var leading = LeadingWarp.Match(text);
        if (leading.Success && NamesIsland(leading.Groups["dest"].Value, breakdown))
            return Capitalise(leading.Groups["rest"].Value);
        var trailing = TrailingWarp.Match(text);
        if (trailing.Success && NamesIsland(trailing.Groups["dest"].Value, breakdown))
            return trailing.Groups["rest"].Value.TrimEnd('.') + ".";
        return text;
    }

    /// <summary>
    /// Whether <paramref name="destination"/> is where the task's warp leads: the island that warp belongs to (the island
    /// of the task when the warp is not a known island warp), its display name, its arrival zone or the travel step's label.
    /// Not merely the task's <see cref="MethodBreakdown.Where"/>, which a different warp does not reach.
    /// </summary>
    private static bool NamesIsland(string destination, MethodBreakdown breakdown)
    {
        var dest = Normalise(destination);
        return dest.Length > 0 && WarpTargets(breakdown).Any(t => Normalise(t) == dest);
    }

    private static IEnumerable<string> WarpTargets(MethodBreakdown breakdown)
    {
        var island = SkyblockZones.IslandOfWarp(breakdown.Warp) ?? breakdown.Island;
        if (!string.IsNullOrEmpty(island))
        {
            yield return island;
            yield return SkyblockZones.IslandDisplayName(island);
            yield return SkyblockZones.ArrivalZone(island);
        }
        var label = TravelStep.For(breakdown.Island, breakdown.Warp)?.Label;
        if (label != null)
            yield return label;
    }

    private static string Normalise(string text)
    {
        var trimmed = (text ?? "").Trim();
        return (trimmed.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? trimmed[4..] : trimmed).ToLowerInvariant();
    }

    private static string Capitalise(string text)
        => string.IsNullOrWhiteSpace(text) ? null : char.ToUpperInvariant(text[0]) + text[1..];
}
