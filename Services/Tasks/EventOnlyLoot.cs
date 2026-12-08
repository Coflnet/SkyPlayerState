using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The drops of one SkyBlock event: a stable <see cref="Key"/> (stored in the aggregate rows, never rename it), the display
/// <see cref="Name"/>, the <see cref="Window"/> in which it drops, the events whose tasks own the drops and the item tags.
/// </summary>
public sealed record EventLootSet(string Key, string Name, SkyblockEvent Window, SkyblockEvent[] Owners, HashSet<string> Tags,
    SkyblockEvent FishingWindow = null)
{
    /// <summary>
    /// The window in which the task's drops of this event fall: sea creatures bite longer than land mobs drop candy
    /// (<see cref="FishingWindow"/>), so a fishing task uses that one when the event has it.
    /// </summary>
    public SkyblockEvent WindowFor(MethodTask task) => task is BaseFishingTask && FishingWindow != null ? FishingWindow : Window;

    /// <summary>True for a task of the event itself (its <see cref="MethodTask.RequiredEvent"/>): its rate keeps the drops.</summary>
    public bool IsOwnedBy(MethodTask task) => task?.RequiredEvent != null && Owners.Contains(task.RequiredEvent);
}

/// <summary>
/// Items only a SkyBlock event drops (Spooky Festival candy, Fishing Festival shark parts, Mining Fiesta gems). Anyone playing
/// during the event collects them next to whatever they do, so every permanent task they also run in carried a share of the
/// event value (production 2026-12-08: Barn Animals 9.67M/h with 99% Spooky drops, Voracious Spider 81%, Flare 77%, End Stone
/// Mining 70% of the displayed rate). Like <see cref="JacobsContestRewards"/> these are not loot of the task they landed
/// in: <see cref="IsForeign"/> feeds <see cref="TaskPeriodFolder.IsForeignClaimLoot"/>, which keeps them out of the folded
/// counts, the rate read from rows folded before the rule and the published drop list. Only a task of the event
/// itself (its <see cref="MethodTask.RequiredEvent"/>) or one that lists the item as a regular drop keeps them.
/// <para>
/// They are not thrown away: the folder stores them per task, bucket and event next to the seconds folded while the event
/// ran (<see cref="EventCapture"/>), and the estimate adds the resulting event bonus while the event runs (see
/// <see cref="EventBonuses"/>). New events are one more entry in <see cref="Sets"/>.
/// </para>
/// </summary>
public static class EventOnlyLoot
{
    public const string SpookyFestivalKey = "spooky_festival";
    public const string FishingFestivalKey = "fishing_festival";
    public const string MiningFiestaKey = "mining_fiesta";

    /// <summary>Spooky Festival drops (NEU lore: candy "to trade with the Fear Mongerer during the Spooky Festival").</summary>
    public static readonly HashSet<string> SpookyFestival = new(StringComparer.OrdinalIgnoreCase)
        { "GREEN_CANDY", "PURPLE_CANDY", "ECTOPLASM", "PUMPKIN_GUTS" };

    /// <summary>
    /// Fishing Festival shark drops (NEU lore: "Dropped by a Shark during Fishing Festival"). Tags exist in the NEU repo,
    /// the other festival drops are not verified.
    /// </summary>
    public static readonly HashSet<string> FishingFestival = new(StringComparer.OrdinalIgnoreCase)
    {
        "SHARK_FIN", "ENCHANTED_SHARK_FIN", "NURSE_SHARK_TOOTH", "BLUE_SHARK_TOOTH", "TIGER_SHARK_TOOTH", "GREAT_WHITE_SHARK_TOOTH"
    };

    /// <summary>Mining Fiesta drops (Cole's perk): Glossy Gemstone and Refined Mineral. No task owns the Fiesta.</summary>
    public static readonly HashSet<string> MiningFiesta = new(StringComparer.OrdinalIgnoreCase)
        { "GLOSSY_GEMSTONE", "REFINED_MINERAL" };

    /// <summary>
    /// Every event with its drops. The Spooky drops fall from land mobs on the candy days (Autumn 29-31, see
    /// <see cref="SkyblockEvents.SpookyCandy"/>), which is their window; spooky sea creatures bite longer (Autumn 26 to
    /// Late Autumn 3, <see cref="SkyblockEvents.SpookyFestival"/>), which is the window of fishing tasks.
    /// </summary>
    public static readonly IReadOnlyList<EventLootSet> Sets =
    [
        new(SpookyFestivalKey, "Spooky Festival", SkyblockEvents.SpookyCandy,
            [SkyblockEvents.SpookyCandy, SkyblockEvents.SpookyFestival], SpookyFestival, SkyblockEvents.SpookyFestival),
        new(FishingFestivalKey, "Fishing Festival", SkyblockEvents.FishingFestival, [SkyblockEvents.FishingFestival], FishingFestival),
        new(MiningFiestaKey, "Mining Fiesta", SkyblockEvents.MiningFiesta, [SkyblockEvents.MiningFiesta], MiningFiesta)
    ];

    /// <summary>The set stored under <paramref name="key"/>, null for an unknown key.</summary>
    public static EventLootSet ByKey(string key)
        => Sets.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>True for an item only an event drops.</summary>
    public static bool IsEventOnly(string tag) => tag != null && Sets.Any(s => s.Tags.Contains(tag));

    /// <summary>True when any item of the period is a drop of <paramref name="eventLoot"/> (any event when null).</summary>
    public static bool HasAny(IReadOnlyDictionary<string, int> items, HashSet<string> eventLoot = null)
        => items.Any(kv => kv.Value > 0 && (eventLoot?.Contains(kv.Key) ?? IsEventOnly(kv.Key)));

    /// <summary>An event-only item in a task that is neither of its event nor lists the item as a regular drop.</summary>
    internal static bool IsForeign(string tag, MethodTask task)
    {
        var set = tag == null ? null : Sets.FirstOrDefault(s => s.Tags.Contains(tag));
        if (set == null)
            return false;
        return !set.IsOwnedBy(task) && !task.DropsByFormula(tag);
    }

    /// <summary>The positive counts of <paramref name="set"/>'s drops in <paramref name="items"/> that are foreign to the task.</summary>
    internal static Dictionary<string, int> ForeignLoot(EventLootSet set, IReadOnlyDictionary<string, int> items, MethodTask task)
        => items.Where(e => e.Value > 0 && set.Tags.Contains(e.Key) && IsForeign(e.Key, task))
            .ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);
}
