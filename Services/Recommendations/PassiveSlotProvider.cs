using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Passive income slots: Kat, forge and composter. Busy, due and unknown are read directly from
/// <see cref="ExtractedInfo.KatStatus"/>, <see cref="ExtractedInfo.ForgeItems"/> and <see cref="ExtractedInfo.Composter"/>
/// (the tasks only report them as text with 0 coins per hour); the value of starting a slot comes from the
/// Kat, Forge and Composter tasks. None of these inputs has a timestamp, so they are <see cref="DataStates.Undated"/>.
/// </summary>
public class PassiveSlotProvider : IRecommendationProvider
{
    public const string Kat = "kat", Forge = "forge", Composter = "composter", RiskyPicks = "risky_picks";

    /// <summary>
    /// Not a source of items: when the player enables it (default off), forge and Kat picks that <see cref="PickRisk"/>
    /// calls risky (low margin, thin or volatile market) are suggested too. Registered so it shows up as a default-off
    /// suppressed kind the player can turn on.
    /// </summary>
    internal static readonly RecommendationKindInfo RiskyPicksKind = new()
    {
        Kind = RiskyPicks, DisplayName = "Low-margin or volatile picks", Group = "Trading", DefaultEnabled = false
    };
    /// <summary>How long a slot waits for its task value before it is shown without one.</summary>
    internal static TimeSpan ValueBudget { get; set; } = TimeSpan.FromSeconds(15);

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kat, DisplayName = "Kat pet upgrades", Group = "Pets", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 3 },
        new() { Kind = Forge, DisplayName = "Forge", Group = "Mining", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 2 },
        new() { Kind = Composter, DisplayName = "Composter", Group = "Garden", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 2 },
        RiskyPicksKind,
    ];

    public async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        // hidden kinds are skipped here so they do not start the task parameter build for nothing
        var visible = Kinds.Where(k => !ctx.Preferences.IsKindHidden(k, ctx.Now)).Select(k => k.Kind).ToHashSet();
        var results = await Task.WhenAll(
            visible.Contains(Kat) ? EvaluateKat(ctx, ct) : None(),
            visible.Contains(Forge) ? EvaluateForge(ctx, ct) : None(),
            visible.Contains(Composter) ? EvaluateComposter(ctx, ct) : None());
        return results.SelectMany(r => r).ToList();
    }

    private static Task<List<Recommendation>> None() => Task.FromResult(new List<Recommendation>());

    // ── Kat ──

    private static async Task<List<Recommendation>> EvaluateKat(RecommendationContext ctx, CancellationToken ct)
    {
        var status = ctx.Info?.KatStatus;
        if (status == null)
            return [KatScan(ctx, "Check on Kat", "Talk to Kat at Pet Care in the Hub so the advisor knows whether she is busy.")];
        if (!status.IsKatActive)
            return (await KatStart(ctx, ct)) is { } start ? [start] : [];
        if (status.KatEnd == default)
            return [KatScan(ctx, "Check when Kat is done", $"Talk to Kat to see when your {status.ItemName} is ready.")];
        return [status.KatEnd > ctx.Now ? KatBusy(status) : KatCollect(ctx, status)];
    }

    private static Recommendation KatScan(RecommendationContext ctx, string title, string summary)
        => Scan(ctx, Kat, title, summary, TravelStep.Hub, "Talk to Kat at Pet Care", RecentMenu.Kat);

    /// <summary>The start item; null when its pick is risky (and not enabled) or does not fit half of the purse.</summary>
    private static async Task<Recommendation> KatStart(RecommendationContext ctx, CancellationToken ct)
    {
        var task = await TaskOrNull(ctx, "Kat", ct);
        var item = Slot(Kat, "kat:start", RecommendationTypes.Slot, "Start a Kat pet upgrade", task, TravelStep.Hub.WarpCommand);
        item.Plan = task?.KatPick == null ? null : new SlotPlan { Kat = task.KatPick };
        if (item.Plan != null)
            return Planned(item, ctx);
        return WithSteps(item,
        [
            TravelStep.Step(TravelStep.Hub, ctx, RecentMenu.Kat),
            Step("Buy the pet for the upgrade", task?.BuyCommand ?? BuyClick(task, "/ah"), GuideStepStatus.Todo),
            Step("Give it to Kat at Pet Care", null, GuideStepStatus.Todo),
        ]);
    }

    private static Recommendation KatBusy(KatStatus status)
    {
        var item = Slot(Kat, "kat:busy", RecommendationTypes.Slot, $"Kat is upgrading your {status.ItemName}", null, null);
        item.DueAt = status.KatEnd;
        item.Steps = [Step("Wait for the upgrade to finish", null, GuideStepStatus.Doing)];
        return item;
    }

    private static Recommendation KatCollect(RecommendationContext ctx, KatStatus status)
    {
        var item = Slot(Kat, "kat:collect", RecommendationTypes.Collect, $"Collect your {status.ItemName} from Kat", null, "/warp hub");
        item.DueAt = status.KatEnd;
        return WithSteps(item,
        [
            TravelStep.Step(TravelStep.Hub, ctx, RecentMenu.Kat),
            InPlaceStep("Talk to Kat at Pet Care", RecentMenu.Kat, ctx),
            Step("Pick up the upgraded pet", null, GuideStepStatus.Todo),
        ]);
    }

    // ── Forge ──

    private static async Task<List<Recommendation>> EvaluateForge(RecommendationContext ctx, CancellationToken ct)
    {
        var slots = ctx.Info?.ForgeItems?.Where(s => s != null).ToList();
        if (slots == null || slots.Count == 0)
            return [Scan(ctx, Forge, "Check your Forge", "Open the Forge in the Dwarven Mines so the advisor sees your slots.", TravelStep.Forge, "Open the Forge", RecentMenu.Forge)];
        var finished = slots.Count(s => IsUsed(s) && s.ForgeEnd != default && s.ForgeEnd <= ctx.Now);
        var running = slots.Where(s => IsUsed(s) && s.ForgeEnd > ctx.Now).ToList();
        var free = slots.Count(s => !IsUsed(s));
        var result = new List<Recommendation>();
        if (finished > 0)
            result.Add(ForgeCollect(ctx, finished));
        if (free > 0 && await ForgeFill(ctx, slots.Count - free, slots.Count, ct) is { } fill)
            result.Add(fill);
        if (result.Count == 0 && running.Count > 0)
            result.Add(ForgeBusy(running));
        return result;
    }

    private static bool IsUsed(ForgeItem slot) => !string.IsNullOrEmpty(slot.Tag);

    private static Recommendation ForgeCollect(RecommendationContext ctx, int finished)
    {
        var item = Slot(Forge, "forge:collect", RecommendationTypes.Collect, $"Collect {finished} finished forge item(s)", null, "/warp forge");
        return WithSteps(item,
        [
            TravelStep.Step(TravelStep.Forge, ctx, RecentMenu.Forge),
            InPlaceStep("Open the Forge", RecentMenu.Forge, ctx),
            new GuideStep { Text = "Claim the finished items", Status = GuideStepStatus.Todo, Done = 0, Total = finished },
        ]);
    }

    /// <summary>The fill item; null when picks exist but none is allowed (risky, off by default) or affordable (half of the purse).</summary>
    private static async Task<Recommendation> ForgeFill(RecommendationContext ctx, int used, int total, CancellationToken ct)
    {
        var task = await TaskOrNull(ctx, "Forge", ct);
        var item = Slot(Forge, "forge:fill", RecommendationTypes.Slot, $"Start {total - used} free forge slot(s)", task, "/warp forge");
        item.Plan = task?.ForgePicks?.Count > 0 ? new SlotPlan { Forge = task.ForgePicks } : null;
        if (item.Plan != null)
            return Planned(item, ctx);
        return WithSteps(item,
        [
            TravelStep.Step(TravelStep.Forge, ctx, RecentMenu.Forge),
            InPlaceStep("Open the Forge", RecentMenu.Forge, ctx),
            new GuideStep
            {
                Text = "Start a craft in every free slot", Done = used, Total = total,
                Status = used > 0 ? GuideStepStatus.Doing : GuideStepStatus.Todo
            },
        ]);
    }

    /// <summary>The item with the concrete steps of its plan; null when the plan does not fit the purse or the risk preference.</summary>
    private static Recommendation Planned(Recommendation item, RecommendationContext ctx)
        => PassiveSlotSteps.Apply(item, ctx) ? item : null;

    private static Recommendation ForgeBusy(List<ForgeItem> running)
    {
        var item = Slot(Forge, "forge:busy", RecommendationTypes.Slot, $"All {running.Count} forge slots are busy", null, null);
        item.DueAt = running.Min(s => s.ForgeEnd);
        item.Steps = [Step("Wait for the first craft to finish", null, GuideStepStatus.Doing)];
        return item;
    }

    // ── Composter ──

    /// <summary>
    /// Nothing writes <see cref="ExtractedInfo.Composter"/> yet and <see cref="ComposterTask"/> silently assumes no
    /// upgrades when it is null, so a null composter is a scan, never a value.
    /// </summary>
    private static async Task<List<Recommendation>> EvaluateComposter(RecommendationContext ctx, CancellationToken ct)
    {
        if (ctx.Info?.Composter == null)
            return [Scan(ctx, Composter, "Open your Composter", "Open the Composter in your Garden once so its upgrades and fill level are known.", TravelStep.Garden, "Open the Composter", RecentMenu.Composter)];
        var task = await TaskOrNull(ctx, "Composter", ct);
        var item = Slot(Composter, "composter:fill", RecommendationTypes.Slot, "Keep your Composter filled", task, "/warp garden");
        var tags = task == null ? ClickPurchases.TagsByName(null) : ClickPurchases.TagsByName(await ctx.TaskParams());
        WithSteps(item, ComposterSteps(ctx, task, tags));
        OpenBuyOrders.Apply(item, ctx);
        return [item];
    }

    private static List<GuideStep> ComposterSteps(RecommendationContext ctx, TaskResult task, IReadOnlyDictionary<string, string> tags)
    {
        var steps = new List<GuideStep>
        {
            TravelStep.Step(TravelStep.Garden, ctx, RecentMenu.Composter),
            InPlaceStep("Open the Composter", RecentMenu.Composter, ctx)
        };
        var purchases = BazaarClicks(task).ToList();
        if (purchases.Count == 0)
        {
            steps.Add(Step("Fill it with crop matter and fuel", null, GuideStepStatus.Todo));
            return steps;
        }
        steps.AddRange(purchases.Select(click => FillStep(click, tags)));
        return steps;
    }

    private static GuideStep FillStep(string click, IReadOnlyDictionary<string, string> tags)
    {
        var step = Step($"Fill it with {click["/bz ".Length..]}", click, GuideStepStatus.Todo);
        step.Purchase = ClickPurchases.For(click, tags);
        return step;
    }

    /// <summary>The distinct <c>/bz &lt;item&gt;</c> clicks of a task (its own and its steps'), in order.</summary>
    private static IEnumerable<string> BazaarClicks(TaskResult task)
    {
        if (task == null)
            return [];
        var clicks = new[] { task.OnClick }.Concat((task.Breakdown?.Steps ?? []).Select(s => s.OnClick));
        return clicks.Where(c => c != null && c.StartsWith("/bz ", StringComparison.Ordinal) && c.Length > 4).Distinct();
    }

    // ── shared ──

    /// <summary>The task's own click when it buys something (<c>/bz</c>, <c>/ah</c>, <c>/viewauction</c>), else <paramref name="fallback"/>.</summary>
    private static string BuyClick(TaskResult task, string fallback)
    {
        var click = task?.OnClick;
        var buys = click != null && new[] { "/bz", "/ah", "/viewauction" }.Any(p => click.StartsWith(p, StringComparison.Ordinal));
        return buys ? click : fallback;
    }

    /// <summary>Sets the steps; the click becomes the first not-done step's command, the current click when it has none.</summary>
    private static Recommendation WithSteps(Recommendation item, List<GuideStep> steps)
    {
        item.Steps = steps;
        item.OnClick = TravelStep.NextClick(steps, item.OnClick);
        return item;
    }

    private static Recommendation Scan(RecommendationContext ctx, string kind, string title, string summary, TravelDestination destination,
        string inPlaceStep, DestinationMenu menu)
    {
        var item = new Recommendation
        {
            Kind = kind, Id = $"{kind}:scan", Type = RecommendationTypes.Scan, Title = title, Summary = summary,
            OnClick = destination.WarpCommand, DataState = DataStates.Missing
        };
        return WithSteps(item, [TravelStep.Step(destination, ctx, menu), InPlaceStep(inPlaceStep, menu, ctx)]);
    }

    private static Recommendation Slot(string kind, string id, string type, string title, TaskResult task, string fallbackClick) => new()
    {
        Kind = kind, Id = id, Type = type, Title = title,
        Summary = task == null ? null : MenuTitleNormalizer.StripColors(task.Message),
        OnClick = task?.OnClick ?? fallbackClick,
        TaskName = task == null ? null : task.Name,
        Value = PassiveValue(task),
        DataState = DataStates.Undated
    };

    private static GuideStep Step(string text, string onClick, string status) => new() { Text = text, OnClick = onClick, Status = status };

    /// <summary>"Open the Forge": done once the menu was seen within <see cref="TravelStep.FreshnessWindow"/>.</summary>
    private static GuideStep InPlaceStep(string text, DestinationMenu menu, RecommendationContext ctx)
        => Step(text, null, RecentMenu.SeenRecently(menu, ctx) ? GuideStepStatus.Done : GuideStepStatus.Todo);

    /// <summary>Coins per wall-clock hour of the slot; null (unknown) when the task has no positive rate.</summary>
    internal static ValueEstimate PassiveValue(TaskResult task)
    {
        if (task == null || task.ProfitPerHour <= 0)
            return null;
        return new ValueEstimate
        {
            CoinsPerHour = task.ProfitPerHour, RateBasis = "wall_hour", Confidence = "medium", Basis = "formula",
            OneOffProfit = task.KatPick?.Profit > 0 ? task.KatPick.Profit : null,
            RunsAloneMinutes = task.KatPick?.Hours > 0 ? task.KatPick.Hours * 60 : null
        };
    }

    /// <summary>The task result, or null in the focus scope, after <see cref="ValueBudget"/>, or when the task source fails.</summary>
    private static async Task<TaskResult> TaskOrNull(RecommendationContext ctx, string name, CancellationToken ct)
    {
        if (!ctx.HasTasks)
            return null;
        try
        {
            return await ctx.Task(name).WaitAsync(ValueBudget, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }
}
