using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Tasks;
using Microsoft.Extensions.Configuration;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Compares a progression-locked task with the best active task the player can already do.</summary>
public sealed class UnlockInvestmentSource(IConfiguration? config) : IInvestmentSource
{
    public async Task<IReadOnlyList<InvestmentOption>> Find(RecommendationContext ctx, CancellationToken ct)
    {
        if (!ctx.HasTasks)
            return [];
        var tasks = await ctx.AllTasks();
        var best = tasks.Where(ActiveTaskProvider.IsCandidate)
            .Where(t => t.Breakdown?.GearOwned != false)
            .MaxBy(t => t.ProfitPerHour);
        if (best == null)
            return [];
        var options = new List<InvestmentOption>();
        foreach (var task in tasks)
        {
            ct.ThrowIfCancellationRequested();
            if (task.Type != TaskType.Active || task.MostlyPassive || task.IsAccessible || task.BlockedBeforeRequirements
                || task.Breakdown?.RequirementsMet != false || task.ProfitPerHour <= best.ProfitPerHour)
                continue;
            if (ForTask(task, best) is { } option)
                options.Add(option);
        }
        return options;
    }

    private InvestmentOption? ForTask(TaskResult task, TaskResult best)
    {
        var breakdown = task.Breakdown;
        var gear = breakdown.RequiredItems ?? [];
        // MissingItemsCost can be a partial sum when some ownership or prices are unknown.
        if (gear.Any(i => i.Owned == null || i.Owned == false && (i.EstimatedPrice <= 0 || i.Source != null && i.Source.ShopPrice != i.EstimatedPrice)))
            return null;
        var cost = gear.Count == 0 ? 0 : breakdown.MissingItemsCost;
        if (cost == null)
            return null;
        double hours = 0;
        var steps = new List<GuideStep>();
        foreach (var requirement in breakdown.Requirements ?? [])
        {
            if (!requirement.Hard || requirement.Met == true)
                continue;
            var rate = UnitsPerHour(requirement);
            if (requirement.Met == null || rate == null || requirement.Deficit is not > 0)
                return null;
            hours += requirement.Deficit.Value / rate.Value;
            steps.Add(new GuideStep
            {
                Text = FormattableString.Invariant($"Reach {requirement.Label} ({requirement.Deficit:N0} {requirement.DeficitUnit} left at an estimated {rate:N0}/h)"),
                Status = GuideStepStatus.Todo
            });
        }
        if (steps.Count == 0 || !double.IsFinite(hours * best.ProfitPerHour))
            return null;
        return new InvestmentOption
        {
            Id = InvestmentIds.Bounded(UnlockInvestmentProvider.Kind + ":", task.Name),
            TaskName = task.Name, Title = $"Unlock {task.Name}",
            Summary = $"About {InvestmentRecommendations.Hours(hours)} of preparation, valued at {PassiveBudget.Coins(best.ProfitPerHour)}/h from {best.Name}.",
            Cost = cost, Items = gear.Where(i => i.Owned == false).ToList(),
            HoursToAcquire = hours, OpportunityCost = hours * best.ProfitPerHour, UnlockSteps = steps,
            DeltaCoinsPerHour = task.ProfitPerHour - best.ProfitPerHour,
            Basis = "unlock_estimate", Confidence = "low"
        };
    }

    private double? UnitsPerHour(TaskRequirement requirement)
    {
        var unit = requirement.Kind switch
        {
            RequirementKinds.GardenLevel => "garden xp",
            RequirementKinds.SkillLevel => "skill xp",
            RequirementKinds.CollectionTier => "items",
            _ => null
        };
        if (unit == null || requirement.DeficitUnit != unit)
            return null;
        var key = requirement.Key == null ? requirement.Kind : $"{requirement.Kind}:{requirement.Key}";
        var value = config?[$"Advisor:UnlockRates:{key}"];
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var rate)
            && double.IsFinite(rate) && rate > 0 ? rate : null;
    }
}

public sealed class UnlockInvestmentProvider(UnlockInvestmentSource source) : IRecommendationProvider
{
    public const string Kind = "task_unlock";
    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
        [new() { Kind = Kind, DisplayName = "Task unlocks", Group = "Upgrades", NeedsTaskList = true }];

    public async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        if (!ctx.HasTasks)
            return [];
        var options = await source.Find(ctx, ct);
        return InvestmentRecommendations.From(options, Kind, ctx, PrepSteps.BazaarTags(await ctx.TaskParams()));
    }
}
