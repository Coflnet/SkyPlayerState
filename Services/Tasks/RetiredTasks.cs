using System;
using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Tasks merged into another task. Their stored aggregate rows (14 day TTL, read over 8 days) and the sessions still
/// running under the old name at deploy time are folded and read as the successor's, so the successor shows the merged
/// history at once instead of only its own part of it. Personal stats (task_player_stats) are not merged.
/// An entry can be deleted after 8 days (aggregates are read over 8 days) / 14 days (personal stats TTL) after the deploy
/// that retired the task.
/// </summary>
public static class RetiredTasks
{
    private static readonly Dictionary<string, string> Successors = new(StringComparer.OrdinalIgnoreCase)
    {
        // 2026-12-07: lava sea creatures drop shards all the time, so the shard split booked nearly every Jawbus and
        // Thunder session as "(Hunting)" and left plain Crimson Fishing without that loot (see CrimsonFishingTask)
        { "Crimson Fishing (Hunting)", "Crimson Fishing" }
    };

    /// <summary>The name <paramref name="task"/> is stored and read under now: its successor when it was retired, else itself.</summary>
    public static string Current(string task)
        => task != null && Successors.TryGetValue(task, out var successor) ? successor : task;
}
