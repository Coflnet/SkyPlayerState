using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>The rows the advisor acts on and how many it left out. Chests are attached to their minion (<see cref="PlacedMinion.Chest"/>); <paramref name="LooseChests"/> could not be assigned to one.</summary>
public record UsableMinions(IReadOnlyList<PlacedMinion> Rows, int TooOld, int LooseChests = 0);

/// <summary>Which stored rows a collect recommendation may act on.</summary>
public static class MinionRowFilter
{
    /// <summary>A row older than this may be a minion the player picked up or changed since: it is counted, never acted on.</summary>
    public static readonly TimeSpan RowMaxAge = TimeSpan.FromDays(7);
    /// <summary>The item preference id that stops the advisor from tracking the minion at a position.</summary>
    public const string ForgetPrefix = "minion_collect:pos:";

    public static string ForgetId(MinionPosition position) => $"{ForgetPrefix}{position.X},{position.Y},{position.Z}";

    /// <summary>
    /// Drops rows the player forgot (<paramref name="forgotten"/> says which positions), rows of an unlocated minion that a newer
    /// row of the same type supersedes (the minion got a position since), and rows older than <see cref="RowMaxAge"/> (counted).
    /// </summary>
    public static UsableMinions Usable(IReadOnlyList<PlacedMinion> rows, DateTime now, Func<MinionPosition, bool> forgotten)
    {
        var kept = rows.Where(r => r.Position == null || !forgotten(r.Position)).Where(r => !IsSuperseded(r, rows)).ToList();
        var fresh = kept.Where(r => now - r.SeenAt <= RowMaxAge).ToList();
        var attachment = MinionChests.Attach(fresh);
        var tooOld = kept.Count(r => !MinionChest.IsChest(r)) - attachment.Minions.Count;
        return new UsableMinions(attachment.Minions, tooOld, attachment.LooseChests);
    }

    private static bool IsSuperseded(PlacedMinion row, IReadOnlyList<PlacedMinion> rows)
        => row.Position == null && rows.Any(o => o.Type == row.Type && o.SeenAt > row.SeenAt && !ReferenceEquals(o, row));
}
