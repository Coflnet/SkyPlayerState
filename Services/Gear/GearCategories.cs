using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tasks.Gear;

namespace Coflnet.Sky.PlayerState.Services.Gear;

/// <summary>
/// The gear category of a task: the id of the gear profile bound to it (farming, mining-gem, ...), or the category that
/// profile shares with another one. Depends on
/// <see cref="GearProfileCatalog"/> and the profile json files on purpose: WP2 keeps the catalog, the profiles and their
/// task bindings (the curated "researched, not yet measured" fallback) and only deletes the modelled rate parts.
/// </summary>
public static class GearCategories
{
    /// <summary>Task categories (<see cref="MethodTask"/> Category) whose tool is a weapon.</summary>
    private static readonly HashSet<string> CombatTaskCategories = new(StringComparer.Ordinal)
    {
        "Combat", "Slayer", "Mob Farming", "Dungeon", "Kuudra"
    };

    /// <summary>
    /// Profiles that only suggest other gear for some tasks of an existing category. Gear models are stored and compared per
    /// category, so their tasks must keep it.
    /// </summary>
    private static readonly Dictionary<string, string> SharedCategories = new(StringComparer.Ordinal)
    {
        ["dungeon-early"] = GearModifierTable.Dungeon
    };

    /// <summary>Slayer, Zealot and dragon profiles came after their tasks had gear data, which stays in the category of unbound tasks.</summary>
    private const string CombatProfilePrefix = "combat-";

    private static readonly Lazy<HashSet<string>> CombatTasks = new(LoadCombatTasks);
    private static readonly Lazy<Dictionary<string, IReadOnlyCollection<string>>> TaskLocations = new(LoadLocations);

    /// <summary>The bound profile's category (usually its id), <see cref="GearModifierTable.Other"/> for unbound tasks, null without a task.</summary>
    public static string? ForTask(string? task)
    {
        if (string.IsNullOrEmpty(task))
            return null;
        if (!GearProfileCatalog.Embedded.TryGet(task, out var bound) || IsCombatProfile(bound.Profile))
            return GearModifierTable.Other;
        return SharedCategories.GetValueOrDefault(bound.Profile.Id, bound.Profile.Id);
    }

    /// <summary>
    /// Whether the task's weapons come from its profile (slayers, Zealots, Ender Dragon) instead of from recorded sessions.
    /// Those only know the strongest weapon a player carried, and only one even where two are needed.
    /// </summary>
    public static bool WeaponsFromProfile(string task)
        => GearProfileCatalog.Embedded.TryGet(task, out var bound) && IsCombatProfile(bound.Profile);

    private static bool IsCombatProfile(GearProfile profile) => profile.Id.StartsWith(CombatProfilePrefix, StringComparison.Ordinal);

    /// <summary>
    /// Whether the task is fought with a weapon: a registered task of a combat category (Combat, Slayer, Mob Farming,
    /// Dungeon, Kuudra), a slayer task, or one of the kill tasks filed elsewhere: Diana (Event), the mob hunting tasks
    /// (Hunting; not Lunar Moth Trapping and Pest hunting, done with traps and the vacuum) and Crimson Isle Mobs (Tracking).
    /// Unbound tasks ("other") only get a combat tool when this holds.
    /// </summary>
    public static bool IsCombatTask(string? task) => !string.IsNullOrEmpty(task) && CombatTasks.Value.Contains(task);

    /// <summary>The declared locations of a method task (its detection signature), empty for unknown tasks.</summary>
    public static IReadOnlyCollection<string> LocationsOf(string? task)
        => task != null && TaskLocations.Value.TryGetValue(task, out var locations) ? locations : Array.Empty<string>();

    private static Dictionary<string, IReadOnlyCollection<string>> LoadLocations()
    {
        var result = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in new TaskRegistry().Tasks.OfType<MethodTask>())
        {
            var signature = task.GetDetectionSignature();
            result.TryAdd(signature.MethodName, signature.Locations?.ToList() ?? new List<string>());
        }
        return result;
    }

    private static HashSet<string> LoadCombatTasks()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in new TaskRegistry().Tasks)
            AddIfCombat(task, names);
        return names;
    }

    private static void AddIfCombat(ProfitTask task, HashSet<string> names)
    {
        if (task is IndividualSlayerTask)
        {
            names.Add(task.Name);
            return;
        }
        if (task is not MethodTask method)
            return;
        var signature = method.GetDetectionSignature();
        if (CombatTaskCategories.Contains(signature.Category) || IsKillTaskOfOtherCategory(task))
            names.Add(signature.MethodName);
    }

    private static bool IsKillTaskOfOtherCategory(ProfitTask task)
        => task is BaseDianaTask or CrimsonIsleMobsTask
           || task is BaseHuntingTask and not (LunarMothTrappingTask or PestHuntingTask);
}
