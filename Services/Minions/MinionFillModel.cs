using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.Core;

namespace Coflnet.Sky.PlayerState.Services;

public enum RateConfidence
{
    Normal,
    /// <summary>The minion type is not in minion_data.json: the products are a guess.</summary>
    Low
}

/// <summary>
/// What the fill model knows about one minion. <see cref="SlotsPerSecond"/> is the rate at normal speed (outside a Derpy term),
/// <see cref="CapacitySlots"/> the usable slots (a second product wastes part of a slot), <see cref="OccupiedSlots"/>
/// the filled slots at <see cref="PlacedMinion.SeenAt"/>.
/// </summary>
public record MinionFill(PlacedMinion Minion, double SlotsPerSecond, double CapacitySlots, double OccupiedSlots, RateConfidence Confidence)
{
    public DateTime SeenAt => Minion.SeenAt;
    /// <summary>A full minion with a hopper keeps selling instead of losing items.</summary>
    public bool SellsWhenFull => Minion.Shipping != null;
}

/// <summary>
/// Estimates when a placed minion is full, from what its menu showed (see <see cref="MinionMechanics"/> for the parameters):
/// slot rate = sum over products of items per second / (64 * compact ratio). Pure; time and the Derpy term are inputs.
/// </summary>
public static class MinionFillModel
{
    /// <summary>The fill state of a minion, null when neither the menu nor minion_data.json gives a delay or a capacity.</summary>
    public static MinionFill? Create(PlacedMinion minion)
    {
        var data = MinionData.ForType(TypeOf(minion));
        var delay = DelaySeconds(minion, data);
        var slots = KnownSlots(minion, data) + (minion.Chest?.UnlockedSlots ?? 0);
        if (delay == null || slots == null)
            return null;
        var harvestSeconds = delay.Value * MinionMechanics.DefaultActionsPerHarvest;
        var multiplier = MinionMechanics.OutputMult(minion.Fuel);
        var known = data != null && data.Products.Any(p => p.PerTime > 0);
        var products = MinionProduction.PerHarvest(known
            ? data!.Products.Select(p => (p.Tag, p.PerTime))
            : [("", MinionMechanics.UnknownTypePerTime)], data?.Name ?? "", minion.Tier, minion.Fuel,
            minion.Upgrades, harvestSeconds, multiplier);
        // Very rare drops still contribute to the rate, but do not reserve a stack until seen.
        var stacks = Math.Max(1, products.Count(p => p.Value >= 0.001 || minion.AllStorage.Any(s => s.Tag == p.Key)));
        var available = slots.Value - (stacks - 1) * MinionMechanics.PartialSlotSlack;
        var occupied = OccupiedSlots(minion);
        var ratios = products.Keys.ToDictionary(tag => tag, tag => MinionMechanics.CompactRatio(minion.Upgrades, tag));
        // Reserve room for all raw batches at once, plus one output stack per product.
        var residue = ratios.Values.Sum(r => r < MinionMechanics.StackSize ? 0 : Math.Ceiling(r / MinionMechanics.StackSize));
        var snowBlocks = ratios.GetValueOrDefault("SNOW_BALL") == 640 && minion.Upgrades.Contains("COMPACTOR");
        if (snowBlocks)
            residue = 4; // One raw slot and three slots for the 160 blocks in an enchanted snow block.
        if (residue + stacks > slots.Value)
        {
            ratios.Clear();
            if (snowBlocks)
                ratios["SNOW_BALL"] = 4;
            residue = 0;
        }
        double rate = 0;
        foreach (var (tag, amount) in products)
        {
            var ratio = ratios.GetValueOrDefault(tag, 1);
            if (ratio > 1 && occupied < slots.Value)
            {
                // Capacity already reserves the raw stacks. Count only their progress toward the next output.
                var raw = minion.AllStorage.Where(s => s.Tag == tag).Sum(s => s.Count);
                occupied -= raw * (1 - 1 / ratio) / MinionMechanics.StackSize;
                if (snowBlocks && ratio == 640)
                {
                    var blocks = minion.AllStorage.Where(s => s.Tag == "SNOW_BLOCK").Sum(s => s.Count);
                    occupied -= blocks * (1 - 1d / 160) / MinionMechanics.StackSize;
                }
            }
            rate += amount * multiplier / harvestSeconds / (MinionMechanics.StackSize * ratio);
        }
        var capacity = Math.Max(MinionMechanics.PartialSlotSlack, available - residue);
        var confidence = !known || minion.Upgrades.Any(u => MinionSetupData.Upgrade(u) is not { UnknownOutput: false })
            || minion.Fuel != null && MinionSetupData.Fuel(minion.Fuel) is not { Approximate: false }
            ? RateConfidence.Low : RateConfidence.Normal;
        return new MinionFill(minion, rate, capacity, occupied, confidence);
    }

    private static string TypeOf(PlacedMinion minion)
        => string.IsNullOrEmpty(minion.Type) ? PlacedMinionParser.TypeOf(minion.GeneratorTag) : minion.Type;

    /// <summary>Menu lore includes the current fuel and upgrade speed. Only add them to a base delay.</summary>
    private static double? DelaySeconds(PlacedMinion minion, MinionData.Minion? data)
    {
        if (minion.SecondsBetweenActions is > 0)
            return minion.SecondsBetweenActions;
        if (data == null || minion.Tier < 1 || minion.Tier > data.TierDelay.Count)
            return null;
        var speed = MinionMechanics.SpeedBoost(minion.Fuel, data.Type)
            + minion.Upgrades.Sum(u => MinionSetupData.Upgrade(u)?.SpeedBoost ?? 0);
        var inferno = data.Name == "Inferno Minion" ? MinionProduction.InfernoFuel(minion.Fuel)?.Speed : null;
        return data.TierDelay[minion.Tier - 1] / (1 + speed) / (inferno ?? 1);
    }

    private static double? KnownSlots(PlacedMinion minion, MinionData.Minion? data)
    {
        if (minion.UnlockedSlots > 0)
            return minion.UnlockedSlots;
        if (minion.MaxStorage is > 0)
            return (double)minion.MaxStorage.Value / MinionMechanics.StackSize;
        if (data == null || minion.Tier < 1 || minion.Tier > data.Storage.Count)
            return null;
        return (double)data.Storage[minion.Tier - 1] / MinionMechanics.StackSize;
    }

    /// <summary>Filled slots of the view: the items of every stack in units of a full stack.</summary>
    public static double OccupiedSlots(PlacedMinion minion)
        => minion.AllStorage.Sum(s => (double)s.Count) / MinionMechanics.StackSize;

    /// <summary>Slots filled at <paramref name="at"/>, capped at the capacity.</summary>
    public static double OccupancyAt(MinionFill fill, DateTime at, DerpyTerm? term = null)
        => OccupancyFrom(fill, fill.OccupiedSlots, fill.SeenAt, at, term);

    /// <summary>Slots filled at <paramref name="at"/> when it held <paramref name="slots"/> at <paramref name="from"/> (for example after a claim).</summary>
    public static double OccupancyFrom(MinionFill fill, double slots, DateTime from, DateTime at, DerpyTerm? term = null)
    {
        if (at <= from)
            return Math.Min(fill.CapacitySlots, slots);
        return Math.Min(fill.CapacitySlots, slots + fill.SlotsPerSecond * WeightedSeconds(from, at, term));
    }

    /// <summary>When the minion is full; its view time when it already was.</summary>
    public static DateTime FullAt(MinionFill fill, DerpyTerm? term = null)
        => TimeToReach(fill, fill.OccupiedSlots, fill.SeenAt, fill.CapacitySlots, term);

    /// <summary>When the minion holds <paramref name="target"/> slots, going from <paramref name="slots"/> at <paramref name="from"/>; <paramref name="from"/> when it already does.</summary>
    public static DateTime TimeToReach(MinionFill fill, double slots, DateTime from, double target, DerpyTerm? term = null)
    {
        if (target <= slots)
            return from;
        if (fill.SlotsPerSecond <= 0)
            return DateTime.MaxValue;
        return TimeForWeightedSeconds(from, (target - slots) / fill.SlotsPerSecond, term);
    }

    /// <summary>Seconds between the times where the rate counts <see cref="MinionMechanics.DerpyOutputMult"/> times inside the term.</summary>
    private static double WeightedSeconds(DateTime from, DateTime to, DerpyTerm? term)
    {
        var seconds = (to - from).TotalSeconds;
        if (term == null)
            return seconds;
        var overlapStart = from > term.Start ? from : term.Start;
        var overlapEnd = to < term.End ? to : term.End;
        var overlap = Math.Max(0, (overlapEnd - overlapStart).TotalSeconds);
        return seconds + overlap * (MinionMechanics.DerpyOutputMult - 1);
    }

    private static DateTime TimeForWeightedSeconds(DateTime from, double weighted, DerpyTerm? term)
    {
        var cursor = from;
        foreach (var (until, weight) in Segments(term))
        {
            if (until <= cursor)
                continue;
            var capacity = (until - cursor).TotalSeconds * weight;
            if (capacity >= weighted)
                return AddSecondsClamped(cursor, weighted / weight);
            weighted -= capacity;
            cursor = until;
        }
        return DateTime.MaxValue;
    }

    /// <summary>Beyond a century counts as never (a vanishing rate), instead of overflowing the date.</summary>
    private static DateTime AddSecondsClamped(DateTime time, double seconds)
        => seconds > 100 * 365.25 * 86400 ? DateTime.MaxValue : time.AddSeconds(seconds);

    private static IEnumerable<(DateTime Until, double Weight)> Segments(DerpyTerm? term)
    {
        if (term != null)
        {
            yield return (term.Start, 1);
            yield return (term.End, MinionMechanics.DerpyOutputMult);
        }
        yield return (DateTime.MaxValue, 1);
    }
}
