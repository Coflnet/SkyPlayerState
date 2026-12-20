using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Reads the menu of a placed minion (chest part of 54 slots): the minion in slot 4, fuel 19, shipping 28,
/// upgrades 37 and 46, storage grid 21-25, 30-34 and 39-43, "Collect All" 48 and "Pickup Minion" 53.
/// </summary>
public static class PlacedMinionParser
{
    private const int MinionSlot = 4, FuelSlot = 19, ShippingSlot = 28, CollectAllSlot = 48, PickupSlot = 53;
    /// <summary>The chest part (54 slots) plus the player inventory (36); other sizes are other menus.</summary>
    private const int ViewSlots = 90;
    private static readonly int[] UpgradeSlots = [37, 46];
    private static readonly int[] StorageSlots = [21, 22, 23, 24, 25, 30, 31, 32, 33, 34, 39, 40, 41, 42, 43];
    private static readonly Regex Generator = new(@"^([A-Z0-9_]+)_GENERATOR_(\d+)$", RegexOptions.Compiled);
    private static readonly Regex ColorCodes = new("§.", RegexOptions.Compiled);
    private static readonly Regex ActionTime = new(@"Time Between Actions: ([\d.,]+)s", RegexOptions.Compiled);
    private static readonly Regex MaxStorage = new(@"Max Storage: ([\d,]+)", RegexOptions.Compiled);
    private static readonly Regex ResourcesGenerated = new(@"Resources Generated: ([\d,]+)", RegexOptions.Compiled);
    /// <summary>A stack without a count counts as full: overestimating the fill is the safe side for overflow warnings.</summary>
    private const int UnknownCountItems = 64;
    private const string LockedPrefix = "Storage unlocked at";

    /// <summary>
    /// The minion shown by the menu, null when it is no placed minion menu. Recognised by structure, never by title:
    /// a minion tag in slot 4 plus "Collect All" or "Pickup Minion" (a recipe or shop menu can show the tag too).
    /// </summary>
    public static PlacedMinion? Parse(IReadOnlyList<Item?>? items, MinionPosition? position, DateTime seenAt)
    {
        if (items == null || items.Count != ViewSlots)
            return null;
        var match = GeneratorMatch(items[MinionSlot]);
        if (match == null || !int.TryParse(match.Groups[2].Value, out var tier) || !HasMinionButtons(items))
            return null;
        var description = ColorCodes.Replace(items[MinionSlot]!.Description ?? "", "");
        return new PlacedMinion
        {
            GeneratorTag = items[MinionSlot]!.Tag,
            Type = TypeOf(items[MinionSlot]!.Tag!),
            Tier = tier,
            SecondsBetweenActions = ReadDouble(ActionTime, description),
            MaxStorage = (int?)ReadDouble(MaxStorage, description),
            ResourcesGenerated = (long?)ReadDouble(ResourcesGenerated, description),
            Fuel = TagOf(items[FuelSlot]),
            Shipping = TagOf(items[ShippingSlot]),
            Upgrades = UpgradeSlots.Select(s => TagOf(items[s])).OfType<string>().ToList(),
            Storage = StorageSlots.Select(s => items[s]).Where(i => TagOf(i) != null).Select(i => new MinionStack(i!.Tag, i.Count ?? UnknownCountItems)).ToList(),
            UnlockedSlots = StorageSlots.Count(s => !IsLocked(items[s])),
            Position = position,
            SeenAt = seenAt
        };
    }

    private static Match? GeneratorMatch(Item? item)
    {
        if (item?.Tag == null)
            return null;
        var match = Generator.Match(item.Tag);
        return match.Success ? match : null;
    }

    internal static bool IsStorage(int slot) => StorageSlots.Contains(slot);

    internal static bool HasMinionButtons(IReadOnlyList<Item?> items)
        => NameIs(items[CollectAllSlot], "Collect All") || NameIs(items[PickupSlot], "Pickup Minion");

    private static bool NameIs(Item? item, string name)
        => item?.ItemName != null && ColorCodes.Replace(item.ItemName, "") == name;

    private static string? TagOf(Item? item) => string.IsNullOrEmpty(item?.Tag) ? null : item.Tag;

    private static bool IsLocked(Item? item)
        => item?.ItemName != null && ColorCodes.Replace(item.ItemName, "").StartsWith(LockedPrefix, StringComparison.Ordinal);

    /// <summary>The generator tag without its tier: "LILY_PAD_GENERATOR_7" is "LILY_PAD"; other tags are returned as they are.</summary>
    public static string TypeOf(string generatorTag)
    {
        var match = Generator.Match(generatorTag);
        return match.Success ? match.Groups[1].Value : generatorTag;
    }

    /// <summary>The first number after the label; for "576 ➜ 768" that is the current 576 (the arrow form shows the next tier).</summary>
    private static double? ReadDouble(Regex pattern, string text)
    {
        var match = pattern.Match(text);
        string? number = match.Success ? match.Groups[1].Value.Replace(",", "") : null;
        return double.TryParse(number, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
