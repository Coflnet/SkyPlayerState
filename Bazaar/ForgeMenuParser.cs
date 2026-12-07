using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Bazaar;

/// <summary>
/// Reads the slot row of "The Forge". A usable slot shows the craft ("Currently making", tag set) or "Click to select a
/// process!"; a locked one is named "Slot #5" and says "Requires Heart of the Mountain Tier 5." (the menu starts with the 2 slots
/// of tier 2 and the player unlocks up to 7).
/// </summary>
public static class ForgeMenuParser
{
    public const string Title = "The Forge";
    /// <summary>The craft slots are in the first rows (10 to 16 in the sample); the buttons below are not slots.</summary>
    public const int SlotArea = 17;

    private static readonly Regex RequiredTier = new(@"Requires\s+(?:§.)*Heart of the Mountain Tier (\d+)", RegexOptions.Compiled);

    /// <summary>True for the usable slots: a craft or the offer to start one.</summary>
    public static bool IsUsable(Item? item)
        => item != null && (item.Tag != null || (item.Description?.Contains("Click to select") ?? false));

    /// <summary>The Heart of the Mountain tiers the locked slots ask for, one per locked slot.</summary>
    public static List<int> LockedTiers(IEnumerable<Item?> items)
        => items.Take(SlotArea).Where(i => i is { Tag: null } && !IsUsable(i))
            .Select(i => RequiredTier.Match(i!.Description ?? ""))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).ToList();

    /// <summary>The reading of the menu; the usable slots are given by the caller (it knows how to read their end times).</summary>
    public static ForgeSlotsReading Reading(IReadOnlyList<Item?> items, List<ForgeItem> usable, DateTime seenAt)
    {
        var locked = LockedTiers(items);
        return new ForgeSlotsReading
        {
            SeenAt = seenAt, Items = usable, Locked = locked.Count, NextLockedTier = locked.DefaultIfEmpty(0).Min()
        };
    }
}
