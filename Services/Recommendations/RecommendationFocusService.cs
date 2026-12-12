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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>A focus snapshot and whether stamping it stored new content (a new revision to publish).</summary>
/// <param name="RefreshAt">When the evaluated focus asks to be evaluated again (a throttled read ends); not part of the stored snapshot's hash, so an unchanged focus still carries it.</param>
public record FocusPublication(FocusSnapshot Snapshot, bool Changed, DateTime? RefreshAt = null);

/// <summary>
/// The one item the guide display shows. Without a pin it is the top due checklist item, else the active task;
/// a pin (user choice) never advances on its own. The focused kind is re-evaluated against the current state with
/// only its own provider and without task parameters (focus scope); kinds that need the task list reuse the plan
/// item. A GET does not wait for a full plan (<see cref="PlanWait"/> is zero): it uses a finished plan, else the last
/// plan (at most <see cref="MaxFallbackAge"/> old, filtered by the current preferences), else a plan from the
/// focus-scope providers, while the full build runs in the background. Focus-scope runs share one budget of
/// <see cref="RecommendationEngine.FocusProviderTimeout"/>. Runs outside the per-player update lock on a state the
/// caller read (the mirror for REST, a copy of the live state for <see cref="Republish"/>). A GET never writes the pin.
/// Every snapshot is stamped with the time its state was last applied (<see cref="StateObject.AppliedAt"/>), so a
/// GET that read a lagging mirror answers with the stored snapshot of the newer state instead of an older one.
/// </summary>
public class RecommendationFocusService
{
    private const int MaxCandidates = 5;
    private const int QueueLength = 4;
    private readonly RecommendationEngine engine;
    private readonly IRecommendationContextFactory contexts;
    private readonly IFocusSessionStore sessions;

    private readonly ILogger logger;
    private readonly TimeProvider time;

    public RecommendationFocusService(RecommendationEngine engine, IRecommendationContextFactory contexts, IFocusSessionStore sessions,
        ILogger<RecommendationFocusService> logger = null, TimeProvider time = null)
    {
        this.engine = engine;
        this.contexts = contexts;
        this.sessions = sessions;
        this.logger = logger ?? NullLogger<RecommendationFocusService>.Instance;
        this.time = time ?? TimeProvider.System;
    }

    /// <summary>Longest the stored route waits for Redis before it answers "nothing stored".</summary>
    public TimeSpan StoredReadTimeout { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long after the request started the full plan may still arrive. Zero: a GET never waits for the full
    /// build (it took 4 s of every cold or expired read before, see the WP3 notes in plan.md).
    /// </summary>
    public TimeSpan PlanWait { get; set; } = TimeSpan.Zero;
    /// <summary>Oldest last plan used as the fallback; beyond it only the focus-scope providers answer.</summary>
    public TimeSpan MaxFallbackAge { get; set; } = TimeSpan.FromMinutes(10);

    public Task<FocusSnapshot> Get(string playerName, CancellationToken ct) => Get(playerName, null, ct);

    /// <summary>The focus for a state the caller already read (null reads it).</summary>
    public async Task<FocusSnapshot> Get(string playerName, StateObject state, CancellationToken ct)
        => (await Read(playerName, state, ReadMode.Request, ct)).Snapshot;

    /// <summary>
    /// Re-evaluates the focus after an update, for the push: <paramref name="state"/> is a copy of the live state.
    /// The candidates are the stored snapshot's focus and queue (the pod owning the live state rarely holds the plan
    /// the mod's GETs built), so no full plan build starts and the result only differs from the stored snapshot where
    /// the state changed. Only a changed focus (title, steps, status, pin) is stamped, so queue details of a plan this
    /// pod cannot see never cause a push. Does not count as a read by the mod. Null without a stored snapshot.
    /// </summary>
    public async Task<FocusPublication> Republish(string playerName, StateObject state, CancellationToken ct)
    {
        var uuid = state?.McInfo?.Uuid ?? Guid.Empty;
        if (uuid == Guid.Empty)
            return null;
        var session = await sessions.GetSession(uuid);
        var stored = StoredSnapshot(session.SnapshotJson);
        if (stored == null)
            return null;
        var ctx = await contexts.Create(playerName, state, CancellationToken.None, forPush: true).WaitAsync(ct);
        var snapshot = await Build(ctx, session.Pin, stored, Deadline.After(TimeSpan.Zero), ReadMode.PushFrom(PlanOf(stored)), ct);
        if (FocusHash(snapshot) == FocusHash(stored))
            return new FocusPublication(stored, false, snapshot.Focus?.RefreshAt);
        return (await Stamp(ctx, snapshot, ReadMode.PushFrom(null))) with { RefreshAt = snapshot.Focus?.RefreshAt };
    }

    /// <summary>
    /// A plan made of a snapshot's focus and queue, in their order; every kind in it counts as answered. The queue
    /// entries are marked <see cref="Recommendation.IsSlim"/>: they lack what a focus shows.
    /// </summary>
    internal static RecommendationPlan PlanOf(FocusSnapshot stored)
    {
        foreach (var queued in (stored.Queue ?? []).Where(i => i != null))
            queued.IsSlim = true;
        var items = new[] { stored.Focus }.Concat(stored.Queue ?? []).Where(i => i != null).ToList();
        var tasks = items.Where(i => i.Type == RecommendationTypes.ActiveTask).ToList();
        return new RecommendationPlan
        {
            Checklist = items.Where(i => RecommendationTypes.IsChecklist(i.Type)).ToList(),
            Scans = items.Where(i => i.Type == RecommendationTypes.Scan).ToList(),
            Investments = items.Where(i => i.Type == RecommendationTypes.Investment).ToList(),
            Companions = items.Where(i => i.Type == RecommendationTypes.Companion).ToList(),
            ActiveTask = tasks.FirstOrDefault(),
            ActiveTaskAlternatives = tasks.Skip(1).ToList(),
            ProviderStatus = items.Select(i => i.Kind).Distinct()
                .Select(k => new RecommendationProviderStatus { Kinds = [k], State = ProviderStates.Ok }).ToList(),
            GeneratedAt = stored.GeneratedAt
        };
    }

    /// <summary>
    /// The snapshot last stamped for the player, exactly as stored (revision included): a name to uuid key and one hash
    /// read, no state read, no evaluation, no write, not a read by the mod. Null when the player has no session, the mod
    /// did not read the focus within <see cref="FocusSessionRules.ActiveWindow"/>, the snapshot was forgotten after a
    /// preference change, or Redis fails or is slow (logged as a warning, never the player name).
    /// </summary>
    public async Task<FocusSnapshot> ReadStored(string playerName)
    {
        try
        {
            var uuid = await sessions.FindPlayer(playerName).WaitAsync(StoredReadTimeout);
            return uuid == null ? null : await ReadStored(uuid.Value);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "stored focus unavailable, answering no snapshot");
            return null;
        }
    }

    /// <summary>The stored snapshot of an active session, see <see cref="ReadStored(string)"/>; throws on a Redis failure.</summary>
    public async Task<FocusSnapshot> ReadStored(Guid playerUuid)
    {
        var stored = await sessions.GetStored(playerUuid).WaitAsync(StoredReadTimeout);
        if (stored?.ReadAt == null || time.GetUtcNow().UtcDateTime - stored.ReadAt.Value > FocusSessionRules.ActiveWindow)
            return null;
        var snapshot = StoredSnapshot(stored.SnapshotJson);
        if (snapshot != null)
            snapshot.Revision = stored.Revision;
        return snapshot;
    }

    /// <summary>Forgets the stored snapshot after a preference change, so the next GET evaluates with the new preferences.</summary>
    public Task ForgetStoredSnapshot(Guid playerUuid) => sessions.ForgetSnapshot(playerUuid);

    private async Task<FocusPublication> Read(string playerName, StateObject state, ReadMode mode, CancellationToken ct)
    {
        var deadline = Deadline.After(PlanWait);
        var ctx = await CreateContext(playerName, state, ct);
        var session = ctx.PlayerUuid == Guid.Empty ? new FocusSessionView(null, null) : await sessions.GetSession(ctx.PlayerUuid);
        return await Snapshot(ctx, session.Pin, StoredSnapshot(session.SnapshotJson), deadline, mode, ct);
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
        return (await Snapshot(ctx, pin, null, deadline, ReadMode.Request, ct)).Snapshot;
    }

    /// <summary>
    /// Returns to the automatic focus; stored first, answered from cached or focus-scope data without waiting for a
    /// build. With a recent or full plan the plan's top item is the focus. A replica without a usable plan would answer
    /// from the focus-scope providers, which cannot see active tasks: there the pinned focus (when the mod read it
    /// within <see cref="FocusSessionRules.ActiveWindow"/>) stays as the automatic one while it is visible and due.
    /// </summary>
    public async Task<FocusSnapshot> Unpin(string playerName, StateObject state, CancellationToken ct)
    {
        var uuid = state.McInfo.Uuid;
        var shown = await ShownFocus(uuid);
        await sessions.SetPin(uuid, null);
        var ctx = await CreateContext(playerName, state, ct);
        return (await Snapshot(ctx, null, null, Deadline.After(TimeSpan.Zero), ReadMode.Request, ct, keptWithoutPlan: shown)).Snapshot;
    }

    /// <summary>The focus of the stored snapshot, null when the mod did not read it within the active window or it has none.</summary>
    private async Task<Recommendation> ShownFocus(Guid uuid)
    {
        var stored = await sessions.GetStored(uuid);
        if (stored?.ReadAt == null || time.GetUtcNow().UtcDateTime - stored.ReadAt.Value > FocusSessionRules.ActiveWindow)
            return null;
        return StoredSnapshot(stored.SnapshotJson)?.Focus;
    }

    /// <summary>Not under the request token: the context also feeds the shared plan build, which outlives the request.</summary>
    private Task<RecommendationContext> CreateContext(string playerName, StateObject state, CancellationToken ct)
        => contexts.Create(playerName, state, CancellationToken.None).WaitAsync(ct);

    private async Task<FocusPublication> Snapshot(RecommendationContext ctx, FocusPinState pin, FocusSnapshot shown, Deadline deadline,
        ReadMode mode, CancellationToken ct, Recommendation keptWithoutPlan = null)
    {
        var snapshot = await Build(ctx, pin, shown, deadline, mode, ct, keptWithoutPlan);
        if (ctx.PlayerUuid == Guid.Empty)
            return new FocusPublication(snapshot, false);
        return await Stamp(ctx, snapshot, mode);
    }

    /// <summary><paramref name="shown"/> is the last stored snapshot: its automatic focus stays until it is done or hidden.</summary>
    private async Task<FocusSnapshot> Build(RecommendationContext ctx, FocusPinState pin, FocusSnapshot shown, Deadline deadline, ReadMode mode,
        CancellationToken ct, Recommendation keptWithoutPlan = null)
    {
        // a pin of a kind that no longer exists is ignored, not cleared: only pin and unpin write it
        var pinnedKind = engine.FindKind(pin?.Kind);
        var current = shown == null || shown.Pinned ? null : shown.Focus;
        var snapshot = pinnedKind == null
            ? await Automatic(ctx, current, deadline, mode, ct, keptWithoutPlan)
            : await Pinned(ctx, pinnedKind, pin.ItemId, deadline, mode, ct);
        snapshot.Focus = TravelRefresh.Refresh(snapshot.Focus, ctx);
        snapshot.GeneratedAt = ctx.Now;
        RecommendationTelemetry.FocusStatus.WithLabels(mode.IsRead ? "request" : "push", snapshot.Status).Inc();
        return snapshot;
    }

    /// <summary>Stamps the revision; answers with the stored snapshot when that one was built from a newer state.</summary>
    private async Task<FocusPublication> Stamp(RecommendationContext ctx, FocusSnapshot snapshot, ReadMode mode)
    {
        var source = ctx.State?.AppliedAt.Ticks ?? 0;
        var request = new FocusStampRequest(ContentHash(snapshot), source, JsonSerializer.Serialize(snapshot), ctx.Now, mode.IsRead, ctx.PlayerName);
        var result = await sessions.Stamp(ctx.PlayerUuid, request);
        var answer = result.NewerSnapshotJson == null ? snapshot : StoredSnapshot(result.NewerSnapshotJson) ?? snapshot;
        answer.Revision = result.Revision;
        return new FocusPublication(answer, result.Changed);
    }

    private static FocusSnapshot StoredSnapshot(string json)
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<FocusSnapshot>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <param name="keptWithoutPlan">Stays as the shown focus when only the focus-scope providers could answer (no usable plan).</param>
    private async Task<FocusSnapshot> Automatic(RecommendationContext ctx, Recommendation current, Deadline deadline, ReadMode mode,
        CancellationToken ct, Recommendation keptWithoutPlan = null)
    {
        var view = await LoadPlan(ctx, deadline, mode, ct);
        var refresher = new KindRefresher(engine, ctx.WithoutTasks(), view, ct);
        var focus = await StillCurrent(current, refresher, ctx)
            ?? await FirstStillDue(view.Plan, refresher, ctx.Now) ?? FullActiveTask(view.Plan)
            ?? await KeptWithoutPlan(keptWithoutPlan, view, refresher, ctx)
            ?? await NothingDueFallback(view.Plan, refresher, ctx.Now);
        return new FocusSnapshot
        {
            Focus = focus,
            Status = AutomaticStatus(ctx, view, focus),
            Queue = Queue(view.Plan, focus, refresher, ctx.Now)
        };
    }

    /// <summary>
    /// The display should never be empty while the plan holds something: with nothing due and no active task (everything
    /// running, no tasks, or all of them snoozed) the focus is a scan (open a menu the advisor lacks), else the item that
    /// becomes due next, shown as waiting. Only an empty plan (every item snoozed or hidden by the player) stays without focus.
    /// </summary>
    private static async Task<Recommendation> NothingDueFallback(RecommendationPlan plan, KindRefresher refresher, DateTime now)
    {
        var upcoming = plan.Checklist.Where(i => !i.IsDue(now)).OrderBy(i => i.DueAt);
        foreach (var candidate in plan.Scans.Concat(upcoming).Where(i => i is { IsSlim: false }).Take(MaxCandidates))
        {
            var evaluation = await refresher.Items(candidate.Kind);
            if (!evaluation.Ok)
                return candidate; // not re-evaluated: trust the plan
            var current = evaluation.Items.FirstOrDefault(i => i.Id == candidate.Id)
                ?? evaluation.Items.FirstOrDefault(i => i.IsDue(now) && RecommendationTypes.IsChecklist(i.Type)); // it turned into a due item
            if (current != null)
                return current;
        }
        return null;
    }

    /// <summary>
    /// The unpinned focus as a last resort: only without a usable plan, and only for kinds that need the task list (the
    /// focus scope cannot see them, so nothing else would answer for the task the player is doing).
    /// </summary>
    private async Task<Recommendation> KeptWithoutPlan(Recommendation kept, PlanView view, KindRefresher refresher, RecommendationContext ctx)
    {
        if (kept == null || !view.FocusScope || engine.FindKind(kept.Kind)?.NeedsTaskList != true)
            return null;
        return await StillCurrent(kept, refresher, ctx);
    }

    /// <summary>
    /// The active task, or the first alternative, that is a whole item: in a push the plan's tasks come from the
    /// stored queue, and the order recheck may have put a slim entry first.
    /// </summary>
    internal static Recommendation FullActiveTask(RecommendationPlan plan)
        => new[] { plan.ActiveTask }.Concat(plan.ActiveTaskAlternatives).FirstOrDefault(i => i is { IsSlim: false });

    /// <summary>
    /// Without a focus: idle when every provider answered and found nothing, unavailable when data or a provider is
    /// missing, or when only slim queue entries are left (a push cannot show them; the next GET builds them in full).
    /// </summary>
    private static string AutomaticStatus(RecommendationContext ctx, PlanView view, Recommendation focus)
    {
        if (focus != null)
            return FocusStatuses.Ok;
        var failed = view.Plan.ProviderStatus.Any(s => s.State is ProviderStates.Failed or ProviderStates.Timeout);
        var slimLeft = HasSlim(view.Plan);
        // a focus-scope plan lacks the task-list providers, so it cannot tell that nothing is to do
        return ctx.State == null || view.FocusScope || failed || slimLeft ? FocusStatuses.Unavailable : FocusStatuses.Idle;
    }

    private static bool HasSlim(RecommendationPlan plan)
        => plan.Checklist.Concat(plan.ActiveTaskAlternatives).Append(plan.ActiveTask).Any(i => i is { IsSlim: true });

    private async Task<FocusSnapshot> Pinned(RecommendationContext ctx, RecommendationKindInfo kind, string itemId, Deadline deadline,
        ReadMode mode, CancellationToken ct)
    {
        var view = kind.NeedsTaskList || mode.Plan != null
            ? await LoadPlan(ctx, deadline, mode, ct)
            : new PlanView(engine.WithCurrentOrders(RecentPlan(ctx), ctx), false);
        var refresher = new KindRefresher(engine, ctx.WithoutTasks(), view, ct);
        var evaluation = await refresher.Items(kind.Kind);
        var focus = PickPinned(engine.Rank(evaluation.Items, ctx.Now), itemId, ctx.Now);
        // An explicit companion pin follows its task even when an alternative moves to the top.
        if (focus == null && itemId != null && evaluation.Ok)
            focus = view.Plan?.TaskCompanions.FirstOrDefault(c => c.Kind == kind.Kind && c.Id == itemId
                && view.Plan.ActiveTaskAlternatives.Any(t => t.Id == c.AttachTo));
        return new FocusSnapshot
        {
            Focus = focus,
            Pinned = true,
            Status = PinnedStatus(evaluation.Ok, focus, evaluation.Items.Any(i => i.IsSlim)),
            Queue = view.Plan == null ? [] : Queue(view.Plan, focus, refresher, ctx.Now)
        };
    }

    /// <summary>Without a pinned item: done, unless the provider failed or only slim queue entries of a push are left (the next GET shows them).</summary>
    internal static string PinnedStatus(bool providerOk, Recommendation focus, bool slimLeft)
    {
        if (focus != null)
            return providerOk ? FocusStatuses.Ok : FocusStatuses.Unavailable;
        return providerOk && !slimLeft ? FocusStatuses.Done : FocusStatuses.Unavailable;
    }

    /// <summary>
    /// The pinned item by id, or for a whole kind its best due item (the active task before its alternatives), else
    /// its first one. Slim queue entries of a push are never picked: a waiting pinned task stays rather than giving way
    /// to one.
    /// </summary>
    internal static Recommendation PickPinned(List<Recommendation> ranked, string itemId, DateTime now)
    {
        var full = ranked.Where(i => !i.IsSlim).ToList();
        if (itemId != null)
            return full.FirstOrDefault(i => i.Id == itemId);
        return full.FirstOrDefault(i => i.IsDue(now)) ?? full.FirstOrDefault();
    }

    /// <summary>
    /// The full plan if it is ready before <paramref name="deadline"/>; otherwise the fallback. The full build keeps
    /// running, so the next call finds it cached. A degraded context starts no full build: its plan would not be
    /// cached, so nobody would use it. A push starts none either: every update of an active player would start one.
    /// </summary>
    private async Task<PlanView> LoadPlan(RecommendationContext ctx, Deadline deadline, ReadMode mode, CancellationToken ct)
    {
        var view = await LoadPlanAsBuilt(ctx, deadline, mode, ct);
        return view with { Plan = engine.WithCurrentOrders(view.Plan, ctx) };
    }

    /// <summary>The plan as it was built; <see cref="LoadPlan"/> checks its waiting items against the current orders.</summary>
    private async Task<PlanView> LoadPlanAsBuilt(RecommendationContext ctx, Deadline deadline, ReadMode mode, CancellationToken ct)
    {
        if (mode.Plan != null)
            return new PlanView(mode.Plan, false);
        if (!ctx.IsComplete || !mode.StartsBuild)
            return await Fallback(ctx, ct);
        var build = engine.GetOrBuildPlan(ctx, CancellationToken.None);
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
        var latest = engine.LatestPlan(ctx, MaxFallbackAge);
        return latest == null ? null : engine.ApplyPreferences(latest, ctx);
    }

    /// <summary>
    /// The focus the display already shows stays, even when a refined plan ranks something else higher (user decision
    /// 2026-12-06): the player may be working on it. It changes only when it is done (the re-evaluation no longer shows
    /// it due), hidden (snoozed, skipped, disabled) or gone from a plan that answered for its kind. When its kind
    /// could not be checked (provider failed, or a plan without the task list), the shown item stays as it was.
    /// </summary>
    private async Task<Recommendation> StillCurrent(Recommendation current, KindRefresher refresher, RecommendationContext ctx)
    {
        // a scan is only ever the fallback focus (see NothingDueFallback): keeping it would hold the focus against items that become due
        if (current?.Id == null || current.Type == RecommendationTypes.Scan || engine.FindKind(current.Kind) == null)
            return null;
        var evaluation = await refresher.Items(current.Kind);
        var now = evaluation.Items.FirstOrDefault(i => i.Id == current.Id && i.IsDue(ctx.Now));
        if (now != null || evaluation.Ok)
            return now;
        return engine.IsVisible(current, ctx) && current.IsDue(ctx.Now) ? MinionPlaceProvider.Recheck(current, ctx) : null;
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
            if (!evaluation.Ok && !candidate.IsSlim)
                return candidate; // the re-evaluation failed or ran out of budget: trust the plan
            if (!evaluation.Ok)
                continue; // a slim queue entry of a push is never shown as the focus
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
    /// re-evaluation found done are dropped and re-evaluated ones are shown as they are now. Items whose buy order was
    /// filled (a claim step to do, <see cref="OpenBuyOrders.IsResumable"/>) come first: they waited and are ready
    /// again, but they never replace the focus by themselves.
    /// </summary>
    private static List<Recommendation> Queue(RecommendationPlan plan, Recommendation focus, KindRefresher refresher, DateTime now)
        => plan.Checklist.Where(i => i.IsDue(now))
            .Append(plan.ActiveTask)
            .Concat(plan.Checklist.Where(i => !i.IsDue(now)))
            .Concat(plan.ActiveTaskAlternatives)
            .Where(i => i != null)
            .Select(refresher.Current)
            .Where(i => i != null && i.Id != focus?.Id)
            .OrderByDescending(OpenBuyOrders.IsResumable)
            .Take(QueueLength)
            .Select(Slim)
            .ToList();

    /// <summary>
    /// Title and value for the display, plus the buy and claim steps (<see cref="OpenBuyOrders.OrderSteps"/>): a push
    /// re-evaluates from the stored snapshot, whose queue must still show a waiting item and notice its filled order.
    /// </summary>
    private static Recommendation Slim(Recommendation item) => new()
    {
        Kind = item.Kind, Id = item.Id, Type = item.Type, Title = item.Title, Value = item.Value, DueAt = item.DueAt,
        Affordable = item.Affordable, Steps = OpenBuyOrders.OrderSteps(item.Steps)
    };

    /// <summary>
    /// Hash of what the display shows: identity, title, steps and their status, due time to the minute, and values
    /// rounded to two significant digits, so a rebuild with slightly moved prices keeps the revision.
    /// </summary>
    internal static string ContentHash(FocusSnapshot snapshot)
    {
        var content = new { snapshot.Pinned, snapshot.Status, Focus = HashView(snapshot.Focus), Queue = snapshot.Queue.Select(QueueHashView) };
        var json = JsonSerializer.Serialize(content);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    /// <summary>Hash of the focused part only: what a push must announce. The queue is left out on purpose.</summary>
    internal static string FocusHash(FocusSnapshot snapshot)
    {
        var json = JsonSerializer.Serialize(new { snapshot.Pinned, snapshot.Status, Focus = HashView(snapshot.Focus) });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static object HashView(Recommendation item) => item == null ? null : new
    {
        item.Kind, item.Id, item.Type, item.Title, item.Summary, item.Affordable,
        DueAt = DueMinute(item),
        Live = item.LiveStatus != null,
        Positions = item.Positions?.Select(p => $"{p.X},{p.Y},{p.Z}"),
        Steps = item.Steps?.Select(s => new { s.Text, s.Status, s.Done, s.Total }),
        Value = HashValue(item.Value)
    };

    /// <summary>
    /// A queue entry as the display shows it: its order steps are kept for rechecks only, so their texts (which move with
    /// every inventory or sack change) are left out; only whether it waits or can resume counts.
    /// </summary>
    private static object QueueHashView(Recommendation item) => item == null ? null : new
    {
        item.Kind, item.Id, item.Type, item.Title, item.Affordable,
        DueAt = DueMinute(item),
        Waiting = OpenBuyOrders.IsWaiting(item),
        Resumable = OpenBuyOrders.IsResumable(item),
        Value = HashValue(item.Value)
    };

    /// <summary>
    /// The due time to the minute; a waiting item's due time is only when to check again (it moves with every
    /// evaluation), so it hashes as -1 and a wait does not change the revision every minute.
    /// </summary>
    private static long? DueMinute(Recommendation item)
        => OpenBuyOrders.IsWaiting(item) ? -1 : item.DueAt?.Ticks / TimeSpan.TicksPerMinute;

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

    /// <summary>
    /// A request by the mod (counts as a read, may start the full build) or a push re-evaluation (neither; its
    /// candidates come from <see cref="Plan"/>, the stored snapshot).
    /// </summary>
    private sealed record ReadMode(bool StartsBuild, bool IsRead, RecommendationPlan Plan = null)
    {
        public static readonly ReadMode Request = new(true, true);
        public static ReadMode PushFrom(RecommendationPlan plan) => new(false, false, plan);
    }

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
            var items = evaluation.Items.ToList();
            TaskValues.BorrowAll(items, planned, focusCtx);
            return evaluation with { Items = items };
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
