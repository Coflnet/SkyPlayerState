using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>One stack of a minion's storage the player is told to take.</summary>
public record StackPick(string Tag, int Count);

/// <summary>
/// What to take from one minion: <see cref="Slots"/> slots (<see cref="Stacks"/> lists which stacks), or everything.
/// <see cref="WindowStart"/> to <see cref="FullAt"/> is when the claim helps; <see cref="DueAt"/> is the reminder time inside it.
/// </summary>
public record MinionClaim(MinionFill Fill, string Key, double OverflowSlots, int Slots, bool CollectAll, DateTime WindowStart,
    DateTime FullAt, DateTime DueAt, IReadOnlyList<StackPick> Stacks)
{
    public PlacedMinion Minion => Fill.Minion;

    /// <summary>"Redstone IX (12, 70, -3): take 3 stacks of Redstone Dust" or "...: collect all".</summary>
    public string Describe(Func<string, string> itemName)
        => $"{MinionLabel.Of(Minion)}: {(CollectAll ? "collect all" : "take " + StacksText(itemName))}";

    private string StacksText(Func<string, string> itemName)
        => Stacks.Sum(s => (double)s.Count) / MinionMechanics.StackSize < OverflowSlots - 1e-6
            ? $"{Slots} {(Slots == 1 ? "stack" : "stacks")}"
            : string.Join(", ", Stacks.GroupBy(s => s.Tag).Select(g => $"{g.Count()} {(g.Count() == 1 ? "stack" : "stacks")} of {itemName(g.Key)}"));
}

public enum ClaimTripKind
{
    /// <summary>A partial claim before Derpy's term.</summary>
    Claim,
    /// <summary>Everything at the start of Derpy's term (or now, when it runs already).</summary>
    Start,
    /// <summary>A second collect of minions that refill at double speed before the term ends.</summary>
    Refill,
    /// <summary>The last collect shortly before the term ends.</summary>
    Final
}

/// <summary>Minions visited together at <see cref="At"/>.</summary>
public record ClaimTrip(ClaimTripKind Kind, DateTime At, IReadOnlyList<MinionClaim> Claims);

/// <summary>
/// The trips of a plan. <see cref="HeldSlots"/> are the slots (of the minions without a hopper) that need no claim before the term
/// and stay in the minions for Derpy's exp bonus. Claims are never remembered: the mod re-uploads a minion's menu whenever
/// its contents change, so the next plan from the fresh row no longer asks for a claim that was done.
/// </summary>
public record DerpyClaimPlan(IReadOnlyList<ClaimTrip> Trips, double HeldSlots, int WithoutRate, int HopperSkipped)
{
    public static readonly DerpyClaimPlan Empty = new([], 0, 0, 0);
    public DateTime? NextEventAt => Trips.Count == 0 ? null : Trips[0].At;
}

/// <summary>Inputs of the planners that are not minions or time.</summary>
public record ClaimOptions
{
    /// <summary>Experience of one item of a tag for the minion's skill (the MINION_STORAGE xp), null when unknown.</summary>
    public Func<string, double?>? ItemXp { get; init; }
}

/// <summary>"Redstone IX (12, 70, -3)".</summary>
public static class MinionLabel
{
    private static readonly string[] Roman = ["", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII"];

    public static string Of(PlacedMinion minion)
    {
        var name = Tasks.MinionData.ForType(minion.Type)?.Name.Replace(" Minion", "") ?? minion.Type.Replace('_', ' ');
        var tier = minion.Tier is > 0 and < 13 ? " " + Roman[minion.Tier] : "";
        var position = minion.Position == null ? "" : $" ({minion.Position.X}, {minion.Position.Y}, {minion.Position.Z})";
        return name + tier + position + (minion.Chest == null ? "" : " + Minion Chest");
    }
}
