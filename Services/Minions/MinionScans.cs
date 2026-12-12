using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>A scan pass the player is in: minions opened so far and how many are placed (null while unknown).</summary>
public record ActiveMinionScan(int Opened, int? Total, bool Refresh);

/// <summary>
/// Progress of the minion scan, kept in the state (<see cref="ExtractedInfo.MinionScans"/>) so the advisor needs no table
/// read. A pass starts with the first minion menu opened while the profile's rows are missing or older than
/// <see cref="MinionRowFilter.RowMaxAge"/>, counts distinct minions and ends when as many were opened as the tab widget shows
/// placed, or when no minion was opened for <see cref="IdleTimeout"/>. Minions without a position share a row when they look
/// alike, so such a pass can stay below the total and ends by the idle timeout.
/// </summary>
public static class MinionScans
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);
    /// <summary>How long after its start an idled-out pass with a known total may be resumed.</summary>
    public static readonly TimeSpan ResumeWindow = TimeSpan.FromHours(24);
    private const int MaxKeys = 100;
    private static readonly TimeSpan ReadingLead = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Counts an opened minion menu (a Minion Chest view keeps the pass alive but is no minion). Must run before the profile's
    /// <see cref="ExtractedInfo.MinionsSeenAt"/> moves to this menu: it is the "previous seen" time that decides whether a pass is due.
    /// </summary>
    public static void Opened(ExtractedInfo info, PlacedMinion minion)
    {
        var profile = info.CurrentProfileId;
        info.MinionScans ??= new();
        info.MinionScans.TryGetValue(profile, out var pass);
        if (pass == null || !CanContinue(info, profile, pass, minion.SeenAt))
            pass = Start(info, profile, minion.SeenAt);
        if (pass == null)
            return;
        Add(pass, MinionChest.IsChest(minion) ? null : PlacedMinionKeys.For(minion), minion.SeenAt);
        FinishIfComplete(info, profile);
    }

    /// <summary>Ends the pass when every placed minion was opened; a later change of the placed count must not bring it back.</summary>
    public static void FinishIfComplete(ExtractedInfo info, Guid profile)
    {
        if (info.MinionScans?.TryGetValue(profile, out var pass) != true || pass.Finished)
            return;
        if (PlacedOf(info, profile, pass) is { } placed && pass.Keys.Count >= placed)
            pass.Finished = true;
    }

    /// <summary>
    /// The pass to show at <paramref name="now"/>, null when none is open (never started, finished or idle). The total is the
    /// tab count's placed value only when that reading is not older than the pass; else it is unknown.
    /// </summary>
    public static ActiveMinionScan? Active(ExtractedInfo? info, Guid profile, DateTime now)
    {
        if (PassOf(info, profile) is not { } pass || !IsOpen(pass, now))
            return null;
        var total = PlacedOf(info!, profile, pass);
        if (total != null && pass.Keys.Count >= total)
            return null;
        return new ActiveMinionScan(total == null ? pass.Keys.Count : Math.Min(pass.Keys.Count, total.Value), total, pass.Refresh);
    }

    /// <summary>The profile's last or current pass, null when there was none.</summary>
    public static MinionScanPass? PassOf(ExtractedInfo? info, Guid profile)
        => info?.MinionScans?.TryGetValue(profile, out var pass) == true ? pass : null;

    /// <summary>
    /// A pass goes on while it is open. One that idled out resumes only within <see cref="ResumeWindow"/> and only while it is known
    /// to be incomplete (a known placed count above the keys opened); without a total it ends for good at the idle timeout, else a
    /// pass that can never finish would come back with every collection round.
    /// </summary>
    private static bool CanContinue(ExtractedInfo info, Guid profile, MinionScanPass pass, DateTime at)
    {
        if (pass.Finished)
            return false;
        if (IsOpen(pass, at))
            return true;
        return pass.StartedAt > at - ResumeWindow && PlacedOf(info, profile, pass) is { } placed && pass.Keys.Count < placed;
    }

    private static bool IsOpen(MinionScanPass pass, DateTime now) => !pass.Finished && now - pass.LastOpenedAt <= IdleTimeout;

    private static MinionScanPass? Start(ExtractedInfo info, Guid profile, DateTime at)
    {
        DateTime? previousSeen = info.MinionsSeenAt?.TryGetValue(profile, out var seen) == true ? seen : null;
        var due = previousSeen == null || at - previousSeen > MinionRowFilter.RowMaxAge;
        if (!due)
            return null;
        var refresh = previousSeen != null && at - previousSeen <= CassandraPlacedMinionStore.Ttl;
        return info.MinionScans[profile] = new MinionScanPass { StartedAt = at, LastOpenedAt = at, Refresh = refresh, PreviousSeenAt = previousSeen };
    }

    private static void Add(MinionScanPass pass, string? key, DateTime at)
    {
        if (at > pass.LastOpenedAt)
            pass.LastOpenedAt = at;
        if (key != null && pass.Keys.Count < MaxKeys && !pass.Keys.Contains(key))
            pass.Keys.Add(key);
    }

    /// <summary>The placed count of a reading taken no earlier than 5 minutes before the pass started, null when unknown or implausible.</summary>
    private static int? PlacedOf(ExtractedInfo info, Guid profile, MinionScanPass pass)
    {
        if (info.MinionCounts?.TryGetValue(profile, out var reading) != true || reading.SeenAt < pass.StartedAt - ReadingLead)
            return null;
        return reading.Placed > 0 ? reading.Placed : null;
    }
}
