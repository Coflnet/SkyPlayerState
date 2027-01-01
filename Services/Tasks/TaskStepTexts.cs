using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Corrections applied to a task's followable steps before they are shown. Every method returns copies, the task's own
/// step objects are never touched.
/// </summary>
public static class TaskStepTexts
{
    private const int TopDropCount = 3;

    /// <summary>The "doing it right" sentence with an item list; other wordings (with own figures) do not match.</summary>
    private static readonly Regex DoingItRight = new(@"^(You're doing it right when [^:]*:) [^.(]*(\.( That's what we track.*)?)?$",
        RegexOptions.Compiled);

    private static readonly Regex Warp = new(@"/warp ([a-z_]+)", RegexOptions.Compiled);

    /// <summary>Warps that only work after using their Travel Scroll, https://hypixelskyblock.minecraft.wiki/w/Fast_Travel</summary>
    private static readonly HashSet<string> ScrollWarps =
    [
        "barn", "desert", "park", "golem", "deep", "mines", "basecamp", "forge", "spider", "end", "isle", "torrhus",
        "lotus", "bayou", "rift", "arachne"
    ];

    /// <summary>Currencies: nothing the player sees land in the inventory.</summary>
    private static readonly HashSet<string> Currencies = new(StringComparer.OrdinalIgnoreCase)
    {
        PseudoItems.COPPER, PseudoItems.KILL_COINS, PowderTab.MithrilTag, PowderTab.GemstoneTag, PowderTab.GlaciteTag
    };

    public static List<TaskStep> Copy(IEnumerable<TaskStep> steps)
        => (steps ?? []).Select(s => new TaskStep
        {
            Number = s.Number, Text = s.Text, OnClick = s.OnClick, FromRequiredItem = s.FromRequiredItem
        }).ToList();

    /// <summary>
    /// Names the items making the most coins in the "You're doing it right when" step, instead of the most frequent ones.
    /// The step stays as it is without a drop worth naming. <paramref name="isOwnDrop"/> leaves out what players only happened
    /// to collect meanwhile (a Vicious III book at Bladesoul).
    /// </summary>
    public static List<TaskStep> WithTopDrops(IEnumerable<TaskStep> steps, IEnumerable<(string Tag, double Rate, double Coins)> drops,
        Func<string, bool> isOwnDrop)
    {
        var result = Copy(steps);
        var names = TopDropNames(drops?.Where(d => d.Tag != null && isOwnDrop(d.Tag)));
        if (names.Length == 0)
            return result;
        foreach (var step in result)
            step.Text = step.Text == null ? null : DoingItRight.Replace(step.Text, m => $"{m.Groups[1].Value} {names}{m.Groups[2].Value}");
        return result;
    }

    /// <summary>Appends a short Travel Scroll note to steps naming a warp that needs one and that no step explains.</summary>
    public static List<TaskStep> WithScrollHints(IEnumerable<TaskStep> steps)
    {
        var result = Copy(steps);
        var explained = result.Where(ExplainsScroll).SelectMany(s => WarpsIn(s.Text)).ToHashSet();
        foreach (var step in result.Where(s => !ExplainsScroll(s)))
            AppendScrollHint(step, WarpsIn(step.Text).Where(w => ScrollWarps.Contains(w) && !explained.Contains(w)).ToList());
        return result;
    }

    private static bool ExplainsScroll(TaskStep step) => step.Text?.Contains("scroll", StringComparison.OrdinalIgnoreCase) == true;

    private static IEnumerable<string> WarpsIn(string text) => Warp.Matches(text ?? "").Select(m => m.Groups[1].Value).Distinct();

    private static void AppendScrollHint(TaskStep step, List<string> warps)
    {
        if (warps.Count == 0)
            return;
        var names = string.Join(" and ", warps.Select(w => $"/warp {w}"));
        var need = warps.Count == 1 ? "needs its Travel Scroll" : "need their Travel Scrolls";
        step.Text = $"{step.Text} {names} {need}.";
    }

    private static string TopDropNames(IEnumerable<(string Tag, double Rate, double Coins)> drops)
        => string.Join(", ", (drops ?? [])
            .Where(d => IsCollectable(d.Tag))
            .GroupBy(d => d.Tag)
            .Select(g => (Tag: g.Key, Rate: g.Sum(d => d.Rate), Coins: g.Sum(d => d.Coins)))
            .Where(d => d.Coins > 0)
            .OrderByDescending(d => d.Coins)
            .Take(TopDropCount)
            .Select(d => TaskItemNames.Readable(d.Tag) + (d.Rate < 1 ? " (rare)" : "")));

    private static bool IsCollectable(string tag) => !PseudoItems.IsPseudo(tag) && !Currencies.Contains(tag);
}
