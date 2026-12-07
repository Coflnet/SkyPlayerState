using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Reads the two Greenhouse menus that exist only for players who have one (real samples:
/// <c>Mock/greenhouseCropDiagnostics.json</c>, <c>greenhouseAllMutations1.json</c>, <c>greenhouseAllMutations2.json</c>):
/// <list type="bullet">
/// <item>"Crop Diagnostics" (the Plant Diagnostics Tool from Sam): the "Growth Stage" item lists "Age", "Stage: n/m" and
/// "Next Stage", from which the growth cycle follows: the plant has been growing for stage × cycle when the next stage starts,
/// so cycle = (age + next stage) / stage. The model counts stages from 1 at planting or spawning (UNVERIFIED: a plant shows
/// "Stage: 1/6" at an age of 2 minutes, and the alternative of a stage 0 start gives 1 h 27 m for the Soggybud sample, below the
/// 1 h 45 m floor). Only a plant whose "Growth Status" is "Growing" counts: a thirsty, halted or decaying one grows slower.</item>
/// <item>"(1/2) All Mutations" and "(2/2) All Mutations": each mutation's lore ends in ANALYZED, DISCOVERED or UNKNOWN (the
/// unknown ones also hide their recipe). Discovered and analyzed ones count as known.</item>
/// </list>
/// The Carpenter, Crop Guide and Crop Analyzer menus are not read: the Carpenter shows a visitor's offer, the Crop Guide the
/// base-crop drops the data file already holds, and the Crop Analyzer only totals.
/// </summary>
public static class GreenhouseParser
{
    public const string DiagnosticsTitle = "Crop Diagnostics";
    private const string MutationsTitle = "All Mutations";
    private const string GrowthStageItem = "Growth Stage", GrowthStatusItem = "Growth Status";

    /// <summary>A cycle is at most 4 h (14400 / (1 + growth bonuses)) and at least 1 h 45 m 1 s; a derived value outside, with slack, is a misread.</summary>
    public static readonly TimeSpan MinCycle = new(1, 45, 0), MaxCycle = new(4, 5, 0);

    private static readonly Regex MutationsPage = new(@"^(?:\(\d+/(?:\d+|#)\) )?All Mutations$", RegexOptions.Compiled);
    private static readonly Regex Age = new(@"Age:\s*([^\n]+)", RegexOptions.Compiled);
    private static readonly Regex Stage = new(@"Stage:\s*(\d+)\s*/\s*(\d+)", RegexOptions.Compiled);
    private static readonly Regex NextStage = new(@"Next Stage:\s*([^\n]+)", RegexOptions.Compiled);
    private static readonly Regex Duration = new(@"(\d{1,6})\s*([dhms])", RegexOptions.Compiled);
    private static readonly Regex GrowthStatus = new(@"Status:\s*(\w+)", RegexOptions.Compiled);
    private static readonly Regex Status = new(@"^(ANALYZED|DISCOVERED|UNKNOWN)$", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>Which Greenhouse menu a chest title is, so a caller classifies it once.</summary>
    public enum MenuKind { None, Diagnostics, AllMutations }

    public static MenuKind Classify(string title)
    {
        if (title == DiagnosticsTitle)
            return MenuKind.Diagnostics;
        return MutationsPage.IsMatch(title) ? MenuKind.AllMutations : MenuKind.None;
    }

    /// <summary>
    /// Applies a "Crop Diagnostics" view. True when the view showed a growing plant, which proves the Greenhouse (the cycle is
    /// only taken over when it is plausible and the view is not older than the stored one).
    /// </summary>
    public static bool ApplyDiagnostics(GreenhouseReading target, IReadOnlyList<Item?>? items, DateTime seenAt)
    {
        var menu = MenuPart(items);
        var lore = Lore(Find(menu, GrowthStageItem));
        if (lore.Length == 0)
            return false;
        Touch(target, seenAt);
        if (IsGrowing(menu) && Cycle(lore) is { } cycle && seenAt >= target.CycleSeenAt)
        {
            target.CycleSeconds = cycle.TotalSeconds;
            target.CycleSeenAt = seenAt;
        }
        return true;
    }

    /// <summary>
    /// Applies an "All Mutations" page: its discovered and analyzed mutations join the known ones. False (nothing
    /// changes) when the page showed no mutation with a status, or none of them is known yet (that proves no Greenhouse).
    /// </summary>
    public static bool ApplyMutations(GreenhouseReading target, IReadOnlyList<Item?>? items, DateTime seenAt, GreenhouseCatalog catalog)
    {
        var known = KnownTags(MenuPart(items), catalog);
        if (known.Count == 0)
            return false;
        Touch(target, seenAt);
        target.KnownMutations = target.KnownMutations.Union(known).Order(StringComparer.Ordinal).ToList();
        if (seenAt > target.MutationsSeenAt)
            target.MutationsSeenAt = seenAt;
        return true;
    }

    private static void Touch(GreenhouseReading target, DateTime seenAt)
    {
        if (seenAt > target.SeenAt)
            target.SeenAt = seenAt;
    }

    private static bool IsGrowing(IReadOnlyList<Item?> menu)
        => GrowthStatus.Match(Lore(Find(menu, GrowthStatusItem))).Groups[1].Value == "Growing";

    /// <summary>The growth cycle, null when the lore lacks a part or the result is implausible.</summary>
    public static TimeSpan? Cycle(string lore)
    {
        var stage = Stage.Match(lore);
        if (!stage.Success || !int.TryParse(stage.Groups[1].Value, out var number) || number < 1)
            return null;
        if (DurationOf(Age.Match(lore).Groups[1].Value) is not { } age || DurationOf(NextStage.Match(lore).Groups[1].Value) is not { } next)
            return null;
        var cycle = (age + next) / number;
        return cycle >= MinCycle && cycle <= MaxCycle ? cycle : null;
    }

    private static List<string> KnownTags(IEnumerable<Item?> menu, GreenhouseCatalog catalog)
        => menu.Select(i => (Mutation: catalog.ByTag(i?.Tag) ?? catalog.ByName(Strip(i?.ItemName)), Item: i)).Where(x => x.Mutation != null && IsKnown(x.Item))
            .Select(x => x.Mutation!.Tag).Distinct().ToList();

    private static bool IsKnown(Item? item)
    {
        var status = Status.Match(Lore(item));
        return status.Success && status.Value != "UNKNOWN";
    }

    private static TimeSpan? DurationOf(string text)
    {
        var parts = Duration.Matches(text ?? "");
        if (parts.Count == 0)
            return null;
        var total = TimeSpan.Zero;
        foreach (Match part in parts)
            total += TimeSpan.FromSeconds(long.Parse(part.Groups[1].Value, CultureInfo.InvariantCulture) * UnitSeconds(part.Groups[2].Value[0]));
        return total;
    }

    private static long UnitSeconds(char unit) => unit switch { 'd' => 86400, 'h' => 3600, 'm' => 60, _ => 1 };

    /// <summary>The menu's own slots: the player inventory below them is no part of it.</summary>
    private static List<Item?> MenuPart(IReadOnlyList<Item?>? items)
        => items == null ? [] : items.Take(Math.Max(0, items.Count - InventoryLayout.PlayerSlots)).ToList();

    private static Item? Find(IReadOnlyList<Item?> items, string name) => items.FirstOrDefault(i => Strip(i?.ItemName) == name);

    private static string Lore(Item? item) => Strip(item?.Description);

    private static string Strip(string? text) => string.IsNullOrEmpty(text) ? "" : MenuTitleNormalizer.StripColors(text).Trim();
}
