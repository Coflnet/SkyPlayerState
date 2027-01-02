using System;
using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Tasks merged into another task. Their stored aggregate rows (14 day TTL, read over 8 days) and the sessions still
/// running under the old name at deploy time are folded and read as the successor's, so the successor shows the merged
/// history at once instead of only its own part of it. Personal stats (task_player_stats) are
/// not summed: the row with more minutes left after its decay is read.
/// An entry can be deleted after 8 days (aggregates are read over 8 days) / 14 days (personal stats TTL) after the deploy
/// that retired the task.
/// </summary>
public static class RetiredTasks
{
    private static readonly Dictionary<string, string> Successors = new(StringComparer.OrdinalIgnoreCase)
    {
        // 2026-12-07: lava sea creatures drop shards all the time, so the shard split booked nearly every Jawbus and
        // Thunder session as "(Hunting)" and left plain Crimson Fishing without that loot (see CrimsonFishingTask)
        { "Crimson Fishing (Hunting)", "Crimson Fishing" },
        // 2027-01-01: one activity split by loot luck. Ghosts gave 157 and 152 shards/h in the two tasks, the dearer drop of
        // a period decided; in the Bayou a period without a shard was the other task at the same catch rate
        { "Ghost (Hunting)", "Ghost (The Mist)" },
        { "Bayou Fishing (Hunting)", "Bayou Fishing" },
        // 2027-01-02: the same split in the Hub and the Spider's Den, same catches and the same fishing stats
        { "Water Fishing (Hunting)", "Water Fishing" }
    };

    /// <summary>
    /// Retired tasks whose stat buckets were made from other stats than their successor's: hunting gear and level here,
    /// Combat and Mining level in the successor. The other retired tasks share their successor's stats.
    /// </summary>
    private static readonly HashSet<string> OtherStatBuckets = new(StringComparer.OrdinalIgnoreCase) { "Ghost (Hunting)" };

    /// <summary>
    /// The stat bucket a stored row counts for. A bucket made from other stats says nothing about the successor's, so the row
    /// only counts for the successor's overall rate.
    /// </summary>
    public static byte BucketOf(string task, int bucket)
        => OtherStatBuckets.Contains(task) ? StatScoreService.UnknownBucket : (byte)bucket;

    /// <summary>The name <paramref name="task"/> is stored and read under now: its successor when it was retired, else itself.</summary>
    public static string Current(string task)
        => task != null && Successors.TryGetValue(task, out var successor) ? successor : task;
}
