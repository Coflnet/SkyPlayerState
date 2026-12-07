using System;
using System.Collections.Generic;
using System.Linq;
using static Coflnet.Sky.PlayerState.Services.MinionMechanics;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Plans which minion slots to empty before Derpy's term so nothing overflows, while the rest stays in the minions
/// to be collected under Derpy's exp bonus. Pure: time, minions and the outlook are inputs.
/// With T the term start and rate 1x before it: the minion holds O(now) = min(U, occupancy), will overflow by
/// E = O + rho * (T - now) - U slots; claiming k = ceil(E) whole slots anywhere in [t_k, fullAt] prevents that.
/// </summary>
public static class DerpyClaimPlanner
{
    private const double Epsilon = 1e-6;

    public static DerpyClaimPlan PlanBeforeTerm(IReadOnlyList<PlacedMinion> minions, DerpyOutlook outlook, DateTime now, ClaimOptions? options = null)
    {
        options ??= new ClaimOptions();
        if (!outlook.IsScheduled || now >= outlook.TermStart)
            return DerpyClaimPlan.Empty;
        var (fills, withoutRate) = FillsOf(minions);
        var claims = new List<MinionClaim>();
        var held = 0.0;
        var hoppers = 0;
        foreach (var fill in fills)
        {
            if (fill.SellsWhenFull)
            {
                hoppers++;
                continue;
            }
            var claim = ClaimOf(fill, outlook.TermStart, now, options);
            held += Math.Max(0, MinionFillModel.OccupancyAt(fill, now) - (claim?.Slots ?? 0));
            if (claim != null)
                claims.Add(claim);
        }
        return new DerpyClaimPlan(Batch(claims), held, withoutRate, hoppers);
    }

    internal static (List<MinionFill> Fills, int WithoutRate) FillsOf(IReadOnlyList<PlacedMinion> minions)
    {
        var fills = minions.Select(MinionFillModel.Create).OfType<MinionFill>().ToList();
        return (fills, minions.Count - fills.Count);
    }

    private static MinionClaim? ClaimOf(MinionFill fill, DateTime termStart, DateTime now, ClaimOptions options)
    {
        var overflow = OverflowSlots(fill, termStart, now);
        if (overflow <= Epsilon)
            return null;
        var slots = (int)Math.Ceiling(overflow - Epsilon);
        var (stacks, all) = PickStacks(fill.Minion, overflow, slots >= fill.CapacitySlots - Epsilon, options.ItemXp);
        var (start, fullAt, due) = Window(fill, slots, now, all);
        return new MinionClaim(fill, PlacedMinionKeys.For(fill.Minion), overflow, slots, all, start, fullAt, due, stacks);
    }

    /// <summary>Slots that would not fit by the term start: occupancy now plus what 1x production adds, less the capacity.</summary>
    public static double OverflowSlots(MinionFill fill, DateTime termStart, DateTime now)
    {
        var held = MinionFillModel.OccupancyAt(fill, now);
        return held + fill.SlotsPerSecond * (termStart - now).TotalSeconds - fill.CapacitySlots;
    }

    /// <summary>
    /// The claim helps from the moment k slots are filled until the minion is full; the reminder is due a lead before that.
    /// Collecting everything cannot take more than the capacity, so its window starts at the reminder (a lead before full).
    /// </summary>
    private static (DateTime Start, DateTime FullAt, DateTime Due) Window(MinionFill fill, int slots, DateTime now, bool collectAll)
    {
        var full = MinionFillModel.FullAt(fill);
        var reached = MinionFillModel.TimeToReach(fill, fill.OccupiedSlots, fill.SeenAt, Math.Min(slots, fill.CapacitySlots));
        var start = reached > now ? reached : now;
        var fullAt = full > start ? full : start;
        var lead = fullAt - ReminderLead;
        if (collectAll)
        {
            var due = lead > now ? lead : now;
            return (due, fullAt, due);
        }
        return (start, fullAt, lead < start ? start : lead);
    }

    /// <summary>
    /// Stacks to take until the overflow is covered: lowest skill exp first (the high exp ones are better collected under Derpy),
    /// without exp data raw items before enchanted ones, then the fullest. The stacks the minion holds now may not cover the
    /// overflow yet (it fills until the claim is due); <see cref="MinionClaim.Describe"/> then names only the count.
    /// </summary>
    internal static (List<StackPick> Stacks, bool CollectAll) PickStacks(PlacedMinion minion, double overflow, bool everything, Func<string, double?>? itemXp)
    {
        var ordered = minion.AllStorage.OrderBy(s => XpKey(s.Tag, itemXp)).ThenByDescending(s => s.Count).ToList();
        if (everything)
            return (ordered.Select(ToPick).ToList(), true);
        var picks = new List<StackPick>();
        var taken = 0.0;
        foreach (var stack in ordered.TakeWhile(_ => taken < overflow - Epsilon))
        {
            picks.Add(ToPick(stack));
            taken += (double)stack.Count / StackSize;
        }
        return (picks, false);
    }

    private static StackPick ToPick(MinionStack stack) => new(stack.Tag, stack.Count);

    /// <summary>Exp per item when known; else raw items sort first (0) and enchanted ones last.</summary>
    private static double XpKey(string tag, Func<string, double?>? itemXp)
        => itemXp?.Invoke(tag) ?? (tag.StartsWith("ENCHANTED_", StringComparison.Ordinal) ? double.MaxValue : 0);

    /// <summary>The first trip is at the earliest reminder and takes every minion whose window is open by then; the rest follow.</summary>
    internal static List<ClaimTrip> Batch(List<MinionClaim> claims)
    {
        var trips = new List<ClaimTrip>();
        var remaining = claims.ToList();
        while (remaining.Count > 0)
        {
            var at = remaining.Min(c => c.DueAt);
            var members = remaining.Where(c => c.WindowStart <= at).ToList();
            trips.Add(new ClaimTrip(ClaimTripKind.Claim, at, members));
            remaining.RemoveAll(members.Contains);
        }
        return trips;
    }
}
