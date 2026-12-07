using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The Heart of the Mountain tier of a player: read from the "Heart of the Mountain" menu per profile
/// (<see cref="ExtractedInfo.HotmTiers"/>), with the older profile independent <see cref="ExtractedInfo.HeartOfTheMountain"/>
/// as the fallback. Null is unknown, never 0.
/// </summary>
public static class HotmTiers
{
    /// <summary>The highest tier of Heart of the Mountain; the forge has at most 7 slots ("can currently unlock up to 7").</summary>
    public const int MaxTier = 10, MaxForgeSlots = 7;

    private static readonly Regex TierName = new(@"^Tier (\d+)$", RegexOptions.Compiled);
    private static readonly Regex Colors = new("§.", RegexOptions.Compiled);

    /// <summary>A known tier; <see cref="Exact"/> false means the real tier may be higher (a scrolled menu, or the old field).</summary>
    public readonly record struct Known(int Tier, bool Exact);

    /// <summary>
    /// The known tier of the current profile: its menu reading; the old profile independent field only while no profile has a
    /// reading at all (it may be another profile's tier, so it counts as a lower bound). Null when never read.
    /// </summary>
    public static Known? Of(ExtractedInfo? info)
    {
        if (info == null)
            return null;
        if (OfProfile(info) is { } reading)
            return reading;
        if (info.HotmTiers is { Count: > 0 })
            return null;
        return info.HeartOfTheMountain?.Tier is > 0 and var legacy ? new Known(legacy, false) : null;
    }

    /// <summary>The menu reading of the current profile only (no old field), null when it was never read or the profile is unknown.</summary>
    public static Known? OfProfile(ExtractedInfo? info)
    {
        if (info?.HotmTiers == null || info.CurrentProfileId == Guid.Empty)
            return null;
        return info.HotmTiers.TryGetValue(info.CurrentProfileId, out var reading) && reading.Tier > 0 ? new Known(reading.Tier, reading.Exact) : null;
    }

    /// <summary>The best known tier among the sources (any may be a lower bound, none is above the real tier since tiers never drop); null when none.</summary>
    public static int? Best(ExtractedInfo? info, int? snapshotTier)
    {
        var tiers = new[] { Of(info)?.Tier, snapshotTier }.Where(t => t > 0).ToList();
        return tiers.Count == 0 ? null : tiers.Max();
    }

    /// <summary>
    /// Forge slots the tier gives: the Forge opens at tier 2 with 2 slots, tiers 3 to 7 each add one ("+1 Forge Slot" in the
    /// menu's tier rewards). A lower bound when the tier is, 0 below tier 2.
    /// </summary>
    public static int ForgeSlotsAtTier(int tier) => tier < 2 ? 0 : Math.Min(MaxForgeSlots, tier);

    /// <summary>
    /// The tier the "Heart of the Mountain" menu shows: the highest "Tier N" item that says UNLOCKED. The menu does not
    /// have to list all <see cref="MaxTier"/> tiers (the real sample shows tiers 1 to 7), so the reading is
    /// <see cref="HotmTierReading.Exact"/> only when a locked tier is shown above it or <see cref="MaxTier"/> is unlocked. Null when no tier item is readable.
    /// </summary>
    public static HotmTierReading? Read(IEnumerable<Item?>? items, DateTime seenAt)
    {
        var tiers = (items ?? []).Where(i => i != null).Select(i => (Number: TierNumber(i!), Unlocked: i!.Description?.Contains("UNLOCKED") ?? false))
            .Where(t => t.Number > 0).ToList();
        var unlocked = tiers.Where(t => t.Unlocked).Select(t => t.Number).DefaultIfEmpty(0).Max();
        if (unlocked == 0)
            return null;
        var lockedAbove = tiers.Any(t => !t.Unlocked && t.Number > unlocked);
        return new HotmTierReading { Tier = unlocked, Exact = lockedAbove || unlocked >= MaxTier, SeenAt = seenAt };
    }

    private static int TierNumber(Item item)
    {
        var match = TierName.Match(Colors.Replace(item.ItemName ?? "", "").Trim());
        return match.Success ? int.Parse(match.Groups[1].Value) : 0;
    }

    /// <summary>
    /// Stores a reading for the profile. Tiers never go down in the game (a reset keeps them), so the highest tier seen wins:
    /// a lower reading (a scrolled view, a delayed old update) changes nothing, an equal one can only make it exact.
    /// </summary>
    public static void Store(ExtractedInfo info, Guid profileId, HotmTierReading reading)
    {
        info.HotmTiers ??= new();
        if (!info.HotmTiers.TryGetValue(profileId, out var stored) || reading.Tier > stored.Tier)
        {
            info.HotmTiers[profileId] = reading;
            return;
        }
        if (reading.Tier < stored.Tier)
            return;
        stored.Exact |= reading.Exact;
        if (reading.SeenAt > stored.SeenAt)
            stored.SeenAt = reading.SeenAt;
    }
}
