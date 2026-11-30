using Coflnet.Sky.Commands.MC;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Base class for limited tasks that can only be done once per day or every few hours.
/// Tracks cooldown via player state and marks as inaccessible when on cooldown.
/// </summary>
public abstract class LimitedTask : MethodTask
{
    protected override TaskType TaskType => TaskType.Limited;

    /// <summary>
    /// How often the task can be repeated (e.g. 24h for daily, 8h for Rift)
    /// </summary>
    protected abstract TimeSpan Cooldown { get; }

    /// <summary>
    /// Maximum number of times this can be done per cooldown period (default 1)
    /// </summary>
    protected virtual int MaxUsesPerCooldown => 1;

    /// <summary>
    /// Detection items that indicate the task was recently completed
    /// (present in recent periods means it was done)
    /// </summary>
    protected virtual HashSet<string> CompletionDetectionItems => DetectionItems;

    protected override string CheckAccessibility(TaskParams parameters)
    {
        var nextAvailable = GetNextAvailableAt(parameters);
        if (nextAvailable.HasValue)
        {
            return $"Already done recently. Next available {FormatTimeUntil(nextAvailable.Value, parameters.TestTime)}.";
        }

        return base.CheckAccessibility(parameters);
    }

    protected override DateTime? GetNextAvailableAt(TaskParams parameters)
    {
        var recentPeriods = FindMatchingPeriods(parameters)
            .Where(p => p.EndTime > parameters.TestTime.Add(-Cooldown))
            .OrderByDescending(p => p.EndTime)
            .ToList();

        if (recentPeriods.Count < MaxUsesPerCooldown)
            return null;

        var relevantPeriod = recentPeriods.Take(MaxUsesPerCooldown).MinBy(p => p.EndTime);
        return relevantPeriod?.EndTime.Add(Cooldown);
    }

    private static string FormatTimeUntil(DateTime target, DateTime now)
    {
        var diff = target - now;
        if (diff.TotalMinutes < 1) return "now";
        if (diff.TotalHours < 1) return $"in {diff.Minutes}m";
        if (diff.TotalDays < 1) return $"in {diff.Hours}h {diff.Minutes}m";
        return $"in {diff.Days}d {diff.Hours}h";
    }
}

// ── Daily Crimson Quests ──
public class DailyCrimsonQuestsTask : LimitedTask
{
    protected override string MethodName => "Daily Crimson Quests";
    protected override TimeSpan Cooldown => TimeSpan.FromHours(24);
    // A reward period does not prove that all daily quests/charges/stock were consumed.
    protected override DateTime? GetNextAvailableAt(TaskParams parameters) => null;
    // Rewards are claimed at the faction town board, not at the miniboss or fishing spot.
    protected override HashSet<string> Locations => ["Scarleton", "Dragontail", "Scarleton Town Square", "Dragontail Town Square"];
    protected override string Where => "Scarleton";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Faction_Quests";
    // CRIMSON_QUEST_REWARD is not a real item; Lumino Fiber is one of the real faction-quest rewards.
    protected override HashSet<string> DetectionItems => ["LUMINO_FIBER"];
    protected override List<MethodDrop> FormulaDrops => [new("LUMINO_FIBER", 0.2)];
    protected override string Category => "Daily";
    protected override string HowTo => "Read your faction town board in the Community Center of Scarleton or Dragontail. " +
        "Complete up to five faction quests each day, then claim their rewards at the board. Rewards include reputation, Bits and items; only some rewards include Lumino Fiber, so tracking is partial.";
    protected override List<RequiredItem> RequiredItems => [
        new() { ItemTag = "ASPECT_OF_THE_DRAGON", Reason = "Combat weapon for quest mobs" }
    ];
    protected override List<DropEffect> Effects => [
        new() { Name = "Combat Level", Description = "Higher combat makes quests faster", EstimatedMultiplier = 1.2 }
    ];
}

// ── Experimentation Table ──
public class ExperimentationTableTask : LimitedTask
{
    protected override string MethodName => "Experimentation Table";
    protected override TimeSpan Cooldown => TimeSpan.FromHours(24);
    // A reward period does not prove that all daily quests/charges/stock were consumed.
    protected override DateTime? GetNextAvailableAt(TaskParams parameters) => null;
    protected override HashSet<string> Locations => ["Your Island"];
    protected override string Where => "Private Island";
    protected override string WarpCommand => "/is";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Experimentation_Table";
    protected override List<TaskRequirement> Requirements => [TaskRequirement.Skill("enchanting", 10)];
    protected override HashSet<string> DetectionItems => ["GRAND_EXP_BOTTLE", "TITANIC_EXP_BOTTLE", "COLOSSAL_EXP_BOTTLE", "EXPERIMENT_THE_FISH", "METAPHYSICAL_SERUM"];
    protected override List<MethodDrop> FormulaDrops => [new("GRAND_EXP_BOTTLE", 3), new("TITANIC_EXP_BOTTLE", 1)];
    // the tier VI Superpairs books (audit 2026-11-27: 32-39 players each); single tier VII books were bought, not won
    protected override HashSet<string> RareDrops =>
        ["ENCHANTMENT_GROWTH_6", "ENCHANTMENT_PROTECTION_6", "ENCHANTMENT_SHARPNESS_6", "ENCHANTMENT_POWER_6"];
    protected override string Category => "Daily";
    protected override string HowTo => "Place an Experimentation Table on your Private Island (recipe unlocked at Enchanting X). " +
        "Complete the available add-on experiments for extra clicks, then spend experience levels to start Superpairs. " +
        "Higher tiers unlock better rewards, up to Metaphysical at Enchanting L. One free charge recovers every 24 hours, up to three stored. " +
        "Extra charges cost Bits and experience levels. Bottle and unique item rewards are tracked; book-only rewards may be missed.";
    protected override List<RequiredItem> RequiredItems =>
        [new() { ItemTag = "EXPERIMENTATION_TABLE", Reason = "Place it on your Private Island to start Superpairs" }];
}

// ── Rift Access (3x per day) ──
public class RiftAccessTask : LimitedTask
{
    protected override string MethodName => "Rift Access";
    protected override TimeSpan Cooldown => TimeSpan.FromHours(8);
    protected override int MaxUsesPerCooldown => 1; // effectively 3 per day with 8h cooldown
    protected override HashSet<string> Locations => ["The Rift", "Wyld Woods", "Dreadfarm", "West Village", "Shifted Tavern"];
    protected override HashSet<string> DetectionItems => ["RIFT_PRISM", "MOTES"];
    protected override List<MethodDrop> FormulaDrops => [new("MOTES", 5000)];
    protected override string Category => "Daily";
    protected override string HowTo => "Enter the Rift using a Rift Prism (can be done 3 times per day). " +
        "Farm motes from mobs, complete timecharms, and collect Rift-exclusive items. Motes are the primary currency.";
    protected override List<RequiredItem> RequiredItems => [
        new() { ItemTag = "RIFT_PRISM", Reason = "Required to enter the Rift dimension" }
    ];
    protected override List<DropEffect> Effects => [
        new() { Name = "Soulflow", Description = "Powers special abilities in the Rift", EstimatedMultiplier = 1.1 },
        new() { Name = "Motes collection", Description = "Autopickup motes with higher collection", EstimatedMultiplier = 1.3 }
    ];
}

// ── Viper Shard NPC Flip ──
public class ViperShardNpcFlipTask : LimitedTask
{
    protected override string MethodName => "Viper Shard NPC Flip";
    protected override TimeSpan Cooldown => TimeSpan.FromHours(24);
    // A reward period does not prove that all daily quests/charges/stock were consumed.
    protected override DateTime? GetNextAvailableAt(TaskParams parameters) => null;
    protected override HashSet<string> Locations => ["North Reaches"];
    protected override HashSet<string> DetectionItems => ["SHARD_VIPER"];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Kiara";
    // Execute prices the flip itself; this seed is what the public estimate (TaskEstimator.FormulaRate) sees: 10 shards per
    // ~3 minute run, each charged Kiara's 100k by ScaledFormulaCost below. Without it the estimate was 0 at any price.
    protected override List<MethodDrop> FormulaDrops => [new("SHARD_VIPER", ShardsPerRun * 60 / MinutesPerRun)];
    private const int ShardsPerRun = 10;
    private const double MinutesPerRun = 3;
    private const double KiaraPrice = 100_000;

    /// <summary>
    /// Nobody flips at a loss: like Execute (0 and inaccessible), the formula has no drops while the shard sells for Kiara's
    /// price or less, or has no price, so the estimate is 0 instead of negative.
    /// </summary>
    public override List<MethodDrop> FormulaDropsAt(IReadOnlyDictionary<string, double> prices)
        => prices != null && prices.GetValueOrDefault("SHARD_VIPER") > KiaraPrice ? FormulaDrops : [];
    protected override string Category => "Daily";
    protected override double ActionsPerHour => 20; // ~3 minutes per run = 20 runs/hour
    // This task's acquired shards are bought from Kiara for a fixed coin price, not a market-priced ingredient.
    // Unpriced shards add no revenue, so they are not charged either (a lone cost made a thin task -20M/h).
    public override double ScaledFormulaCost(Dictionary<string, double> itemCounts, double hours, Func<string, double> priceOf)
        => FormulaCostLines(itemCounts, hours, priceOf).Sum(l => l.Value);

    /// <summary>The shards bought from Kiara, priced at her fixed price.</summary>
    internal override List<CostLine> FormulaCostLines(Dictionary<string, double> itemCounts, double hours, Func<string, double> priceOf)
    {
        if (hours <= 0 || priceOf("SHARD_VIPER") <= 0)
            return [];
        var shards = Math.Max(0, itemCounts?.GetValueOrDefault("SHARD_VIPER") ?? 0);
        return [new CostLine("SHARD_VIPER", shards, shards * KiaraPrice)];
    }
    protected override string HowTo => "Buy up to 10 Viper Shards per day from Kiara at North Reaches for 100k coins each (1M total), " +
        "then sell them on the Bazaar if the current sale price covers the cost and tax. Kiara's Abiphone contact increases stock to 11; this estimate uses 10. Allow about 3 minutes.";

    public override Task<TaskResult> Execute(TaskParams parameters)
    {
        var prices = parameters.GetPrices();
        var viperPrice = parameters.BazaarPrices?.FirstOrDefault(p => p.ProductId == "SHARD_VIPER")?.SellPrice
            ?? prices.GetValueOrDefault("SHARD_VIPER", 0);
        var npcBuyPrice = (float)KiaraPrice;
        var quantity = ShardsPerRun;

        if (viperPrice <= npcBuyPrice)
            return Task.FromResult(new TaskResult
            {
                ProfitPerHour = 0,
                Type = TaskType.Limited,
                IsAccessible = false,
                InaccessibleReason = "Viper Shard bazaar price is below NPC buy price (100k).",
                Message = "Viper Shard NPC Flip - not profitable right now.",
                Name = MethodName
            });

        var profitPerRun = (viperPrice - npcBuyPrice) * quantity;
        var minutesPerRun = MinutesPerRun;
        var profitPerHour = profitPerRun / minutesPerRun * 60;

        var accessibilityIssue = CheckAccessibility(parameters);
        var fmt = parameters.Formatter;

        var result = new TaskResult
        {
            ProfitPerHour = (int)profitPerHour,
            Type = TaskType.Limited,
            Message = $"Buy 10 Viper Shards from Kiara, sell on bazaar for {McColorCodes.AQUA}{fmt.FormatPrice(profitPerRun)} {McColorCodes.GRAY}profit before Bazaar tax",
            Details = $"NPC buy price: {McColorCodes.YELLOW}{fmt.FormatPrice(npcBuyPrice)} {McColorCodes.GRAY}x10 = {fmt.FormatPrice(npcBuyPrice * quantity)}\n"
                + $"Bazaar sell price: {McColorCodes.AQUA}{fmt.FormatPrice(viperPrice)} {McColorCodes.GRAY}x10 = {fmt.FormatPrice(viperPrice * quantity)}\n"
                + $"Profit: {McColorCodes.GREEN}{fmt.FormatPrice(profitPerRun)}\n"
                + $"Time: ~3 minutes\n"
                + $"Effective rate: {McColorCodes.AQUA}{fmt.FormatPrice(profitPerHour)}/h\n"
                + $"{McColorCodes.GOLD}Requirements: 1M coins to buy shards",
            Name = MethodName,
            OnClick = "/warp reaches",
            Breakdown = new MethodBreakdown
            {
                HowTo = HowTo,
                RequiredItems = [new RequiredItem { ItemTag = "SHARD_VIPER", Name = "Viper Shard", Reason = "Buy from Kiara at North Reaches (100k each)" }],
                Drops = [new DropInfo
                {
                    ItemTag = "SHARD_VIPER",
                    Name = "Viper Shard (sell)",
                    RatePerHour = quantity / (minutesPerRun / 60),
                    PriceEach = viperPrice - npcBuyPrice,
                    ContributionPerHour = profitPerHour
                }],
                ActionsPerHour = 60 / minutesPerRun,
                ActionUnit = "runs",
                Category = "Daily",
                Source = "formula",
                Type = TaskType.Limited
            }
        };

        if (accessibilityIssue != null)
        {
            result.IsAccessible = false;
            result.InaccessibleReason = accessibilityIssue;
            result.NextAvailableAt = GetNextAvailableAt(parameters);
        }
        return Task.FromResult(result);
    }
}
