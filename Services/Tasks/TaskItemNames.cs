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
    private const string EnchantmentPrefix = "ENCHANTMENT_";
    private const string UltimatePrefix = "ULTIMATE_";

    /// <summary>Tags whose item name is not the title cased tag.</summary>
    private static readonly Dictionary<string, string> Irregular = new(StringComparer.OrdinalIgnoreCase)
    {
        ["INK_SACK"] = "Ink Sac",
        ["SULPHUR_ORE"] = "Sulphur",
        ["ENCHANTED_ENDSTONE"] = "Enchanted End Stone",
        ["ENCHANTED_NETHER_STALK"] = "Enchanted Nether Wart",
        ["NETHER_STALK"] = "Nether Wart",
        ["WATER_LILY"] = "Lily Pad",
        ["ENCHANTED_WATER_LILY"] = "Enchanted Lily Pad",
        ["LOG"] = "Oak Wood",
        ["LOG_2"] = "Acacia Wood",
        ["POTATO_ITEM"] = "Potato",
        ["CARROT_ITEM"] = "Carrot",
        ["MITHRIL_ORE"] = "Mithril",
        ["TITANIUM_ORE"] = "Titanium",
        ["BUILDER_CACTUS"] = "Cactus",
        ["DOUBLE_PLANT"] = "Sunflower",
        // names from https://api.hypixel.net/v2/resources/skyblock/items
        ["SHATTERED_PENDANT"] = "Shattered Locket",
        ["DIVER_FRAGMENT"] = "Emperor's Skull",
        ["FAIRY_LEGGINGS"] = "Fairy's Trousers",
        ["AGATHA_COUPON"] = "Agatha's Coupon",
        ["MIRIA_COUPON"] = "Miria's Coupon",
        ["LOTUS_SILVER"] = "Silver Lotus",
        ["GOLEMHEART"] = "Reassembled Golemheart",
        ["GOBLIN_EGG_BLUE"] = "Blue Goblin Egg",
        ["TITANIC_EXP_BOTTLE"] = "Titanic Experience Bottle",
        ["GRAND_EXP_BOTTLE"] = "Grand Experience Bottle",
        ["ENCHANTED_HUGE_MUSHROOM_1"] = "Enchanted Brown Mushroom Block",
        ["ENCHANTED_HUGE_MUSHROOM_2"] = "Enchanted Red Mushroom Block",
        ["MYCEL"] = "Mycelium",
        ["LOG:1"] = "Spruce Log",
        ["LOG:2"] = "Birch Log",
        ["LOG_2:1"] = "Dark Oak Log",
        ["SAND:1"] = "Red Sand"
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
        if (tag.StartsWith(EnchantmentPrefix, StringComparison.OrdinalIgnoreCase))
            return Enchantment(tag[EnchantmentPrefix.Length..]);
        if (tag.EndsWith(GemSuffix, StringComparison.OrdinalIgnoreCase))
            return $"{Title(tag[..^GemSuffix.Length])} Gemstone";
        return Title(tag);
    }

    /// <summary>The names of several tags joined with commas.</summary>
    public static string ReadableList(IEnumerable<string> tags) => string.Join(", ", tags.Select(Readable));

    private static string ShardName(string suffix)
        => $"{(ShardNameByTag.Value.TryGetValue(suffix, out var name) ? name : Title(suffix))} Shard";

    /// <summary>"ULTIMATE_LEGION_1" is the Legion 1 book; Ultimate Wise and Ultimate Jerry carry the word in their name.</summary>
    private static string Enchantment(string suffix)
    {
        // renamed in the game, the ids kept the old words: https://hypixelskyblock.minecraft.wiki/w/Vivacious_Vitality and the three others
        suffix = suffix.Replace("MANA_VAMPIRE", "VAMPIRIC_VITALITY").Replace("FEROCIOUS_MANA", "VIVACIOUS_VITALITY")
            .Replace("_MANA_", "_VITALITY_");
        bool Starts(string prefix) => suffix.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        if (!Starts(UltimatePrefix) || Starts("ULTIMATE_WISE") || Starts("ULTIMATE_JERRY"))
            return Title(suffix);
        return Title(suffix[UltimatePrefix.Length..]);
    }

    private static string Title(string tag) => ItemDetails.TagToName(tag);
}
