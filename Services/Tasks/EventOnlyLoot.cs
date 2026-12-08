using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Items only a SkyBlock event drops (Spooky Festival candy, Fishing Festival shark parts). Anyone playing during the
/// event collects them next to whatever they do, so every permanent task they also run in carried a share of the event
/// value (production 2026-12-08: Barn Animals 9.67M/h with 99% Spooky drops, Voracious Spider 81%, Flare 77%, End Stone
/// Mining 70% of the displayed rate). Like <see cref="JacobsContestRewards"/> these are not loot of the task they landed
/// in: <see cref="IsForeign"/> feeds <see cref="TaskPeriodFolder.IsForeignClaimLoot"/>, which keeps them out of the folded
/// counts, the rate read from rows folded before the rule and the published drop list. Only a task of the event
/// itself (its <see cref="MethodTask.RequiredEvent"/>) or one that lists the item as a regular drop keeps them.
/// New events (Mining Fiesta) are one more entry in <see cref="Sets"/>.
/// </summary>
public static class EventOnlyLoot
{
    private sealed record EventLoot(SkyblockEvent[] Owners, HashSet<string> Tags);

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

    /// <summary>
    /// Mining Fiesta drops (Cole's perk): Glossy Gemstone and Refined Mineral. No task owns the Fiesta, so they are
    /// foreign everywhere, also while a Fiesta runs: whether it is active is not known where counts are folded
    /// (<see cref="TaskPeriodFolder.IsForeignClaimLoot"/> is static and sees no mayor), so the always-excluded fallback
    /// keeps the year-round rate honest at the cost of not showing the Fiesta bonus.
    /// </summary>
    public static readonly HashSet<string> MiningFiesta = new(StringComparer.OrdinalIgnoreCase)
        { "GLOSSY_GEMSTONE", "REFINED_MINERAL" };

    private static readonly EventLoot[] Sets =
    [
        new([SkyblockEvents.SpookyCandy, SkyblockEvents.SpookyFestival], SpookyFestival),
        new([SkyblockEvents.FishingFestival], FishingFestival),
        new([SkyblockEvents.MiningFiesta], MiningFiesta)
    ];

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
        var ownsEvent = task.RequiredEvent != null && set.Owners.Contains(task.RequiredEvent);
        return !ownsEvent && !task.DropsByFormula(tag);
    }
}
