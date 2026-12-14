using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Services.Gear;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>The player's rate relevant stats for one task and where they came from. A stat that is absent is unknown, never 0.</summary>
public sealed record StatReading(IReadOnlyDictionary<string, double> Stats, string Source, DateTime SeenAt);

/// <summary>
/// The player's current stats for a task, from what the state already holds (no side table):
/// <list type="number">
/// <item><see cref="Tab"/>: the tab list Stats widget (<see cref="ExtractedInfo.LiveStats"/>) while the player is doing exactly
/// this task, read at most <see cref="TabMaxAge"/> ago. The widget shows the held tool, so it fits the task only then, and it only
/// lists the stats the player chose to show.</item>
/// <item><see cref="BaseGear"/>: the base stats of the last "Stats &amp; Equipment" read on the current profile
/// (<see cref="ExtractedInfo.BaseStats"/>, at most <see cref="BaseMaxAge"/> old) plus the lore stats of the current gear with the
/// task's best tool (<see cref="GearBaseStats.Effective"/>), like the gear observations. Only with complete gear (armor and tool
/// known, no pet or equipment dropped as too old, see <see cref="IsComplete"/>): a missing piece would understate the stats.</item>
/// </list>
/// Readings from before the player's first login are not used. Null when neither source is usable: callers emit a scan or
/// nothing, they never guess. <see cref="ExtractedInfo.PlayerStats"/> is not used: it keeps the highest value ever seen per stat
/// (buffs, other tools), which would understate every upgrade.
/// </summary>
public static class CurrentStatResolver
{
    public const string Tab = "tab";
    public const string BaseGear = GearObservationBuilder.StatsBaseGear;
    internal const string Combined = "tab+gear";
    public static readonly TimeSpan TabMaxAge = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan BaseMaxAge = TimeSpan.FromDays(14);

    /// <summary>
    /// The first usable source with all <paramref name="required"/> and <paramref name="preferred"/> stats.
    /// For crops, prefer the higher observed fortunes to avoid overstating an upgrade.
    /// Falls back to a source with all required stats, then to the first usable source.
    /// </summary>
    public static StatReading? Resolve(RecommendationContext ctx, string task, IReadOnlyCollection<string>? required = null,
        IReadOnlyCollection<string>? preferred = null)
        => Resolve(ctx, task, required, preferred, useLowerFortuneOnConflict: false);

    internal static StatReading? Resolve(RecommendationContext ctx, string task, IReadOnlyCollection<string>? required,
        IReadOnlyCollection<string>? preferred, bool useLowerFortuneOnConflict)
    {
        var tab = FromTab(ctx, task);
        var tabCoversRequired = Covers(tab, required);
        var crop = FarmingCrops.ForTask(task);
        if (crop == null && tabCoversRequired && Covers(tab, preferred))
            return tab;
        var baseGear = FromBaseAndGear(ctx, task, crop);
        if (crop != null && tab != null && baseGear != null)
            return FarmingReading(tab, baseGear, crop.FortuneStat, useLowerFortuneOnConflict);
        if (tab == null || (Covers(baseGear, required) && (!tabCoversRequired || Covers(baseGear, preferred))))
            return baseGear;
        return tab;
    }

    private static StatReading? FarmingReading(StatReading tab, StatReading gear, string crop, bool useLowerFortuneOnConflict)
    {
        if (!tab.Stats.TryGetValue("Farming Fortune", out var live))
            return WithHigherCrop(gear, tab, crop);
        if (!gear.Stats.TryGetValue("Farming Fortune", out var estimated))
            return WithHigherCrop(tab, gear, crop);
        var tabHasCrop = tab.Stats.TryGetValue(crop, out var tabCrop);
        var gearHasCrop = gear.Stats.TryGetValue(crop, out var gearCrop);
        if (tabHasCrop && gearHasCrop && tabCrop != gearCrop)
        {
            // If each source is higher on a different stat, neither bounds every upgrade.
            if (live != estimated && (live > estimated) != (tabCrop > gearCrop))
                return useLowerFortuneOnConflict ? WithoutCrop(live < estimated ? tab : gear, crop) : null;
            return tabCrop > gearCrop ? tab : gear;
        }
        if (live != estimated)
            return live > estimated ? tab : gear;
        if (tabHasCrop != gearHasCrop)
            return tabHasCrop ? tab : gear;
        return tab.SeenAt >= gear.SeenAt ? tab : gear;
    }

    // The lower universal fortune is enough to rule out a yield gain under both readings.
    private static StatReading WithoutCrop(StatReading reading, string crop)
    {
        var stats = new Dictionary<string, double>(reading.Stats, StringComparer.OrdinalIgnoreCase);
        stats.Remove(crop);
        return reading with { Stats = stats };
    }

    // A crop-only reading can raise the yield denominator without changing the universal estimate.
    private static StatReading WithHigherCrop(StatReading primary, StatReading partial, string crop)
    {
        if (!partial.Stats.TryGetValue(crop, out var value) || primary.Stats.TryGetValue(crop, out var known) && known >= value)
            return primary;
        var stats = new Dictionary<string, double>(primary.Stats, StringComparer.OrdinalIgnoreCase) { [crop] = value };
        return new(stats, Combined, primary.SeenAt < partial.SeenAt ? primary.SeenAt : partial.SeenAt);
    }

    private static bool Covers(StatReading? reading, IReadOnlyCollection<string>? stats)
        => reading != null && (stats == null || stats.All(s => reading.Stats.ContainsKey(s)));

    private static StatReading? FromTab(RecommendationContext ctx, string task)
    {
        var info = ctx.Info;
        if (info?.LiveStats is not { Count: > 0 } live || !IsDoing(info, task) || !IsUsable(ctx, info.LiveStatsAt, TabMaxAge))
            return null;
        var stats = GearNormalizer.FilterStats(live, CategoryOf(task), task);
        return stats.Count == 0 ? null : new StatReading(new Dictionary<string, double>(stats, StringComparer.OrdinalIgnoreCase), Tab, info.LiveStatsAt);
    }

    private static StatReading? FromBaseAndGear(RecommendationContext ctx, string task, FarmingCrops.Crop? crop)
    {
        var info = ctx.Info;
        var reading = info?.BaseStats;
        if (reading?.Stats is not { Count: > 0 } || reading.ProfileId != info.CurrentProfileId
            || !IsUsable(ctx, reading.At, BaseMaxAge, profileBound: reading.ProfileId != Guid.Empty))
            return null;
        var gear = TaskGear.Current(ctx, task);
        if (gear == null || !IsComplete(info.CurrentGear!, gear))
            return null;
        var stats = GearBaseStats.Effective(reading, gear, CategoryOf(task), task, out _);
        // Effective also includes lore-only contributions. Only menu totals have a known base.
        if (crop != null && !reading.Stats.ContainsKey(crop.FortuneStat))
            stats.Remove(crop.FortuneStat);
        if (crop != null && !reading.Stats.ContainsKey("Farming Fortune"))
            stats.Remove("Farming Fortune");
        var seenAt = reading.At < gear.ArmorAt ? reading.At : gear.ArmorAt;
        return stats.Count == 0 ? null : new StatReading(new Dictionary<string, double>(stats, StringComparer.OrdinalIgnoreCase), BaseGear, seenAt);
    }

    /// <summary>
    /// The base stats have the lore of every worn piece, the pet and the held item taken off, so base + gear is only the
    /// player's total when the gear is all there: armor and the task's tool known, and no pet or equipment that was seen but
    /// dropped as too old (its stats would be missing, understating the player and overstating every upgrade).
    /// </summary>
    internal static bool IsComplete(GearSnapshot seen, GearSnapshot current)
    {
        if (!GearSnapshot.ArmorSlots.Any(current.Slots.ContainsKey) || current.ToolPiece == null)
            return false;
        if (seen.Pet != null && current.Pet == null)
            return false;
        return !GearSnapshot.EquipmentSlots.Any(seen.Slots.ContainsKey) || GearSnapshot.EquipmentSlots.Any(current.Slots.ContainsKey);
    }

    private static bool IsDoing(ExtractedInfo info, string task)
        => string.Equals(info.CurrentSession?.DetectedTask ?? info.CurrentTask, task, StringComparison.OrdinalIgnoreCase);

    internal static bool IsUsable(RecommendationContext ctx, DateTime seenAt, TimeSpan maxAge, bool profileBound = false)
        => seenAt != default && ctx.Now - seenAt <= maxAge && !ctx.IsStale(seenAt)
            && (profileBound || seenAt >= ReceivedAtGuard.LastProfileSwitch(ctx.State));

    internal static string CategoryOf(string task) => GearCategories.ForTask(task) ?? GearModifierTable.Other;
}

/// <summary>
/// The player's current gear for one task: <see cref="ExtractedInfo.CurrentGear"/> with the task's best inventory tool
/// (<see cref="OptimalTool.Pick"/>, as the task sessions do), and without parts seen more than <see cref="MaxAge"/> ago (the pet:
/// <see cref="GearObservationBuilder.PetMaxAge"/>) or before the first login. Null without gear.
/// </summary>
internal static class TaskGear
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    public static GearSnapshot? Current(RecommendationContext ctx, string task)
    {
        if (ctx.Info?.CurrentGear == null)
            return null;
        var gear = new GearSnapshot(ctx.Info.CurrentGear);
        SetTool(gear, task);
        DropIfOld(ctx, gear, GearSnapshot.ArmorSlots, gear.ArmorAt);
        DropIfOld(ctx, gear, GearSnapshot.EquipmentSlots, gear.EquipmentAt);
        DropIfOld(ctx, gear, [GearSnapshot.Tool], gear.ToolAt);
        if (gear.Pet != null && !CurrentStatResolver.IsUsable(ctx, gear.PetAt, GearObservationBuilder.PetMaxAge))
            gear.Pet = null;
        return gear;
    }

    private static void SetTool(GearSnapshot gear, string task)
    {
        var tool = OptimalTool.Pick(gear.ToolCandidates, task);
        gear.ToolEvidence = OptimalTool.Evidence(tool, gear.HeldKey);
        if (tool == null)
            gear.Slots.Remove(GearSnapshot.Tool);
        else
            gear.Slots[GearSnapshot.Tool] = new GearPiece(tool);
    }

    private static void DropIfOld(RecommendationContext ctx, GearSnapshot gear, string[] slots, DateTime seenAt)
    {
        if (CurrentStatResolver.IsUsable(ctx, seenAt, MaxAge))
            return;
        foreach (var slot in slots)
            gear.Slots.Remove(slot);
    }
}
