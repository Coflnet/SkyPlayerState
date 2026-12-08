using System;
using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// What Jacob hands out when a player claims finished farming contests: Jacob's Tickets, Carnival Tickets and Turbo-crop
/// books. Production 2026-12-07: the Hub claims (zones "Farmhouse" and "Farm") book them together in one short fragment
/// ("12x JACOBS_TICKET, 1x ENCHANTMENT_TURBO_WHEAT_1, 1x CARNIVAL_TICKET"). The fragment classifies as no task there, so
/// it merges into whatever Hub session runs, and Oak Foraging in the Forest published Jacob's Ticket as a drop. Contests
/// count crops farmed in the Garden, so only Garden tasks (crops, visitors, pests) earn these items.
/// </summary>
public static class JacobsContestRewards
{
    private const string GardenIsland = "Garden";
    private const string TurboBookPrefix = "ENCHANTMENT_TURBO_";

    private static readonly HashSet<string> Tickets = new(StringComparer.OrdinalIgnoreCase) { "JACOBS_TICKET", "CARNIVAL_TICKET" };

    /// <summary>True for an item Jacob hands out for a farming contest.</summary>
    public static bool IsReward(string tag)
        => tag != null && (Tickets.Contains(tag) || tag.StartsWith(TurboBookPrefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A contest reward in a task that does not earn it: the task is not a Garden task and does not declare the item as
    /// a drop of its own.
    /// </summary>
    internal static bool IsForeign(string tag, MethodTask task)
        => IsReward(tag) && task.HomeIsland != GardenIsland && !task.ProducesItem(tag);
}
