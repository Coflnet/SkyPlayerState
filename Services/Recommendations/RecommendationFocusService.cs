using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The one item the guide display shows. Without a pin it is the top due checklist item, else the active task;
/// a pin (user choice) never advances on its own. The focused kind is re-evaluated against the current state with
/// only its own provider and without task parameters (focus scope); kinds that need the task list reuse the plan
/// item. A GET waits for a full plan until <see cref="PlanWait"/> after it started, then falls back to the last plan
/// (at most <see cref="MaxFallbackAge"/> old, filtered by the current preferences) or a plan from the focus-scope
/// providers while the full build finishes in the background. Focus-scope runs share one budget of
/// <see cref="RecommendationEngine.FocusProviderTimeout"/>, so with the caller's state read the worst case stays near
/// 8 s, under the mod's 10 s. Reads the state mirror, never the live state, so it runs outside the per-player update
/// lock. A GET never writes the pin.
/// </summary>
public class RecommendationFocusService
{
    private const int MaxCandidates = 5;
    private const int QueueLength = 4;
    private readonly RecommendationEngine engine;
    private readonly IRecommendationContextFactory contexts;
    private readonly IFocusSessionStore sessions;

    public RecommendationFocusService(RecommendationEngine engine, IRecommendationContextFactory contexts, IFocusSessionStore sessions)
    {
        this.engine = engine;
        this.contexts = contexts;
        this.sessions = sessions;
    }

    /// <summary>How long after the request started the full plan may still arrive (the mod gives up after 10 s).</summary>
    public TimeSpan PlanWait { get; set; } = TimeSpan.FromSeconds(4);
    /// <summary>Oldest last plan used as the fallback; beyond it only the focus-scope providers answer.</summary>
    public TimeSpan MaxFallbackAge { get; set; } = TimeSpan.FromMinutes(10);

    public Task<FocusSnapshot> Get(string playerName, CancellationToken ct) => Get(playerName, null, ct);

    /// <summary>The focus for a state the caller already read (null reads it).</summary>
    public async Task<FocusSnapshot> Get(string playerName, StateObject state, CancellationToken ct)
    {
        var deadline = Deadline.After(PlanWait);
        var ctx = await CreateContext(playerName, state, ct);
        var pin = ctx.PlayerUuid == Guid.Empty ? null : await sessions.GetPin(ctx.PlayerUuid);
        return await Snapshot(ctx, pin, deadline, ct);
    }

    /// <summary>
    /// Pins a kind (<paramref name="itemId"/> null) or one recommendation of it for the player of
    /// <paramref name="state"/> (which must have a uuid). The pin is stored before the snapshot is built, so a slow
    /// or failing snapshot cannot lose it.
    /// </summary>
    public async Task<FocusSnapshot> Pin(string playerName, StateObject state, string kind, string itemId, CancellationToken ct)
    {
        var deadline = Deadline.After(PlanWait);
        var pin = new FocusPinState(kind, itemId);
        await sessions.SetPin(state.McInfo.Uuid, pin);
        var ctx = await CreateContext(playerName, state, ct);
        return await Snapshot(ctx, pin, deadline, ct);
    }

    /// <summary>Returns to the automatic focus; stored first, answered from cached or focus-scope data without waiting for a build.</summary>
    public async Task<FocusSnapshot> Unpin(string playerName, StateObject state, CancellationToken ct)
    {
        await sessions.SetPin(state.McInfo.Uuid, null);
        var ctx = await CreateContext(playerName, state, ct);
        return await Snapshot(ctx, null, Deadline.After(TimeSpan.Zero), ct);
    }

    /// <summary>Not under the request token: the context also feeds the shared plan build, which outlives the request.</summary>
    private Task<RecommendationContext> CreateContext(string playerName, StateObject state, CancellationToken ct)
        => contexts.Create(playerName, state, CancellationToken.None).WaitAsync(ct);

    private async Task<FocusSnapshot> Snapshot(RecommendationContext ctx, FocusPinState pin, Deadline deadline, CancellationToken ct)
    {
        // a pin of a kind that no longer exists is ignored, not cleared: only pin and unpin write it
        var pinnedKind = engine.FindKind(pin?.Kind);
        var snapshot = pinnedKind == null
            ? await Automatic(ctx, deadline, ct)
            : await Pinned(ctx, pinnedKind, pin.ItemId, deadline, ct);
        snapshot.GeneratedAt = ctx.Now;
        snapshot.Revision = ctx.PlayerUuid == Guid.Empty ? 0 : await sessions.StampRevision(ctx.PlayerUuid, ContentHash(snapshot));
        return snapshot;
    }

    private async Task<FocusSnapshot> Automatic(RecommendationContext ctx, Deadline deadline, CancellationToken ct)
    {
        var view = await LoadPlan(ctx, deadline, ct);
        var refresher = new KindRefresher(engine, ctx.WithoutTasks(), view, ct);
        var focus = await FirstStillDue(view.Plan, refresher, ctx.Now) ?? view.Plan.ActiveTask;
        return new FocusSnapshot
        {
            Focus = focus,
            Status = AutomaticStatus(ctx, view, focus),
            Queue = Queue(view.Plan, focus, refresher, ctx.Now)
        };
    }

    /// <summary>Without a focus: idle when every provider answered and found nothing, unavailable when data or a provider is missing.</summary>
    private static string AutomaticStatus(RecommendationContext ctx, PlanView view, Recommendation focus)
    {
        if (focus != null)
            return FocusStatuses.Ok;
        var failed = view.Plan.ProviderStatus.Any(s => s.State is ProviderStates.Failed or ProviderStates.Timeout);
        // a focus-scope plan lacks the task-list providers, so it cannot tell that nothing is to do
        return ctx.State == null || view.FocusScope || failed ? FocusStatuses.Unavailable : FocusStatuses.Idle;
    }

    private async Task<FocusSnapshot> Pinned(RecommendationContext ctx, RecommendationKindInfo kind, string itemId, Deadline deadline,
        CancellationToken ct)
    {
        var view = kind.NeedsTaskList
            ? await LoadPlan(ctx, deadline, ct)
            : new PlanView(RecentPlan(ctx), false);
        var refresher = new KindRefresher(engine, ctx.WithoutTasks(), view, ct);
        var evaluation = await refresher.Items(kind.Kind);
        var focus = PickPinned(engine.Rank(evaluation.Items, ctx.Now), itemId, ctx.Now);
        return new FocusSnapshot
        {
            Focus = focus,
            Pinned = true,
            Status = PinnedStatus(evaluation.Ok, focus),
            Queue = view.Plan == null ? [] : Queue(view.Plan, focus, refresher, ctx.Now)
        };
    }

    private static string PinnedStatus(bool providerOk, Recommendation focus)
    {
        if (!providerOk)
            return FocusStatuses.Unavailable;
        return focus == null ? FocusStatuses.Done : FocusStatuses.Ok;
    }

    /// <summary>The pinned item by id, or for a whole kind its best due item (the active task before its alternatives).</summary>
    private static Recommendation PickPinned(List<Recommendation> ranked, string itemId, DateTime now)
    {
        if (itemId != null)
            return ranked.FirstOrDefault(i => i.Id == itemId);
        return ranked.FirstOrDefault(i => i.IsDue(now)) ?? ranked.FirstOrDefault();
    }

    /// <summary>
    /// The full plan if it is ready before <paramref name="deadline"/>; otherwise the fallback. The full build keeps
    /// running, so the next call finds it cached. A degraded context starts no full build: its plan would not be
    /// cached, so nobody would use it.
    /// </summary>
    private async Task<PlanView> LoadPlan(RecommendationContext ctx, Deadline deadline, CancellationToken ct)
    {
        if (!ctx.IsComplete)
            return await Fallback(ctx, ct);
        var build = engine.GetPlan(ctx, CancellationToken.None);
        await Task.WhenAny(build, Task.Delay(deadline.Remaining, ct));
        ct.ThrowIfCancellationRequested();
        if (build.IsCompletedSuccessfully)
            return new PlanView(build.Result, false);
        return await Fallback(ctx, ct);
    }

    /// <summary>The recent last plan, else a plan from the focus-scope providers.</summary>
    private async Task<PlanView> Fallback(RecommendationContext ctx, CancellationToken ct)
    {
        var recent = RecentPlan(ctx);
        if (recent != null)
            return new PlanView(recent, false);
        return new PlanView(await engine.EvaluateWithoutTasks(ctx, ct), true);
    }

    /// <summary>The last plan if at most <see cref="MaxFallbackAge"/> old, without what the current preferences hide.</summary>
    private RecommendationPlan RecentPlan(RecommendationContext ctx)
    {
        var latest = engine.LatestPlan(ctx.PlayerName, MaxFallbackAge);
        return latest == null ? null : engine.ApplyPreferences(latest, ctx);
    }

    /// <summary>
    /// The first due checklist item that the current state still shows as due. When the planned item is done, a
    /// due item of the same kind that replaced it (collect, then start again) takes its place; otherwise the focus
    /// advances to the next candidate.
    /// </summary>
    private static async Task<Recommendation> FirstStillDue(RecommendationPlan plan, KindRefresher refresher, DateTime now)
    {
        foreach (var candidate in plan.Checklist.Where(i => i.IsDue(now)).Take(MaxCandidates))
        {
            var evaluation = await refresher.Items(candidate.Kind);
            if (!evaluation.Ok)
                return candidate; // the re-evaluation failed or ran out of budget: trust the plan
            var items = evaluation.Items;
            var current = items.FirstOrDefault(i => i.Id == candidate.Id && i.IsDue(now))
                ?? items.FirstOrDefault(i => i.IsDue(now) && RecommendationTypes.IsChecklist(i.Type));
            if (current != null)
                return current;
        }
        return null;
    }

    /// <summary>
    /// Due checklist items, the active task, items not due yet, then the other active tasks; items the focus
    /// re-evaluation found done are dropped and re-evaluated ones are shown as they are now.
    /// </summary>
    private static List<Recommendation> Queue(RecommendationPlan plan, Recommendation focus, KindRefresher refresher, DateTime now)
        => plan.Checklist.Where(i => i.IsDue(now))
            .Append(plan.ActiveTask)
            .Concat(plan.Checklist.Where(i => !i.IsDue(now)))
            .Concat(plan.ActiveTaskAlternatives)
            .Where(i => i != null)
            .Select(refresher.Current)
            .Where(i => i != null && i.Id != focus?.Id)
            .Take(QueueLength)
            .Select(Slim)
            .ToList();

    private static Recommendation Slim(Recommendation item) => new()
    {
        Kind = item.Kind, Id = item.Id, Type = item.Type, Title = item.Title, Value = item.Value, DueAt = item.DueAt,
        Affordable = item.Affordable
    };

    /// <summary>
    /// Hash of what the display shows: identity, title, steps and their status, due time to the minute, and values
    /// rounded to two significant digits, so a rebuild with slightly moved prices keeps the revision.
    /// </summary>
    internal static string ContentHash(FocusSnapshot snapshot)
    {
        var content = new { snapshot.Pinned, snapshot.Status, Focus = HashView(snapshot.Focus), Queue = snapshot.Queue.Select(HashView) };
        var json = JsonSerializer.Serialize(content);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static object HashView(Recommendation item) => item == null ? null : new
    {
        item.Kind, item.Id, item.Type, item.Title, item.Affordable,
        DueAt = item.DueAt?.Ticks / TimeSpan.TicksPerMinute,
        Live = item.LiveStatus != null,
        Steps = item.Steps?.Select(s => new { s.Text, s.Status, s.Done, s.Total }),
        Value = HashValue(item.Value)
    };

    private static object HashValue(ValueEstimate value) => value == null ? null : new
    {
        Coins = RoundSignificant(value.CoinsPerHour), OneOff = RoundSignificant(value.OneOffProfit), Cost = RoundSignificant(value.UpfrontCost),
        MinutesMin = Math.Round(value.ActiveMinutesMin ?? -1), MinutesMax = Math.Round(value.ActiveMinutesMax ?? -1)
    };

    /// <summary>Rounds to two significant digits (1,234,567 → 1,200,000).</summary>
    internal static double? RoundSignificant(double? value)
    {
        if (value is null or 0)
            return value;
        var scale = Math.Pow(10, Math.Floor(Math.Log10(Math.Abs(value.Value))) - 1);
        return Math.Round(value.Value / scale) * scale;
    }

    /// <summary>A plan and whether it was itself built in the focus scope (then it needs no re-evaluation).</summary>
    private sealed record PlanView(RecommendationPlan Plan, bool FocusScope);

    /// <summary>A point in time measured from the start of the request.</summary>
    private sealed class Deadline
    {
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private TimeSpan budget;

        public static Deadline After(TimeSpan budget) => new() { budget = budget };

        public TimeSpan Remaining
        {
            get
            {
                var left = budget - watch.Elapsed;
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }
    }

    /// <summary>
    /// Re-evaluates providers in the focus scope, each at most once per request and all within one
    /// <see cref="RecommendationEngine.FocusProviderTimeout"/>, and fills values it leaves unknown from the plan.
    /// Kinds that need the task list, and plans built in the focus scope, are read from the plan.
    /// </summary>
    private sealed class KindRefresher(RecommendationEngine engine, RecommendationContext focusCtx, PlanView view, CancellationToken ct)
    {
        private readonly Dictionary<IRecommendationProvider, ProviderEvaluation> byProvider = new();
        private readonly Deadline budget = Deadline.After(engine.FocusProviderTimeout);

        public async Task<ProviderEvaluation> Items(string kind)
        {
            var provider = engine.OwnerOf(kind);
            if (provider == null)
                return new ProviderEvaluation([], false);
            if (engine.FindKind(kind).NeedsTaskList || view.FocusScope)
                return FromPlan(kind);
            if (!byProvider.TryGetValue(provider, out var evaluation))
                byProvider[provider] = evaluation = await Evaluate(kind);
            return new ProviderEvaluation(evaluation.Items.Where(i => i.Kind == kind).ToList(), evaluation.Ok);
        }

        private async Task<ProviderEvaluation> Evaluate(string kind)
        {
            var left = budget.Remaining;
            if (left == TimeSpan.Zero)
                return new ProviderEvaluation([], false);
            return WithPlanValues(await engine.EvaluateProviderOf(focusCtx, kind, left, ct));
        }

        /// <summary>The item as the re-evaluation sees it now; null when it found it done. Unchanged when its provider was not re-run.</summary>
        public Recommendation Current(Recommendation item)
        {
            var provider = engine.OwnerOf(item.Kind);
            if (provider == null || !byProvider.TryGetValue(provider, out var evaluation) || !evaluation.Ok)
                return item;
            return evaluation.Items.FirstOrDefault(i => i.Id == item.Id);
        }

        private ProviderEvaluation FromPlan(string kind)
        {
            var ok = view.Plan?.ProviderStatus.Any(s => s.Kinds.Contains(kind) && s.State == ProviderStates.Ok) == true;
            return new ProviderEvaluation(PlanItems().Where(i => i.Kind == kind).ToList(), ok);
        }

        /// <summary>
        /// The focus scope cannot run tasks, so an item without a value takes the task-derived parts (value, summary,
        /// click, task name) from the same item of the plan.
        /// </summary>
        private ProviderEvaluation WithPlanValues(ProviderEvaluation evaluation)
        {
            var planned = PlanItems().GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
            foreach (var item in evaluation.Items.Where(i => !HasCoinValue(i)))
                FillTaskParts(item, planned.GetValueOrDefault(item.Id));
            return evaluation;
        }

        /// <summary>The engine fills the active minutes of every item, so a value object alone does not mean a task value.</summary>
        private static bool HasCoinValue(Recommendation item) => item.Value?.CoinsPerHour != null || item.Value?.OneOffProfit != null;

        /// <summary>Copies the task-derived fields only, so the item keeps its own minutes and shares no object with the plan.</summary>
        private static void CopyCoinFields(ValueEstimate from, ValueEstimate to)
        {
            to.OneOffProfit = from.OneOffProfit;
            to.CoinsPerHour = from.CoinsPerHour;
            to.RateBasis = from.RateBasis;
            to.UpfrontCost = from.UpfrontCost;
            to.ResaleValue = from.ResaleValue;
            to.PaybackHours = from.PaybackHours;
            to.PaybackHoursFull = from.PaybackHoursFull;
            to.Confidence = from.Confidence;
            to.Basis = from.Basis;
        }

        private static void FillTaskParts(Recommendation item, Recommendation planned)
        {
            if (planned == null || !HasCoinValue(planned))
                return;
            CopyCoinFields(planned.Value, item.Value ??= new ValueEstimate());
            item.Summary = planned.Summary;
            item.OnClick = planned.OnClick;
            item.TaskName = planned.TaskName;
            item.Affordable = planned.Affordable;
        }

        /// <summary>Plan items in rank order: checklist, the active task before its alternatives, then the rest.</summary>
        private IEnumerable<Recommendation> PlanItems()
        {
            var plan = view.Plan;
            if (plan == null)
                return [];
            return plan.Checklist.Append(plan.ActiveTask).Concat(plan.ActiveTaskAlternatives)
                .Concat(plan.Scans).Concat(plan.Companions).Concat(plan.Investments).Where(i => i != null);
        }
    }
}
