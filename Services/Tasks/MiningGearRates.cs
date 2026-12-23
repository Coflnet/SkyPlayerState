#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services.Gear;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>A gear rate; <paramref name="OwnGear"/> is false for the typical miner's rate, used while the player's gear is unknown.</summary>
public sealed record MiningGearRate(double CoinsPerHour, bool OwnGear);

/// <summary>
/// What players with gear like this player's make at a mining task, read from the measured gear model (<see cref="GearModelService"/>).
/// The stat buckets can not tell miners apart: their signals saturate (a Gemstone Gauntlet in the inventory, 4000 Mining Speed)
/// and leave out fortune and pristine, so 96 of 100 tracked Amber hours were in one bucket and a player who makes at most 20M/h
/// was shown the 47M/h of the best geared grinders (report of 2026-12-22).
/// </summary>
public class MiningGearRates
{
    /// <summary>Gear is replaced rarely and mostly for better one, so older gear at most understates.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    private static readonly string[] MiningStats =
        ["Mining Fortune", "Mining Speed", "Pristine", "Mining Spread", "Gemstone Fortune", "Ore Fortune", "Block Fortune", "Dwarven Metal Fortune"];

    private readonly Func<string, MeasuredTaskGear?> measured;

    /// <param name="measured">The last derivation of a task, null before the first one.</param>
    public MiningGearRates(Func<string, MeasuredTaskGear?> measured)
    {
        this.measured = measured;
    }

    /// <summary>
    /// Coins per hour at the gear score of the player, at the prices of the observed sessions. A player whose mining gear is not
    /// known gets the rate of the typical (median) miner: the stat bucket would show them the best miners' rate. Null (use the
    /// stat bucket) for other than mining tasks, without a player or without a rate curve.
    /// </summary>
    public MiningGearRate? For(string task, StateObject? state, DateTime now)
    {
        var info = state?.ExtractedInfo;
        if (info == null || !IsMining(GearCategories.ForTask(task)))
            return null;
        var model = measured(task);
        if (model?.Curve == null || GearScorer.For(task, model.Category) is not { } scorer)
            return null;
        var gear = MiningGear(info.CurrentGear, task, model.Category, now, scorer) ?? MiningGear(info.MiningGear, task, model.Category, now, scorer);
        var rate = gear == null ? TypicalRate(model.Curve) : RateAt(Steps(model.Curve, model.LateGame), scorer.Score(gear));
        return rate is { } coins ? new(coins, gear != null) : null;
    }

    /// <summary>The rate at the median score; a median merged with a higher percentile of the same rounded score is published as that one.</summary>
    private static double? TypicalRate(GearRateCurve curve)
        => curve.Points.Where(p => p.ScorePercentile >= 50 && p.CoinsPerHour > 0).MinBy(p => p.ScorePercentile)?.CoinsPerHour;

    private static bool IsMining(string? category) => category is GearModifierTable.MiningGem or GearModifierTable.MiningOre;

    /// <summary>
    /// The gear with the task's tool as the observations store it. Null unless the tool and as many armor pieces as the model
    /// asks of its builds are known and add to the score: someone in combat armor would otherwise be rated as a badly geared
    /// miner. A pet or equipment not seen for a while is kept: the last one seen is a better guess than none.
    /// </summary>
    private static ObservedGear? MiningGear(GearSnapshot? seen, string task, string category, DateTime now, GearScorer scorer)
    {
        if (seen == null || now - seen.ArmorAt > MaxAge || OptimalTool.Pick(seen.ToolCandidates, task) is not { } tool)
            return null;
        var snapshot = new GearSnapshot(seen);
        snapshot.Slots[GearSnapshot.Tool] = tool;
        snapshot.Slots = snapshot.Slots.ToDictionary(s => s.Key, s => GearNormalizer.Filter(s.Value, category, task));
        snapshot.Pet = snapshot.Pet == null ? null : GearNormalizer.FilterPet(snapshot.Pet, category, task);
        var gear = GearFingerprint.Observed(snapshot);
        return ArmorPieces(gear.Slots, (slot, piece) => scorer.PieceContribution(slot, piece) > 0) >= GearPlayerBuild.MinArmorPieces ? gear : null;
    }

    /// <summary>
    /// Keeps the worn gear as <see cref="ExtractedInfo.MiningGear"/> while it is mining gear, so the rates stay the same after
    /// changing to other armor (tasks are mostly looked up before going mining).
    /// </summary>
    public static void Remember(ExtractedInfo info)
    {
        if (info.CurrentGear is not { } gear || !gear.ToolCandidates.Any(HasMiningStat)
            || ArmorPieces(gear.Slots, (_, piece) => HasMiningStat(piece)) < GearPlayerBuild.MinArmorPieces)
            return;
        info.MiningGear = new GearSnapshot(gear) { ToolCandidates = gear.ToolCandidates.Where(HasMiningStat).ToList(), Bait = new(), Offhand = null };
    }

    private static int ArmorPieces(Dictionary<string, GearPiece> slots, Func<string, GearPiece, bool> counts)
        => GearSnapshot.ArmorSlots.Count(s => slots.TryGetValue(s, out var piece) && counts(s, piece));

    private static bool HasMiningStat(GearPiece piece) => MiningStats.Any(s => piece.Stats?.GetValueOrDefault(s) > 0);

    /// <summary>
    /// The curve's score percentiles, at the highest one at least the measured late game rate: the curve is capped at a multiple
    /// of the median player, far below what the best gear really makes. Better gear never makes less.
    /// </summary>
    internal static List<(double Score, double Rate)> Steps(GearRateCurve curve, GearLateGame? lateGame)
    {
        var steps = curve.Points.Where(p => p.CoinsPerHour > 0).OrderBy(p => p.Score).Select(p => (p.Score, Rate: p.CoinsPerHour)).ToList();
        if (lateGame != null && steps.Count > 0)
            steps[^1] = (steps[^1].Score, Math.Max(lateGame.CoinsPerHour, steps[^1].Rate));
        return steps;
    }

    /// <summary>
    /// Between two steps the rate grows by a constant factor per score, like the fitted curve: late stat gains are harder to
    /// get and worth more. Flat below the first and above the last step. Null without steps.
    /// </summary>
    internal static double? RateAt(List<(double Score, double Rate)> steps, double score)
    {
        if (steps.Count == 0)
            return null;
        var next = steps.FindIndex(s => s.Score > score);
        if (next <= 0)
            return next == 0 ? steps[0].Rate : steps[^1].Rate;
        var (low, high) = (steps[next - 1], steps[next]);
        var share = (score - low.Score) / (high.Score - low.Score);
        return low.Rate * Math.Pow(high.Rate / low.Rate, share);
    }
}
