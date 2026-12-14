using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// <c>upgrade_stat</c>: gear setups and the mining speed breakpoint valued with the task's stat model
/// (<see cref="GearSetupInvestmentSource"/>), for the player's current and best active task. Needs the task list (the personal
/// rate comes from the task estimates), so it runs only in the full plan build and is cached with the plan. When the stats of
/// such a task are unknown it asks for one "Stats &amp; Equipment" read (scan) instead of guessing.
/// </summary>
public class StatUpgradeProvider(GearSetupInvestmentSource source) : IRecommendationProvider
{
    public const string Kind = "upgrade_stat";
    public const string StatsCommand = "/stats";

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Gear upgrades", Group = "Upgrades", NeedsTaskList = true },
    ];

    public async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        if (!ctx.HasTasks)
            return [];
        var result = await source.Evaluate(ctx, ct);
        var items = InvestmentRecommendations.From(result.Options, Kind, ctx, PrepSteps.BazaarTags(await ctx.TaskParams()));
        if (result.MissingStats.Count > 0)
            items.Add(Scan(result.MissingStats[0], ctx));
        if (result.BagScanTask is { } task)
            items.Add(BagScan(task, ctx));
        return items;
    }

    // https://hypixelskyblock.minecraft.wiki/w/Commands#Cookie_Buff_Commands
    private static Recommendation BagScan(string task, RecommendationContext ctx)
    {
        var command = PassiveSlotSteps.CookieActive(ctx) ? "/accessorybag" : "/sbmenu";
        return new Recommendation
        {
            Kind = Kind,
            Id = $"{Kind}:scan_bag",
            Type = RecommendationTypes.Scan,
            Title = "Open your Accessory Bag",
            Summary = $"Check which accessories you already own before buying upgrades for {task}.",
            TaskName = task,
            OnClick = command,
            Steps = [new GuideStep { Text = "Open Your Bags → Accessory Bag and let every page load", OnClick = command, Status = GuideStepStatus.Todo }],
            DataState = DataStates.Missing
        };
    }

    /// <summary>"Open /stats": the menu refreshes the base stats and the worn gear the model needs.</summary>
    private static Recommendation Scan(MissingStats missing, RecommendationContext ctx)
    {
        var seenAt = ctx.Info?.BaseStats?.At;
        return new Recommendation
        {
            Kind = Kind,
            Id = $"{Kind}:scan",
            Type = RecommendationTypes.Scan,
            Title = "Open your stats for upgrade advice",
            Summary = $"Open Stats & Equipment ({StatsCommand}) so the advisor knows your {string.Join(" and ", missing.Stats)} for {missing.TaskName} and can value upgrades.",
            OnClick = StatsCommand,
            TaskName = missing.TaskName,
            Steps = [new GuideStep { Text = $"Open {StatsCommand}", OnClick = StatsCommand, Status = GuideStepStatus.Todo }],
            DataState = seenAt is { } at && at != default && !CurrentStatResolver.IsUsable(ctx, at, CurrentStatResolver.BaseMaxAge)
                ? DataStates.Stale : DataStates.Missing,
            DataSeenAt = seenAt is { } s && s != default ? s : null
        };
    }
}

/// <summary>
/// <c>upgrade_modifier</c>: enchants, parts, applied items and swaps valued with the measured within-player effects
/// (<see cref="ModifierInvestmentSource"/>), for the player's current and best active task. Needs the task list for the
/// personal rate; runs only in the full plan build and is cached with the plan.
/// </summary>
public class ModifierUpgradeProvider(ModifierInvestmentSource source) : IRecommendationProvider
{
    public const string Kind = "upgrade_modifier";

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Enchants and modifiers", Group = "Upgrades", NeedsTaskList = true },
    ];

    public async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        if (!ctx.HasTasks)
            return [];
        var options = await source.Find(ctx, ct);
        return InvestmentRecommendations.From(options, Kind, ctx, PrepSteps.BazaarTags(await ctx.TaskParams()));
    }
}
