using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// One extra line of a task's profit breakdown that explains where part of the coins/hour comes from or goes
/// (pest loot on a crop, mineshaft keys, an Ender Dragon fight's loss). Informative only: the rate is not changed by it.
/// </summary>
public class TaskBreakdownLine
{
    /// <summary>Stable key: "pests", "keys", "fight", "run_hour", "per_run", "profitable_chests" (see <see cref="DungeonRunLines"/>).</summary>
    public string Key { get; set; }
    /// <summary>Short display label, e.g. "From pests".</summary>
    public string Label { get; set; }
    /// <summary>
    /// Coins per hour the line stands for (negative for a cost), already part of the task's rate; for a what-if line
    /// ("profitable_chests") the rate it estimates instead, which is not part of the task's rate.
    /// </summary>
    public double CoinsPerHour { get; set; }
    /// <summary>Tags behind the line, most valuable first; empty when it is not about items.</summary>
    public List<string> Items { get; set; } = [];
    /// <summary>True when the line depends on the current mayor's perks.</summary>
    public bool MayorDependent { get; set; }
    /// <summary>For a <see cref="MayorDependent"/> line whether the perk is active now, null when the mayor is unknown.</summary>
    public bool? MayorPerkActive { get; set; }
    /// <summary>The sentence shown in the task details.</summary>
    public string Note { get; set; }
    /// <summary>True when the line explains a negative rate (the Ender Dragon loss), so an estimate carrying it is shown instead of the formula.</summary>
    public bool ExplainsLoss { get; set; }
}

/// <summary>Builds the <see cref="TaskBreakdownLine"/>s of a task from its published estimate (drops and cost rows).</summary>
public static class BreakdownLines
{
    private const string PestMayorPerk = "Pest Eradicator";
    private static readonly string[] KeyTags = ["UMBER_KEY", "TUNGSTEN_KEY", "SKELETON_KEY"];
    /// <summary>Dragon fights an hour the Ender Dragon formula assumes (see EnderDragonTask.FormulaCosts).</summary>
    internal const double DragonFightsPerHour = 6;

    private static string Price(double coins) => SimpleTaskFormatProvider.FormatPriceShort(coins);

    private static IEnumerable<TaskDropRate> Positive(TaskEstimate estimate)
        => (estimate.Drops ?? []).Where(d => d.RatePerHour > 0 && d.ContributionPerHour > 0 && !PseudoItems.IsPseudo(d.ItemTag));

    private static IEnumerable<TaskDropRate> Costs(TaskEstimate estimate)
        => (estimate.Drops ?? []).Where(d => d.RatePerHour < 0 && !PseudoItems.IsPseudo(d.ItemTag));

    /// <summary>
    /// Value of pest loot per hour on a crop task, labelled mayor dependent: pest drops, pest shards and the crop forms of
    /// other crops than <paramref name="ownCropForms"/> (each pest drops its own crop, see <see cref="PestEvidence.CropDrops"/>).
    /// </summary>
    public static TaskBreakdownLine Pests(TaskEstimate estimate, MayorSnapshot mayor, IReadOnlySet<string> ownCropForms = null)
    {
        var pestDrops = Positive(estimate)
            .Where(d => IsPestLoot(d.ItemTag, ownCropForms))
            .OrderByDescending(d => d.ContributionPerHour).ToList();
        var perHour = pestDrops.Sum(d => d.ContributionPerHour);
        if (perHour <= 0)
            return null;
        bool? active = mayor == null ? null : mayor.HasPerk(PestMayorPerk);
        var share = estimate.CoinsPerHour > 0 ? $", {Math.Min(100, Math.Round(perHour / estimate.CoinsPerHour * 100)):0}% of the rate" : "";
        var mayorNote = active switch
        {
            true => $"mayor dependent: {PestMayorPerk} is active now",
            false => $"mayor dependent: {PestMayorPerk} (Finnegan) is not active now, the pest rate can differ",
            _ => $"mayor dependent: {PestMayorPerk} (Finnegan) changes the pest rate, current mayor unknown"
        };
        return new TaskBreakdownLine
        {
            Key = "pests", Label = "From pests", CoinsPerHour = perHour, Items = pestDrops.Select(d => d.ItemTag).ToList(),
            MayorDependent = true, MayorPerkActive = active,
            Note = $"From pests: +{Price(perHour)}/h{share} ({mayorNote})"
        };
    }

    private static bool IsPestLoot(string tag, IReadOnlySet<string> ownCropForms)
        => PestEvidence.Items.Contains(tag) || PestEvidence.Shards.Contains(tag)
            || (ownCropForms != null && PestEvidence.IsOtherCropDrop(tag, ownCropForms));

    /// <summary>
    /// Key cost per hour of a Glacite Mineshaft. The loot of keyed corpses is not separated: the aggregate has no corpse type
    /// per drop, so attributing it would be a guess; it stays inside the rate and only the key cost is shown.
    /// </summary>
    public static TaskBreakdownLine MineshaftKeys(TaskEstimate estimate)
    {
        var keys = Costs(estimate).Where(d => KeyTags.Contains(d.ItemTag)).OrderBy(d => d.ContributionPerHour).ToList();
        var perHour = keys.Sum(d => d.ContributionPerHour);
        if (keys.Count == 0 || perHour >= 0)
            return null;
        var detail = string.Join(", ", keys.Select(d => $"{ItemName(d.ItemTag)} x{-d.RatePerHour:0.##}/h"));
        return new TaskBreakdownLine
        {
            Key = "keys", Label = "Corpse keys", CoinsPerHour = perHour, Items = keys.Select(d => d.ItemTag).ToList(),
            Note = $"Keyed corpses: -{Price(-perHour)}/h in keys ({detail}); their loot is part of the rate, not shown separately"
        };
    }

    /// <summary>
    /// What one Ender Dragon fight costs on average when the rate is negative: own eyes against the loot, per fight. A rare drop
    /// has to be worth more than the loss to turn a fight positive; no drop chance is invented for it.
    /// </summary>
    public static TaskBreakdownLine DragonFight(TaskEstimate estimate)
    {
        if (estimate.CoinsPerHour >= 0)
            return null;
        var eyes = Costs(estimate).Where(d => d.ItemTag == CollectionListener.SummoningEyeTag).ToList();
        var eyeCost = -eyes.Sum(d => d.ContributionPerHour);
        var loot = Positive(estimate).Where(d => d.ItemTag != CollectionListener.SummoningEyeTag).Sum(d => d.ContributionPerHour);
        var lossPerFight = -estimate.CoinsPerHour / DragonFightsPerHour;
        var eyesPerFight = -eyes.Sum(d => d.RatePerHour) / DragonFightsPerHour;
        return new TaskBreakdownLine
        {
            Key = "fight", Label = "Per fight", ExplainsLoss = true, CoinsPerHour = estimate.CoinsPerHour, Items = [CollectionListener.SummoningEyeTag],
            Note = $"Loses about {Price(lossPerFight)} per fight at current prices ({eyesPerFight:0.#} own eyes {Price(eyeCost / DragonFightsPerHour)}"
                + $" against {Price(loot / DragonFightsPerHour)} of loot) unless a rare drop worth more than that comes with it. Tracked eyes can be too low (eyes placed between uploads are missed), so the real loss may be larger"
        };
    }

    /// <summary>The Kuudra rate is per hour of runs: the time between runs (queueing, claiming) is not counted.</summary>
    public static TaskBreakdownLine PerRunHour(TaskEstimate estimate)
        => new()
        {
            Key = "run_hour", Label = "Per run-hour", CoinsPerHour = estimate.CoinsPerHour,
            Note = "Rate is per run-hour (time between runs is not counted)"
        };

    private static string ItemName(string tag)
        => string.Join(' ', tag.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
}
