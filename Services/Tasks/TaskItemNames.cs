using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.Core;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Readable item names for the tags a task's player facing steps mention.</summary>
public static class TaskItemNames
{
    private const string ShardPrefix = "SHARD_";
    private const string EssencePrefix = "ESSENCE_";
    private const string GemSuffix = "_GEM";

    /// <summary>Tags whose item name is not the title cased tag.</summary>
    private static readonly Dictionary<string, string> Irregular = new(StringComparer.OrdinalIgnoreCase)
    {
        ["INK_SACK"] = "Ink Sac",
        ["SULPHUR_ORE"] = "Sulphur",
        ["SULPHUR"] = "Sulphur",
        ["ENCHANTED_ENDSTONE"] = "Enchanted End Stone",
        ["ENDSTONE"] = "End Stone",
        ["ENCHANTED_NETHER_STALK"] = "Enchanted Nether Wart",
        ["NETHER_STALK"] = "Nether Wart",
        ["RAW_FISH"] = "Raw Fish",
        ["WATER_LILY"] = "Lily Pad",
        ["ENCHANTED_WATER_LILY"] = "Enchanted Lily Pad",
        ["LOG"] = "Oak Wood",
        ["LOG_2"] = "Acacia Wood",
        ["SUGAR_CANE"] = "Sugar Cane",
        ["MUSHROOM_COLLECTION"] = "Mushroom",
        ["POTATO_ITEM"] = "Potato",
        ["CARROT_ITEM"] = "Carrot",
        ["RAW_CHICKEN"] = "Raw Chicken",
        ["MITHRIL_ORE"] = "Mithril",
        ["TITANIUM_ORE"] = "Titanium",
        ["WHITE_GIFT"] = "White Gift",
        ["SLIME_BALL"] = "Slimeball",
        ["BUILDER_CACTUS"] = "Cactus",
        ["DOUBLE_PLANT"] = "Sunflower"
    };

    private static readonly Lazy<Dictionary<string, string>> ShardNameByTag = new(() => Constants.ShardNames
        .GroupBy(pair => pair.Value.ToUpperInvariant())
        .ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase));

    /// <summary>"ENCHANTED_COBBLESTONE" becomes "Enchanted Cobblestone", "SHARD_X" the shard's real name, gems and essences their item names.</summary>
    public static string Readable(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return tag;
        if (Irregular.TryGetValue(tag, out var known))
            return known;
        if (tag.StartsWith(ShardPrefix, StringComparison.OrdinalIgnoreCase))
            return ShardName(tag[ShardPrefix.Length..]);
        if (tag.StartsWith(EssencePrefix, StringComparison.OrdinalIgnoreCase))
            return $"{Title(tag[EssencePrefix.Length..])} Essence";
        if (tag.EndsWith(GemSuffix, StringComparison.OrdinalIgnoreCase))
            return $"{Title(tag[..^GemSuffix.Length])} Gemstone";
        return Title(tag);
    }

    /// <summary>The names of several tags joined with commas.</summary>
    public static string ReadableList(IEnumerable<string> tags) => string.Join(", ", tags.Select(Readable));

    private static string ShardName(string suffix)
        => $"{(ShardNameByTag.Value.TryGetValue(suffix, out var name) ? name : Title(suffix))} Shard";

    private static string Title(string tag) => ItemDetails.TagToName(tag);
}
