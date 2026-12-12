using System;
using System.Collections.Generic;
using System.Linq;
using static Coflnet.Sky.PlayerState.Services.MinionMechanics;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// While Derpy is mayor everything is collected: all at the term start (or now), again when a minion refills at double speed
/// before the term ends, and a last time <see cref="MinionMechanics.EndLead"/> before it ends.
/// A minion viewed since the term start with at most <see cref="StartTolerance"/> slots left is taken as collected: the mod
/// re-uploads the menu when its contents change, so the view shows the collect.
/// </summary>
public static class DerpyTermPlanner
{
    /// <summary>Slots a minion may still hold after its collect for the view to count as collected.</summary>
    public const double StartTolerance = 1;

    public static DerpyClaimPlan PlanDuringTerm(IReadOnlyList<PlacedMinion> minions, DerpyOutlook outlook, DateTime now)
    {
        var finalAt = outlook.TermEnd - EndLead;
        if (outlook.Status != DerpyStatus.InOffice || now >= outlook.TermEnd)
            return DerpyClaimPlan.Empty;
        var (fills, withoutRate) = DerpyClaimPlanner.FillsOf(minions);
        var startAt = now > outlook.TermStart ? now : outlook.TermStart;
        var collected = fills.Where(f => IsCollectedInTerm(f, outlook.TermStart)).ToHashSet();
        var trips = new List<ClaimTrip>();
        var starting = fills.Where(f => !collected.Contains(f)).ToList();
        if (starting.Count > 0)
            trips.Add(new ClaimTrip(ClaimTripKind.Start, startAt, starting.Select(f => StartClaim(f, startAt)).ToList()));
        var refills = fills.Select(f => RefillClaim(f, startAt, outlook.Term, finalAt, collected.Contains(f))).OfType<MinionClaim>().ToList();
        trips.AddRange(BatchRefills(refills));
        if (finalAt > startAt)
            trips.Add(new ClaimTrip(ClaimTripKind.Final, finalAt, fills.Select(f => FinalClaim(f, finalAt)).ToList()));
        return new DerpyClaimPlan(trips, 0, withoutRate, 0);
    }

    private static bool IsCollectedInTerm(MinionFill fill, DateTime termStart)
        => fill.SeenAt >= termStart && fill.OccupiedSlots <= StartTolerance;

    private static MinionClaim StartClaim(MinionFill fill, DateTime at)
    {
        var held = MinionFillModel.OccupancyAt(fill, at);
        var stacks = fill.Minion.AllStorage.Select(s => new StackPick(s.Tag, s.Count)).ToList();
        return new MinionClaim(fill, PlacedMinionKeys.For(fill.Minion), held, (int)Math.Ceiling(held), true, at, at, at, stacks);
    }

    /// <summary>
    /// The second collect of a minion that is empty at <paramref name="startAt"/> (or collected at its view)
    /// and full again before the final one.
    /// </summary>
    private static MinionClaim? RefillClaim(MinionFill fill, DateTime startAt, DerpyTerm term, DateTime finalAt, bool wasCollected)
    {
        var fullAt = wasCollected
            ? MinionFillModel.FullAt(fill, term)
            : MinionFillModel.TimeToReach(fill, 0, startAt, fill.CapacitySlots, term);
        var lead = fullAt - ReminderLead;
        var due = wasCollected && lead < startAt ? startAt : lead;
        if ((due <= startAt && !wasCollected) || due >= finalAt)
            return null;
        return new MinionClaim(fill, PlacedMinionKeys.For(fill.Minion), fill.CapacitySlots, (int)Math.Ceiling(fill.CapacitySlots), true, startAt, fullAt, due, []);
    }

    private static MinionClaim FinalClaim(MinionFill fill, DateTime at)
        => new(fill, PlacedMinionKeys.For(fill.Minion), 0, 0, true, at, at, at, []);

    private static IEnumerable<ClaimTrip> BatchRefills(List<MinionClaim> refills)
    {
        var remaining = refills.OrderBy(c => c.DueAt).ToList();
        while (remaining.Count > 0)
        {
            var at = remaining[0].DueAt;
            var members = remaining.Where(c => c.DueAt <= at + BatchHorizon).ToList();
            yield return new ClaimTrip(ClaimTripKind.Refill, at, members);
            remaining.RemoveAll(members.Contains);
        }
    }
}
