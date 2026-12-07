using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Where the mod may highlight the minions the open scan still wants opened.</summary>
public static class MinionScanPositions
{
    public const int Cap = 30;
    private const string PrivateIslandZone = "Your Island";

    /// <summary>
    /// Minions of the last scan's batch that were not opened in the current pass, at most <see cref="Cap"/>, ordered by position.
    /// The batch is the rows seen within <see cref="MinionRowFilter.RowMaxAge"/> before the pass's previous menu (older rows are
    /// ghosts of minions that were picked up or moved); a first scan has no batch and lists nothing. Positions the player forgot
    /// are left out. Null when there are none, the cache is missing, the read failed, or the player is not known to be on their
    /// own island (a fresh scoreboard zone "Your Island"; a friend's island shows the same tab island). The caller asks only
    /// while a scan pass is open.
    /// </summary>
    public static async Task<List<GuidePosition>?> StillToOpen(IPlacedMinionCache? cache, RecommendationContext ctx)
    {
        if (cache == null || ctx.ProfileId == Guid.Empty || !TravelStep.IsInZone(PrivateIslandZone, ctx))
            return null;
        var pass = MinionScans.PassOf(ctx.Info, ctx.ProfileId);
        if (pass?.PreviousSeenAt is not { } previous || ctx.Info?.MinionsSeenAt?.TryGetValue(ctx.ProfileId, out var stamp) != true)
            return null;
        var rows = await ReadRows(cache, ctx.ProfileId, stamp);
        var opened = pass.Keys.ToHashSet();
        var positions = rows.Where(r => IsInBatch(r, previous, ctx) && !opened.Contains(PlacedMinionKeys.For(r)))
            .Select(r => r.Position!).Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ThenBy(p => p.Z).Take(Cap)
            .Select(p => new GuidePosition { X = p.X, Y = p.Y, Z = p.Z }).ToList();
        return positions.Count == 0 ? null : positions;
    }

    private static bool IsInBatch(PlacedMinion row, DateTime previous, RecommendationContext ctx)
    {
        if (row.Position == null || MinionChest.IsChest(row) || ctx.Now - row.SeenAt >= CassandraPlacedMinionStore.Ttl)
            return false;
        if (row.SeenAt < previous - MinionRowFilter.RowMaxAge)
            return false;
        return ctx.Preferences.ItemSuppression(MinionCollectProvider.Kind, MinionRowFilter.ForgetId(row.Position), ctx.Now) == null;
    }

    private static async Task<IReadOnlyList<PlacedMinion>> ReadRows(IPlacedMinionCache cache, Guid profile, DateTime stamp)
    {
        try
        {
            return (await cache.Get(profile, stamp)).Rows;
        }
        catch (Exception)
        {
            return [];
        }
    }
}
