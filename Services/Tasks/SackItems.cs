using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Item tags a sack holds (ingots, crops, logs, ores, gemstones, mob drops and their enchanted forms). Loot of these
/// goes into the sacks and from there is usually instant-sold, so <see cref="BazaarTaskPrice"/> caps them close to the
/// instant-sell price.
/// <para>
/// Source: the embedded <c>sacks.json</c>, a byte-identical copy of NotEnoughUpdates-REPO <c>constants/sacks.json</c>
/// (34 sacks, 681 items; refresh by copying the file). The repo has no sack list of its own: the "[Sacks]" chat lines
/// only name items once they were picked up, and the Hypixel items resource has no sack field. NEU writes damage
/// values with a dash (<c>INK_SACK-4</c>), Hypixel tags with a colon (<c>INK_SACK:4</c>).
/// </para>
/// </summary>
public static class SackItems
{
    private const string ResourceName = "Coflnet.Sky.PlayerState.Tasks.sacks.json";
    private static readonly Lazy<HashSet<string>> Tags = new(Load);

    public static bool Contains(string? tag) => tag != null && Tags.Value.Contains(tag);

    internal static int Count => Tags.Value.Count;

    /// <summary>NEU item id to Hypixel tag: the damage value separator is a colon.</summary>
    internal static string ToTag(string neuId) => neuId.Replace('-', ':');

    private static HashSet<string> Load()
    {
        using var stream = typeof(SackItems).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"embedded resource '{ResourceName}' not found - check SkyPlayerState.csproj EmbeddedResource LogicalName");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("sacks").EnumerateObject()
            .SelectMany(sack => sack.Value.GetProperty("contents").EnumerateArray())
            .Select(id => ToTag(id.GetString() ?? ""))
            .Where(tag => tag.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
