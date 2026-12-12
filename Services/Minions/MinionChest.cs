using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// A Minion Chest next to a minion extends its storage. It is stored as a <see cref="PlacedMinion"/> row (key "chest:x,y,z") whose
/// <see cref="PlacedMinion.UnlockedSlots"/> is the capacity and whose <see cref="PlacedMinion.Storage"/> the filled stacks.
/// </summary>
public static class MinionChest
{
    public const string Tag = "MINION_CHEST";
    private const string ViewName = "Minion Chest";
    private const int PlayerInventorySlots = 36, RowSize = 9, DefaultCount = 64;

    public static bool IsChest(PlacedMinion row) => row.GeneratorTag == Tag;

    /// <summary>
    /// The chest shown by the view, null for another menu or without a position (the chest is located by it). The capacity is the number
    /// of container slots that are not filler panes; when the view shows no filler it is only the filled slots (smaller is the safe side).
    /// </summary>
    public static PlacedMinion? Parse(ChestView? chest, MinionPosition? position, DateTime seenAt)
    {
        if (chest?.Items == null || position == null || chest.Name?.Trim() != ViewName)
            return null;
        var container = ContainerOf(chest.Items);
        if (container == null)
            return null;
        var storage = container.Where(HasTag).Select(i => new MinionStack(i!.Tag!, i.Count ?? DefaultCount)).ToList();
        return new PlacedMinion
        {
            GeneratorTag = Tag, Type = Tag, Storage = storage, UnlockedSlots = CapacityOf(container, storage.Count),
            Position = position, SeenAt = seenAt
        };
    }

    private static List<Item?>? ContainerOf(IReadOnlyList<Item?> items)
    {
        var size = items.Count - PlayerInventorySlots;
        if (size < RowSize || size % RowSize != 0)
            return null;
        return items.Take(size).ToList();
    }

    private static bool HasTag(Item? item) => !string.IsNullOrEmpty(item?.Tag);

    private static bool IsFiller(Item? item)
        => item != null && string.IsNullOrEmpty(item.Tag) && string.IsNullOrWhiteSpace(item.ItemName);

    private static int CapacityOf(List<Item?> container, int filled)
    {
        var usable = container.Count(i => !IsFiller(i) && (i == null || HasTag(i)));
        var hasFiller = container.Any(IsFiller);
        return hasFiller ? usable : filled;
    }
}

/// <summary>The rows with their chests attached, and the chests that could not be assigned to one minion.</summary>
public record ChestAttachment(IReadOnlyList<PlacedMinion> Minions, int LooseChests);

/// <summary>Assigns every chest to the minion horizontally next to it (same height, one block away).</summary>
public static class MinionChests
{
    /// <summary>
    /// A chest next to exactly one minion is attached to it. A chest next to none or to two is left out and counted: the pairing
    /// is not known then. A minion with two chests next to it keeps none (the share is not known).
    /// </summary>
    public static ChestAttachment Attach(IReadOnlyList<PlacedMinion> rows)
    {
        var chests = rows.Where(MinionChest.IsChest).ToList();
        var minions = rows.Where(r => !MinionChest.IsChest(r)).ToList();
        var owners = chests.ToDictionary(c => c, c => minions.Where(m => IsNextTo(m, c)).ToList());
        var loose = owners.Count(o => o.Value.Count != 1);
        var attached = owners.Where(o => o.Value.Count == 1).GroupBy(o => o.Value[0]).ToList();
        var chestOf = attached.Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Key);
        loose += attached.Where(g => g.Count() > 1).Sum(g => g.Count());
        return new ChestAttachment(minions.Select(m => chestOf.TryGetValue(m, out var chest) ? m with { Chest = chest } : m).ToList(), loose);
    }

    private static bool IsNextTo(PlacedMinion minion, PlacedMinion chest)
    {
        if (minion.Position is not { } m || chest.Position is not { } c)
            return false;
        return m.Y == c.Y && Math.Abs(m.X - c.X) + Math.Abs(m.Z - c.Z) == 1;
    }
}
