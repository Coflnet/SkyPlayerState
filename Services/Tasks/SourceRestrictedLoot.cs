using System;
using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Items with one kind of source (a fishing treasure) that mixed periods carry into tasks of another kind: a player
/// fishing and then chopping lands in one foraging period, so Fig and Mangrove Foraging showed ~2.2 Flexbone/h
/// (audit 2026-12-08). Like <see cref="EventOnlyLoot"/> these are foreign (<see cref="IsForeign"/> feeds
/// <see cref="TaskPeriodFolder.IsForeignClaimLoot"/>) to every task the source does not allow, unless the task lists the
/// item as a regular drop.
/// </summary>
public static class SourceRestrictedLoot
{
    private static readonly Dictionary<string, Func<MethodTask, bool>> AllowedTasks = new(StringComparer.OrdinalIgnoreCase)
    {
        // Tomb Floodway fishing treasure, fishing only (wiki)
        ["FLEXBONE"] = IsFishing,
        // Zealots holding an Ender Chest, End Stone Protector placements and Ender Crystals of the dragon fight - not
        // Obsidian Defenders, Seers or Bruisers (wiki Crystal_Fragment / Obsidian_Defender, checked 2026-12-08)
        ["CRYSTAL_FRAGMENT"] = IsZealotOrDragonFight,
        // one per Key Guardian kill (https://hypixelskyblock.minecraft.wiki/w/Key_Guardian#Drops) or from the Garden visitor Odawa.
        // Mixed Jungle periods booked 22.5/h, two thirds of the rate, into Thyst Mining (2027-01-01)
        ["JUNGLE_KEY"] = task => task is KeyGuardianTask or NucleusMiningTask or GardenVisitorsTask
    };

    private static bool IsZealotOrDragonFight(MethodTask task)
        => task is ZealotHuntingTask or ZealotsFdTask or EnderDragonTask;

    private static bool IsFishing(MethodTask task) => task is BaseFishingTask;

    /// <summary>An item restricted to a source, in a task that source does not allow and that does not list it as a drop.</summary>
    internal static bool IsForeign(string tag, MethodTask task)
        => tag != null && AllowedTasks.TryGetValue(tag, out var allowed) && !allowed(task) && !task.DropsByFormula(tag);
}
