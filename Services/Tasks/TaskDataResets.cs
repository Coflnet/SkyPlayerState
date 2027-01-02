using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Per-task data cutoffs: aggregate rows and player stats from before the cutoff are ignored.
/// Fossil Excavation: the winsorizing sign flip (fixed 2026-10-25) corrupted its stored data.
/// An entry can be deleted 14 days (the row TTL) after its cutoff.
/// </summary>
public static class TaskDataResets
{
    /// <summary>
    /// Crystal Nucleus data before this is ignored: it was selected by its Divan Fragment loot, later it was only the
    /// bare nucleus zone visit; only run periods (<see cref="NucleusRunRouter"/>) count. Declared before
    /// <see cref="Cutoffs"/>: static fields initialize in text order.
    /// TODO: set at deploy time to the first full day (00:00 UTC) after the deploy that ships both the chat allowlist
    /// (SkyBackendForFrontend DefaultChatRegex with the nucleus lines) and this run attribution. The current value is a
    /// placeholder from hiding the task: left as is, zone-visit data from before that deploy would count.
    /// </summary>
    public static readonly DateTime CrystalNucleusCutoff = new(2026, 11, 11, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Yog and Bal data before this holds a Divan's Alloy of 2026-11-10 (see <see cref="NucleusMiningTask.BundleOnlyLoot"/>).
    /// Declared before <see cref="Cutoffs"/> for the same reason.
    /// </summary>
    public static readonly DateTime YogAndBalCutoff = new(2026, 11, 11, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// SkyBlock 0.28 "Mining Remastered" went live on 2026-12-08 (deploy announced for 13:00 UTC, 15:00 UTC is the safe side):
    /// it rebuilt the Gold Mine into the Golemforge and the Deep Caverns into new layers, cut pure ore yields (5 to 4 items,
    /// redstone and lapis up), halved the Lapis Zombie spawns and gave the Hub sea creatures and a 20 Fishing Speed base rod.
    /// Data from before it no longer describes <see cref="MiningRemasteredTasks"/>. Aggregate rows are per day, so the 12-08
    /// row (which mixes both sides) is skipped too and the community rates restart with 12-09; personal stats restart at the
    /// instant. Declared before <see cref="Cutoffs"/>: static fields initialize in text order.
    /// </summary>
    public static readonly DateTime MiningRemasteredCutoff = new(2026, 12, 8, 15, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// The tasks <see cref="MiningRemasteredCutoff"/> resets. Not reset: Coal Mining (its rate is the Crystal Hollows
    /// route), Obsidian Mining (The End), Miner Zombie (Hunting) (same mobs) and the Dwarven Mines and Crystal Hollows tasks.
    /// </summary>
    internal static readonly string[] MiningRemasteredTasks =
    [
        "Iron Mining", "Gold Mining", "Lapis Mining", "Emerald Mining", "Redstone Mining", "Diamond Mining", "Cobblestone Mining",
        "Lapis Zombie (Hunting)", "Water Fishing"
    ];

    /// <summary>
    /// First full day after the deploy that counts all run time of a tier (CollectionListener.KuudraRun, assumed 2027-01-03;
    /// aggregate rows are per day and pods of the old version still write on the deploy day). A later deploy moves this to
    /// the day after it.
    /// </summary>
    public static readonly DateTime KuudraRunTimeCutoff = new(2027, 1, 4, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Shown in the details of a reset task while its rows from before the cutoff can still exist (row TTL).</summary>
    private const string MiningRemasteredNote =
        "Community data restarted with the SkyBlock 0.28 update (2026-12-08), which changed this activity; older data is not used.";

    private static readonly TimeSpan RowTtl = TimeSpan.FromDays(14);

    private static readonly Dictionary<string, DateTime> Cutoffs = WithMiningRemastered(new(StringComparer.OrdinalIgnoreCase)
    {
        { "Fossil Excavation", new DateTime(2026, 10, 26, 0, 0, 0, DateTimeKind.Utc) },
        // the old AFK check (rare pool in the bucket rate) dropped normal sessions and kept the lucky ones: 96% rare value
        { "Diana", new DateTime(2026, 10, 26, 0, 0, 0, DateTimeKind.Utc) },
        // a login into the same zone counted the offline time as played (up to 45 days in one session), see
        // CollectionListener.HandleScoreboard; the first full day after the deploy on 2027-01-03
        { "Bayou Hotspot Fishing", new DateTime(2027, 1, 4, 0, 0, 0, DateTimeKind.Utc) },
        // every Crystal Hollows session with a Divan Fragment was labelled Crystal Nucleus (selection on outcome, 46M/h)
        { "Crystal Nucleus", CrystalNucleusCutoff },
        // a 1.7B Divan's Alloy claim (nucleus bundle loot, 2026-11-10) folded into its rare pool: 55.8M/h from 2.3 hours
        { "Yog and Bal", YogAndBalCutoff },
        // 26 bazaar bought Bobbin' Time books (1.7B), Behemoth pots booked as loot and a merged dungeon chest claim: 484M/h
        // from 3.9 hours, 2.84B of it an untraced rare pool (see TaskPeriodFolder.UndeclaredExpensive)
        // 11-29, not 11-28: pods of the old version may still write rows on the deploy day
        { "Helix Honey Lathering", new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc) },
        // most run time was lost, it only counted next to the loot (50.3M/h shown for T5); covers the stockpile moves
        // credited as claims before 2026-11-28 too
        { "Kuudra T1", KuudraRunTimeCutoff },
        { "Kuudra T2", KuudraRunTimeCutoff },
        { "Kuudra T3", KuudraRunTimeCutoff },
        { "Kuudra T4", KuudraRunTimeCutoff },
        { "Kuudra T5", KuudraRunTimeCutoff }
    });

    private static Dictionary<string, DateTime> WithMiningRemastered(Dictionary<string, DateTime> cutoffs)
    {
        foreach (var task in MiningRemasteredTasks)
            cutoffs[task] = MiningRemasteredCutoff;
        return cutoffs;
    }

    public static bool IsBeforeReset(string task, DateTime at)
        => task != null && Cutoffs.TryGetValue(task, out var cutoff) && at < cutoff;

    /// <summary>
    /// A details line telling the player why <paramref name="task"/>'s community data is young: only for a game update reset
    /// (<see cref="MiningRemasteredTasks"/>) and only until its old rows expired. Null otherwise.
    /// </summary>
    public static string NoteFor(string task, DateTime now)
    {
        if (task == null || !MiningRemasteredTasks.Contains(task, StringComparer.OrdinalIgnoreCase))
            return null;
        return now < MiningRemasteredCutoff + RowTtl ? MiningRemasteredNote : null;
    }
}
