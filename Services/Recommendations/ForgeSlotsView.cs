#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The forge slots of the current profile as the advisor sees them. From the forge menu reading of the profile
/// (<see cref="ExtractedInfo.ForgeSlots"/>); slots the Heart of the Mountain menu says were unlocked after that reading are
/// added as empty ones (a new slot is empty). Without readings at all, the older <see cref="ExtractedInfo.ForgeItems"/> count
/// as the slots; the number of slots is then the number of slots the menu showed, never 0 free by assumption.
/// </summary>
public sealed class ForgeSlotsView
{
    /// <summary>Usable slots, running or empty (a free one has no tag).</summary>
    public List<ForgeItem> Slots { get; init; } = [];
    /// <summary>When the menu was read; null for the older untimed data.</summary>
    public DateTime? SeenAt { get; init; }
    /// <summary>Slots added from the Heart of the Mountain tier, not seen in the menu.</summary>
    public int Inferred { get; init; }
    /// <summary>Locked slots the menu showed (after the reading).</summary>
    public int Locked { get; init; }

    public int Free => Slots.Count(s => !IsUsed(s));

    public static bool IsUsed(ForgeItem slot) => !string.IsNullOrEmpty(slot.Tag);

    /// <summary>The view, null when the slots are unknown (never opened, or only another profile's forge was). While the profile is unknown the readings cannot be matched and the older field counts.</summary>
    public static ForgeSlotsView? Of(ExtractedInfo? info)
    {
        if (info == null)
            return null;
        if (info.ForgeSlots is { Count: > 0 } && info.CurrentProfileId != Guid.Empty)
            return info.ForgeSlots.TryGetValue(info.CurrentProfileId, out var reading) ? FromReading(info, reading) : null;
        var legacy = info.ForgeItems?.Where(s => s != null).ToList();
        return legacy is { Count: > 0 } ? new ForgeSlotsView { Slots = legacy } : null;
    }

    private static ForgeSlotsView FromReading(ExtractedInfo info, ForgeSlotsReading reading)
    {
        var slots = reading.Items.Where(s => s != null).ToList();
        var inferred = UnlockedSince(info, reading, slots.Count);
        slots.AddRange(Enumerable.Range(0, inferred).Select(_ => new ForgeItem()));
        return new ForgeSlotsView { Slots = slots, SeenAt = reading.SeenAt, Inferred = inferred, Locked = Math.Max(0, reading.Locked - inferred) };
    }

    /// <summary>Slots the tier read after the forge menu gives beyond the ones the menu showed.</summary>
    private static int UnlockedSince(ExtractedInfo info, ForgeSlotsReading reading, int seen)
    {
        if (info.HotmTiers == null || !info.HotmTiers.TryGetValue(info.CurrentProfileId, out var hotm) || hotm.SeenAt <= reading.SeenAt)
            return 0;
        return Math.Max(0, HotmTiers.ForgeSlotsAtTier(hotm.Tier) - seen);
    }
}
