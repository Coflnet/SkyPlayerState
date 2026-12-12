using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>One filled storage cell of a minion.</summary>
public record MinionStack(string Tag, int Count);

/// <summary>Block position of a placed minion.</summary>
public record MinionPosition(int X, int Y, int Z);

/// <summary>
/// What the menu of one placed minion showed. <see cref="Position"/> is null while the mod does not send it.
/// </summary>
public record PlacedMinion
{
    /// <summary>"LILY_PAD_GENERATOR_7"</summary>
    public string GeneratorTag { get; init; } = "";
    /// <summary>The generator tag without the tier, "LILY_PAD"</summary>
    public string Type { get; init; } = "";
    public int Tier { get; init; }
    public double? SecondsBetweenActions { get; init; }
    public int? MaxStorage { get; init; }
    /// <summary>"Resources Generated" of the minion item, the lifetime count; null when the menu does not show it.</summary>
    public long? ResourcesGenerated { get; init; }
    /// <summary>Tag of the fuel item, null when the slot is empty.</summary>
    public string? Fuel { get; init; }
    /// <summary>Tag of the shipping item (hopper), null when the slot is empty.</summary>
    public string? Shipping { get; init; }
    public IReadOnlyList<string> Upgrades { get; init; } = [];
    /// <summary>Filled storage cells only.</summary>
    public IReadOnlyList<MinionStack> Storage { get; init; } = [];
    /// <summary>Storage cells the tier has unlocked, filled or not.</summary>
    public int UnlockedSlots { get; init; }
    public MinionPosition? Position { get; init; }
    /// <summary>The Minion Chest next to this minion (see <see cref="MinionChests"/>), set when rows are read, never stored.</summary>
    public PlacedMinion? Chest { get; init; }
    /// <summary>The stacks of the minion and of its chest.</summary>
    public IEnumerable<MinionStack> AllStorage => Chest == null ? Storage : Storage.Concat(Chest.Storage);
    public DateTime SeenAt { get; init; }
}
