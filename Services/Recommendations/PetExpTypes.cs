using System;
using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The skill exp type (the pet leveling flips' ExpType) a task mostly gives, so the pet that levels fastest from it can
/// accompany the task. Tasks carry a category; a few have none or a category that says nothing and are listed by name.
/// <c>PetCompanionProviderTests</c> pins that every registered task is decided one way or the other.
/// </summary>
public static class PetExpTypes
{
    /// <summary>Category to exp type; null = the category gives no pet exp worth a companion.</summary>
    internal static readonly IReadOnlyDictionary<string, string?> ByCategory = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["Mining"] = "MINING",
        ["Farming"] = "FARMING",
        ["Garden"] = "FARMING",
        ["Fishing"] = "FISHING",
        ["Foraging"] = "FORAGING",
        ["Combat"] = "COMBAT",
        ["Mob Farming"] = "COMBAT",
        ["Slayer"] = "COMBAT",
        ["Dungeon"] = "COMBAT",
        ["Kuudra"] = "COMBAT",
        // Hunting levels the Hunting skill, which no pet exp type is known for
        ["Hunting"] = null, ["Tracking"] = null, ["Trading"] = null, ["Event"] = null, ["Daily"] = null, ["Rift"] = null,
    };

    /// <summary>Registry names that have no category (or whose category is wrong for them); null = no pet exp.</summary>
    internal static readonly IReadOnlyDictionary<string, string?> ByTask = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["DeepCaverns"] = "MINING", ["DwarvenMinesMining"] = "MINING", ["Golemforge"] = "MINING",
        ["Garden"] = "FARMING",
        ["GalateaFishing"] = "FISHING",
        ["ThePark"] = "FORAGING",
        ["TheEnd"] = "COMBAT",
        // Mycelium is dug with a pickaxe although it is filed under Farming; the others are hunting (or the chum bucket and crop
        // analyzer chores), filed under Garden or Fishing
        ["Mycelium"] = "MINING",
        ["Pest (Hunting)"] = null, ["Lunar Moth Trapping"] = null, ["Empty Chum Buckets"] = null, ["Crop Analyzer"] = null,
        ["BackwaterBayou"] = null, ["Composter"] = null, ["CrimsonIsle"] = null, ["Forge"] = null, ["Galatea"] = null,
        ["GalateaDiving"] = null, ["Jerry"] = null, ["Kat"] = null,
    };

    /// <summary>True when the task is decided: by name or by a known category (possibly to "no exp type").</summary>
    internal static bool IsDecided(string registryName, string? category)
        => (registryName != null && ByTask.ContainsKey(registryName)) || (category != null && ByCategory.ContainsKey(category));

    /// <summary>The exp type the task gives, null when it gives none or is unknown.</summary>
    public static string? For(string registryName, string? category)
    {
        if (registryName != null && ByTask.TryGetValue(registryName, out var byTask))
            return byTask;
        return category != null && ByCategory.TryGetValue(category, out var byCategory) ? byCategory : null;
    }
}
