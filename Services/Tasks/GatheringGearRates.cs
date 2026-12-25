#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Services.Gear;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>A gear rate; <paramref name="OwnGear"/> is false for the rate at typical gear, used while the player's gear is unknown.</summary>
public sealed record GatheringGearRate(double CoinsPerHour, bool OwnGear);

/// <summary>
/// What players with gear like this player's make at a mining, farming, foraging or fishing task, read from the measured gear model
/// (<see cref="GearModelService"/>).
/// The stat buckets can not tell miners apart: their signals saturate (a Gemstone Gauntlet in the inventory, 4000 Mining Speed)
/// and leave out fortune and pristine, so 96 of 100 tracked Amber hours were in one bucket and a player who makes at most 20M/h
/// was shown the 47M/h of the best geared grinders (report of 2026-12-22). The other gathering buckets likewise showed typically
/// 1.6x, up to 5x (Wheat, Cocoa) what the 75th gear percentile makes (check of 2026-12-23).
/// </summary>
public class GatheringGearRates
{
    /// <summary>Gear is replaced rarely and mostly for better one, so older gear at most understates.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    private const string Mining = "mining";
    /// <summary>Per kind of gathering the stats its gear scores weigh (<see cref="GearScoreFormulas"/>), by which its gear is told apart.</summary>
    private static readonly Dictionary<string, string[]> Stats = new()
    {
        [Mining] = ["Mining Fortune", "Mining Speed", "Pristine", "Mining Spread", "Gemstone Fortune", "Ore Fortune", "Block Fortune", "Dwarven Metal Fortune"],
        ["farming"] = ["Farming Fortune", .. FarmingCrops.CropFortuneStats],
        ["foraging"] = ["Foraging Fortune", "Sweep"],
        ["fishing"] = ["Sea Creature Chance", "Fishing Speed", "Double Hook Chance", "Trophy Chance"]
    };

    private const int SetsPerPage = 9;
    private static readonly Regex ArmorSetsPage = new(@"^\((\d{1,2})/\d+\) Armor Sets$", RegexOptions.Compiled);

    private readonly Func<string, MeasuredTaskGear?> measured;

    /// <param name="measured">The last derivation of a task, null before the first one.</param>
    public GatheringGearRates(Func<string, MeasuredTaskGear?> measured)
    {
        this.measured = measured;
    }

    /// <summary>
    /// Coins per hour at the score of the player's best gear for the task: worn or in the wardrobe, as nobody gathers in the weaker set.
    /// At the prices of the observed sessions. A player whose gear for it is not known gets the rate at the median gear score:
    /// the stat bucket would show them the best players' rate. Null (use the stat bucket) for other than gathering tasks, without a
    /// player or without a rate curve.
    /// </summary>
    public GatheringGearRate? For(string task, StateObject? state, DateTime now)
    {
        var info = state?.ExtractedInfo;
        if (info == null || !IsGathering(GearCategories.ForTask(task)))
            return null;
        var model = measured(task);
        if (model?.Curve == null || GearScorer.For(task, model.Category) is not { } scorer)
            return null;
        var best = Setups(info, task, model.Category, now, scorer).Max(g => (double?)scorer.Score(g));
        var rate = best is { } score ? RateAt(Steps(model.Curve, model.LateGame), score) : TypicalRate(model.Curve);
        return rate is { } coins ? new(coins, best != null) : null;
    }

    /// <summary>The rate at the median score; a median merged with a higher percentile of the same rounded score is published as that one.</summary>
    private static double? TypicalRate(GearRateCurve curve)
        => curve.Points.Where(p => p.ScorePercentile >= 50 && p.CoinsPerHour > 0).MinBy(p => p.ScorePercentile)?.CoinsPerHour;

    private static bool IsGathering(string? category) => category is GearModifierTable.MiningGem or GearModifierTable.MiningOre
        or GearModifierTable.Farming or GearModifierTable.Foraging or GearModifierTable.FishingWater or GearModifierTable.FishingLava;

    /// <summary>
    /// The worn and the remembered gear, each with every known armor: worn, last worn or stored in the wardrobe. Gear without
    /// a recently seen tool for the task is left out, and so is armor with fewer pieces that add to the score than the model asks
    /// of its builds: someone only seen in combat armor is no badly geared player. A pet or equipment not seen for a while is
    /// kept: the last one seen is a better guess than none.
    /// </summary>
    private static IEnumerable<ObservedGear> Setups(ExtractedInfo info, string task, string category, DateTime now, GearScorer scorer)
    {
        var worn = new[] { info.CurrentGear, info.MiningGear }.Concat(info.GatheringGear?.Values.ToArray() ?? []).OfType<GearSnapshot>().ToList();
        var armors = worn.DistinctBy(g => g.ArmorAt).Concat(info.GatheringArmorSets?.Values.SelectMany(s => s) ?? [])
            .Where(a => now - a.ArmorAt <= MaxAge).Select(a => Slots(a, true, category, task))
            .Where(a => ArmorPieces(a, (slot, piece) => scorer.PieceContribution(slot, piece) > 0) >= GearPlayerBuild.MinArmorPieces).ToList();
        var tools = worn.Where(g => now - g.ToolAt <= MaxAge).Select(g => (Gear: g, Tool: OptimalTool.Pick(g.ToolCandidates, task))).Where(t => t.Tool != null).ToList();
        // farming: the hoe made for the crop, as in the observations, also when a better one for another crop is known
        if (FarmingCrops.ForTask(task) is { } crop && tools.Any(t => IsMadeFor(crop, t.Tool!)))
            tools.RemoveAll(t => !IsMadeFor(crop, t.Tool!));
        foreach (var (gear, tool) in tools)
        {
            var others = Slots(gear, false, category, task);
            others[GearSnapshot.Tool] = GearNormalizer.Filter(tool!, category, task);
            var pet = gear.Pet == null ? null : GearNormalizer.FilterPet(gear.Pet, category, task);
            if (pet != null)
                pet = new GearPet(pet) { Level = pet.Level / 10 * 10 }; // as the observations store it
            foreach (var armor in armors)
                yield return new ObservedGear { Pet = pet, Slots = new(others.Concat(armor)) };
        }
    }

    private static bool IsMadeFor(FarmingCrops.Crop crop, GearPiece tool) => tool.Tag.StartsWith(crop.ToolTag, StringComparison.Ordinal);

    private static Dictionary<string, GearPiece> Slots(GearSnapshot gear, bool armor, string category, string task)
        => gear.Slots.Where(s => GearSnapshot.ArmorSlots.Contains(s.Key) == armor)
            .ToDictionary(s => s.Key, s => GearNormalizer.Filter(s.Value, category, task));

    /// <summary>
    /// Keeps the worn gear as <see cref="ExtractedInfo.MiningGear"/> or in <see cref="ExtractedInfo.GatheringGear"/> while it is gear
    /// of that kind, so the rates stay the same after changing to other armor (tasks are mostly looked up before starting them).
    /// The latter once per tool group, as few carry the tools of all crops or both rod types at once: a tool no longer carried
    /// (maybe sold) expires on its own, however often the others are used.
    /// </summary>
    public static void Remember(ExtractedInfo info)
    {
        if (info.CurrentGear is not { } gear)
            return;
        foreach (var kind in Stats.Keys.Where(k => IsArmorOf(k, gear)))
        {
            var tools = gear.ToolCandidates.Where(t => HasStat(kind, t)).ToList();
            if (tools.Count == 0)
                continue;
            if (kind == Mining)
                info.MiningGear = WithTools(gear, tools);
            else
                RememberPerTool(info, gear, kind, tools);
        }
    }

    private static void RememberPerTool(ExtractedInfo info, GearSnapshot gear, string kind, List<GearPiece> tools)
    {
        // replaced, not changed: estimates may be reading it
        var known = info.GatheringGear?.Where(g => gear.ToolAt - g.Value.ToolAt <= MaxAge).ToDictionary() ?? new();
        foreach (var group in tools.GroupBy(OptimalTool.Group))
            known[$"{kind}/{group.Key}"] = WithTools(gear, group);
        info.GatheringGear = known;
    }

    private static GearSnapshot WithTools(GearSnapshot gear, IEnumerable<GearPiece> tools)
        => new(gear) { ToolCandidates = tools.ToList(), Bait = new(), Offhand = null };

    /// <summary>
    /// Replaces the sets of an "Armor Sets" page, so armor taken out is forgotten when its page is seen again. A page shows up
    /// to nine sets as columns: helmets in slots 0-8, chestplates in 9-17, leggings in 18-26, boots in 27-35, the worn set included.
    /// </summary>
    public static void RememberSets(StateObject state, ChestView chest, DateTime now)
    {
        var title = ArmorSetsPage.Match(MenuTitleNormalizer.StripColors(chest.Name ?? "").Trim());
        if (!title.Success || chest.Items.Count < SetsPerPage * GearSnapshot.ArmorSlots.Length)
            return;
        var page = int.Parse(title.Groups[1].Value);
        if (!ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.ArmorSetsPrefix + page, now))
            return;
        var sets = Enumerable.Range(0, SetsPerPage).Select(column => ArmorSet(chest.Items, column, now))
            .Where(s => Stats.Keys.Any(k => IsArmorOf(k, s))).ToList();
        state.ExtractedInfo.GatheringArmorSets = new(state.ExtractedInfo.GatheringArmorSets ?? new()) { [page] = sets }; // replaced, not changed: estimates may be reading it
    }

    private static GearSnapshot ArmorSet(IReadOnlyList<Item> items, int column, DateTime now)
    {
        var set = new GearSnapshot { ArmorAt = now };
        for (var row = 0; row < GearSnapshot.ArmorSlots.Length; row++)
            if (GearNormalizer.Normalize(items[row * SetsPerPage + column]) is { } piece)
                set.Slots[GearSnapshot.ArmorSlots[row]] = piece;
        return set;
    }

    private static int ArmorPieces(Dictionary<string, GearPiece> slots, Func<string, GearPiece, bool> counts)
        => GearSnapshot.ArmorSlots.Count(s => slots.TryGetValue(s, out var piece) && counts(s, piece));

    private static bool IsArmorOf(string kind, GearSnapshot gear)
        => ArmorPieces(gear.Slots, (_, piece) => HasStat(kind, piece)) >= GearPlayerBuild.MinArmorPieces;

    private static bool HasStat(string kind, GearPiece piece) => Stats[kind].Any(s => piece.Stats?.GetValueOrDefault(s) > 0);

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
