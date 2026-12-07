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
/// Kat, Forge and Composter tasks. Kat has no timestamp, so its items are <see cref="DataStates.Undated"/>; the forge menu
/// reading (<see cref="ExtractedInfo.ForgeSlots"/>) and the composter (<c>ComposterListener</c>, see
/// <c>PassiveSlotProvider.Composter.cs</c>) carry a time, the older untimed forge field is undated.
/// </summary>
public partial class PassiveSlotProvider : IRecommendationProvider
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
            return [KatScan(ctx, "Check when Kat is done", $"Talk to Kat to see when your {PetName(status)} is ready.")];
        return [status.KatEnd > ctx.Now ? KatBusy(status) : KatCollect(ctx, status)];
    }

    /// <summary>The pet's name, "pet" when Kat's timer was read without it.</summary>
    private static string PetName(KatStatus status) => string.IsNullOrEmpty(status.ItemName) ? "pet" : status.ItemName;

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
        var item = Slot(Kat, "kat:busy", RecommendationTypes.Slot, $"Kat is upgrading your {PetName(status)}", null, null);
        item.DueAt = status.KatEnd;
        item.Steps = [Step("Wait for the upgrade to finish", null, GuideStepStatus.Doing)];
        return item;
    }

    private static Recommendation KatCollect(RecommendationContext ctx, KatStatus status)
    {
        var item = Slot(Kat, "kat:collect", RecommendationTypes.Collect, $"Collect your {PetName(status)} from Kat", null, "/warp hub");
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
        var view = ForgeSlotsView.Of(ctx.Info);
        if (view == null)
            return [ForgeScan(ctx)];
        if (view.Slots.Count == 0)
            return []; // the menu showed no usable slot: the Forge is not unlocked yet
        var slots = view.Slots;
        var finished = slots.Where(s => IsUsed(s) && s.ForgeEnd != default && s.ForgeEnd <= ctx.Now).ToList();
        var running = slots.Where(s => IsUsed(s) && s.ForgeEnd > ctx.Now).ToList();
        var result = new List<Recommendation>();
        if (finished.Count > 0)
            result.Add(ForgeCollect(ctx, finished, running));
        if (view.Free > 0 && await ForgeFill(ctx, slots.Count - view.Free, slots.Count, ct) is { } fill)
            result.Add(fill);
        if (result.Count == 0 && running.Count > 0)
            result.Add(ForgeBusy(running, view.Free));
        return Stamped(ctx, result, view, running);
    }

    private static Recommendation ForgeScan(RecommendationContext ctx)
        => Scan(ctx, Forge, "Check your Forge", "Open the Forge in the Dwarven Mines so the advisor sees your slots.", TravelStep.Forge, "Open the Forge", RecentMenu.Forge);

    /// <summary>
    /// A reading from the forge menu dates the items (stale before the login, still shown: the end times are absolute); and
    /// while crafts still run the plan is evaluated again when the first one ends (<see cref="Recommendation.RefreshAt"/>),
    /// also when something else (fill) is shown meanwhile.
    /// </summary>
    private static List<Recommendation> Stamped(RecommendationContext ctx, List<Recommendation> items, ForgeSlotsView view, List<ForgeItem> running)
    {
        var nextEnd = running.Count == 0 ? (DateTime?)null : running.Min(s => s.ForgeEnd);
        foreach (var item in items)
        {
            if (view.SeenAt is { } seen)
            {
                item.DataState = ctx.DataStateOf(seen);
                item.DataSeenAt = seen;
            }
            if (nextEnd != null && (item.DueAt == null || item.DueAt < nextEnd))
                item.RefreshAt = nextEnd;
        }
        return items;
    }

    private static bool IsUsed(ForgeItem slot) => ForgeSlotsView.IsUsed(slot);

    /// <summary>One collect for every finished slot; due since the first one finished, and says how many others still run (no countdown: the text is part of the focus hash).</summary>
    private static Recommendation ForgeCollect(RecommendationContext ctx, List<ForgeItem> finished, List<ForgeItem> running)
    {
        var item = Slot(Forge, "forge:collect", RecommendationTypes.Collect, $"Collect {finished.Count} finished forge item(s)", null, "/warp forge");
        item.DueAt = finished.Min(s => s.ForgeEnd);
        if (running.Count > 0)
            item.Summary = $"{running.Count} more still running.";
        return WithSteps(item,
        [
            TravelStep.Step(TravelStep.Forge, ctx, RecentMenu.Forge),
            InPlaceStep("Open the Forge", RecentMenu.Forge, ctx),
            new GuideStep { Text = "Claim the finished items", Status = GuideStepStatus.Todo, Done = 0, Total = finished.Count },
        ]);
    }

    /// <summary>The fill item; null when picks exist but none is allowed (risky, off by default) or affordable (half of the purse).</summary>
    private static async Task<Recommendation> ForgeFill(RecommendationContext ctx, int used, int total, CancellationToken ct)
    {
        var task = await TaskOrNull(ctx, "Forge", ct);
        var item = Slot(Forge, "forge:fill", RecommendationTypes.Slot, $"Start {total - used} free forge slot(s)", task, "/warp forge");
        var picks = PassiveSlotSteps.AllowedByHotm(task?.ForgePicks, ctx);
        item.Plan = picks?.Count > 0 ? new SlotPlan { Forge = picks } : null;
        item.Requirements = PassiveSlotSteps.HotmRequirements(picks, ctx);
        if (task?.ForgePicks?.Count > 0 && picks.Count == 0)
            return null; // every pick needs a higher Heart of the Mountain tier than the player has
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

    /// <summary>Waiting for the first craft; says so when free slots are left that nothing is worth starting in.</summary>
    private static Recommendation ForgeBusy(List<ForgeItem> running, int free)
    {
        var title = free > 0
            ? $"{running.Count} forge slot(s) busy, {free} free with no forge pick worth starting"
            : $"All {running.Count} forge slots are busy";
        var item = Slot(Forge, "forge:busy", RecommendationTypes.Slot, title, null, null);
        item.DueAt = running.Min(s => s.ForgeEnd);
        item.Steps = [Step("Wait for the first craft to finish", null, GuideStepStatus.Doing)];
        return item;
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
