using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Output of one provider run in the focus scope.</summary>
public record ProviderEvaluation(IReadOnlyList<Recommendation> Items, bool Ok);

/// <summary>
/// Runs the providers for one player and combines their output into a <see cref="RecommendationPlan"/>. Each
/// provider runs with its own timeout and failure isolation; providers whose kinds are all hidden are skipped.
/// Complete plans are cached per player for <see cref="PlanCacheDuration"/> after they finish, keyed by the
/// preference fingerprint so a write on any pod invalidates them; plans built from degraded input are not cached.
/// At most one full build per player runs at a time: a replacement waits for the build it replaces.
/// </summary>
public class RecommendationEngine
{
    private const int CacheSweepThreshold = 2_000;
    private readonly IReadOnlyList<IRecommendationProvider> providers;
    private readonly Dictionary<string, RecommendationKindInfo> kinds;
    private readonly Dictionary<string, IRecommendationProvider> owners;
    private readonly IRecommendationContextFactory contexts;
    private readonly IRecommendationPreferenceStore preferences;
    private readonly RecommendationPreferenceReader reader;
    private readonly TimeProvider time;
    private readonly ILogger<RecommendationEngine> logger;
    private readonly ConcurrentDictionary<string, CacheEntry> cache = new(StringComparer.OrdinalIgnoreCase);

    public RecommendationEngine(IEnumerable<IRecommendationProvider> providers, IRecommendationContextFactory contexts,
        IRecommendationPreferenceStore preferences, RecommendationPreferenceReader reader, TimeProvider time,
        ILogger<RecommendationEngine> logger)
    {
        this.providers = providers.ToList();
        this.contexts = contexts;
        this.preferences = preferences;
        this.reader = reader;
        this.time = time;
        this.logger = logger;
        owners = this.providers.SelectMany(p => p.Kinds.Select(k => (k.Kind, Provider: p)))
            .ToDictionary(o => o.Kind, o => o.Provider);
        kinds = this.providers.SelectMany(p => p.Kinds).ToDictionary(k => k.Kind);
    }

    /// <summary>Budget of one provider run; a provider that takes longer is cancelled and reported as timed out.</summary>
    public TimeSpan ProviderTimeout { get; set; } = TimeSpan.FromSeconds(20);
    /// <summary>Budget of the focus-scope runs a request waits on directly (the focus fallback and re-evaluation).</summary>
    public TimeSpan FocusProviderTimeout { get; set; } = TimeSpan.FromSeconds(2);
    /// <summary>How long a finished plan is served from the cache.</summary>
    public TimeSpan PlanCacheDuration { get; set; } = TimeSpan.FromSeconds(45);

    public IReadOnlyList<RecommendationKindInfo> Kinds => providers.SelectMany(p => p.Kinds).ToList();

    public RecommendationKindInfo FindKind(string kind) => kind == null ? null : kinds.GetValueOrDefault(kind);

    /// <summary>The provider owning <paramref name="kind"/>, null when unknown.</summary>
    internal IRecommendationProvider OwnerOf(string kind) => kind == null ? null : owners.GetValueOrDefault(kind);

    public Task<RecommendationPlan> GetPlan(string playerName, CancellationToken ct) => GetPlan(playerName, null, ct);

    /// <summary>The plan for a state the caller already read (null reads it).</summary>
    public async Task<RecommendationPlan> GetPlan(string playerName, StateObject state, CancellationToken ct)
    {
        // not the request token: the build is shared and outlives this caller
        var ctx = await contexts.Create(playerName, state, CancellationToken.None).WaitAsync(ct);
        return await GetPlan(ctx, ct);
    }

    /// <summary>A finished plan at most this old fills the parts of a partial plan that are still being computed.</summary>
    public TimeSpan PartialFallbackAge { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The full plan if it is ready within <paramref name="budget"/> (counted from the call; the controller passes
    /// zero), otherwise a partial plan right away. The full build is started (or joined) and keeps running in the
    /// background, so asking again a few seconds later returns it. A cold build runs ~1,700 task estimates and took
    /// 7–9 s; requests must answer in under 1 s (user decision 2026-12-06), so it never runs inside one. A context that
    /// is not complete (preference outage, no state) is never cached, so no build would finish for it: its missing
    /// sections are <see cref="ProviderStates.Skipped"/>, never pending.
    /// </summary>
    public async Task<RecommendationPlan> GetPlanWithin(string playerName, StateObject state, TimeSpan budget, CancellationToken ct, bool reportRefresh = false)
    {
        var watch = Stopwatch.StartNew();
        var ctx = await contexts.Create(playerName, state, CancellationToken.None).WaitAsync(ct);
        var build = ctx.IsComplete ? GetOrBuildPlan(ctx, CancellationToken.None) : null;
        var left = budget - watch.Elapsed;
        if (left > TimeSpan.Zero && build?.IsCompleted == false)
            await Task.WhenAny(build, Task.Delay(left, ct));
        ct.ThrowIfCancellationRequested();
        if (build?.IsCompletedSuccessfully != true)
        {
            var quick = await EvaluateWithoutTasks(ctx, ct);
            // After a preference change, wait for the new candidates beyond the old plan's cutoff.
            var latest = LatestPlan(ctx, PartialFallbackAge, requireSameInputs: ctx.IsComplete);
            // Read the fallback before rechecking the build so a newly finished plan takes the full path.
            if (build?.IsCompletedSuccessfully != true)
                return ReportRefresh(PartialPlan(ctx, quick, latest, reportRefresh), reportRefresh);
        }
        var plan = await RefreshSlots(build.Result, ctx, ct);
        if (reportRefresh && plan.Checklist.Any(i => i.MinionSetup?.Pending == true))
            plan.ProviderStatus.First(s => s.Kinds.Contains(MinionPlaceProvider.Kind)).State = ProviderStates.Pending;
        return ReportRefresh(plan, reportRefresh);
    }

    private static RecommendationPlan ReportRefresh(RecommendationPlan plan, bool reportRefresh)
    {
        if (reportRefresh)
            foreach (var status in plan.ProviderStatus.Where(s => s.RefreshPending))
                status.State = ProviderStates.Pending;
        return plan;
    }

    /// <summary>Fill the quick plan's missing sections from a recent plan when available.</summary>
    private RecommendationPlan PartialPlan(RecommendationContext ctx, RecommendationPlan plan, RecommendationPlan latest, bool reportRefresh)
    {
        var rebuilding = ctx.IsComplete;
        // A retry must follow the new build instead of returning the previous failure as the final answer.
        if (rebuilding && latest?.ProviderStatus.Any(s => s.State is ProviderStates.Failed or ProviderStates.Timeout
            && s.Kinds.Any(k => kinds.GetValueOrDefault(k)?.NeedsTaskList == true)) == true)
            latest = null;
        if (latest != null)
        {
            FillFromLatest(plan, WithCurrentOrders(ApplyPreferences(latest, ctx), ctx), ctx);
            // A previous full plan may have rejected the purchase or returned only a placeholder.
            // Don't present an unchecked slot as final while the new pick is being calculated.
            if (rebuilding && plan.Checklist.RemoveAll(i => (i.Id is "kat:start" or "forge:fill") && !TaskValues.HasCoinValue(i)) > 0)
                reportRefresh = true;
            // The chat view can use the previous task list as-is. The web view wants to fetch the replacement.
            if (!rebuilding || !reportRefresh)
            {
                var names = TaskListProviders().Select(Name).ToHashSet();
                plan.ProviderStatus.AddRange(latest.ProviderStatus.Where(s => names.Contains(s.Provider)));
                return plan;
            }
        }
        var missingState = rebuilding ? ProviderStates.Pending : ProviderStates.Skipped;
        plan.ProviderStatus.AddRange(TaskListProviders().Select(p => ProviderRun.Without(p, missingState, null, 0).Status));
        return plan;
    }

    private IEnumerable<IRecommendationProvider> TaskListProviders() => providers.Where(p => p.Kinds.Any(k => k.NeedsTaskList));

    private void FillFromLatest(RecommendationPlan plan, RecommendationPlan latest, RecommendationContext ctx)
    {
        var planned = latest.Checklist.Concat(latest.Scans).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
        TaskValues.BorrowAll(plan.Checklist, planned, ctx);
        TaskValues.BorrowAll(plan.Scans, planned, ctx);
        plan.Scans.AddRange(latest.Scans.Where(i => kinds.GetValueOrDefault(i.Kind)?.NeedsTaskList == true));
        plan.Suppressed.AddRange(latest.Suppressed.Where(i => kinds.GetValueOrDefault(i.Kind)?.NeedsTaskList == true
            && ctx.Preferences.ItemSuppression(i.Kind, i.ItemId, ctx.Now) != null));
        plan.ActiveTask = latest.ActiveTask;
        plan.ActiveTaskAlternatives = latest.ActiveTaskAlternatives;
        plan.Companions = latest.Companions;
        plan.Investments = MergeInvestments(plan.Investments, latest.Investments);
    }

    /// <summary>
    /// The quick plan's fresh investments (kinds that need no task list) plus the task-list kinds of the latest plan,
    /// which the quick plan could not evaluate; the latest plan's copy of a fresh kind is stale and dropped.
    /// </summary>
    private List<Recommendation> MergeInvestments(List<Recommendation> fresh, List<Recommendation> fromLatest)
    {
        var borrowed = fromLatest.Where(i => kinds.GetValueOrDefault(i.Kind)?.NeedsTaskList == true);
        return RecommendationPlanBuilder.SortInvestments(fresh.Concat(borrowed));
    }

    /// <summary>
    /// The cached plan, or a new one built from <paramref name="ctx"/>. Concurrent callers share one build, which
    /// outlives a cancelled caller. A context that is not <see cref="RecommendationContext.IsComplete"/> is
    /// evaluated without touching the cache.
    /// </summary>
    public async Task<RecommendationPlan> GetPlan(RecommendationContext ctx, CancellationToken ct)
        => await RefreshSlots(await GetOrBuildPlan(ctx, ct), ctx, ct);

    internal Task<RecommendationPlan> GetOrBuildPlan(RecommendationContext ctx, CancellationToken ct)
    {
        if (!ctx.IsComplete)
            return Evaluate(ctx, CancellationToken.None).WaitAsync(ct);
        // a profile switch is a new plan: the old one's tasks, values and investments belong to the other profile; an event
        // starting or ending too: the task values include the bonuses of the events running now
        var fingerprint = PlanFingerprint(ctx);
        var entry = cache.AddOrUpdate(ctx.PlayerName, _ => NewEntry(ctx, fingerprint, null),
            (_, old) => IsUsable(old, fingerprint) ? old : NewEntry(ctx, fingerprint, old));
        SweepIfLarge();
        return entry.Build.Value.WaitAsync(ct);
    }

    internal static string PlanFingerprint(RecommendationContext ctx)
        => $"{ctx.PlayerUuid:N};{ctx.ProfileId:N};{ctx.Preferences.Fingerprint(ctx.Now)};{ctx.EventFingerprint};"
            + ReceivedAtGuard.LastProfileSwitch(ctx.State).Ticks;

    // Refresh cheap slot advice when counts change or the market cache warms without
    // queueing another full task-list build. Focus has its own kind refresher.
    private async Task<RecommendationPlan> RefreshSlots(RecommendationPlan plan, RecommendationContext ctx, CancellationToken ct)
    {
        var slots = providers.Where(p => p is AuctionSlotsProvider or BazaarSlotProvider or MinionPlaceProvider or MinionSetupProvider).ToList();
        if (slots.Count == 0)
            return WithCurrentOrders(plan, ctx);
        var fresh = await Evaluate(ctx.WithoutTasks(), slots, FocusProviderTimeout, ct);
        var refreshed = slots.SelectMany(p => p.Kinds).Select(k => k.Kind).ToHashSet();
        fresh.Checklist = RecommendationPlanBuilder.SortChecklist(
            plan.Checklist.Where(i => !refreshed.Contains(i.Kind)).Concat(fresh.Checklist), kinds, ctx.Now);
        fresh.Scans.AddRange(plan.Scans.Where(i => !refreshed.Contains(i.Kind)));
        fresh.Suppressed.RemoveAll(i => !refreshed.Contains(i.Kind));
        fresh.Suppressed.AddRange(plan.Suppressed.Where(i => !refreshed.Contains(i.Kind)));
        fresh.ProviderStatus.AddRange(plan.ProviderStatus.Where(s => !s.Kinds.Any(refreshed.Contains)));
        fresh.ActiveTask = plan.ActiveTask;
        fresh.ActiveTaskAlternatives = plan.ActiveTaskAlternatives;
        fresh.TaskCompanions = plan.TaskCompanions;
        fresh.Companions = plan.Companions;
        // On a failed refresh, only reuse advice for the same observed setup.
        if (fresh.ProviderStatus.Any(s => s.Kinds.Contains(MinionSetupProvider.Kind) && s.State is ProviderStates.Failed or ProviderStates.Timeout)
            && ctx.Info?.MinionsSeenAt?.TryGetValue(ctx.ProfileId, out var seenAt) == true)
            fresh.Investments.AddRange(plan.Investments.Where(i => i.Kind == MinionSetupProvider.Kind && i.DataSeenAt == seenAt));
        fresh.Investments = RecommendationPlanBuilder.SortInvestments(
            plan.Investments.Where(i => !refreshed.Contains(i.Kind)).Concat(fresh.Investments));
        fresh.NextEventAt = RecommendationPlanBuilder.NextEventAt(fresh, ctx.Now);
        return WithCurrentOrders(fresh, ctx);
    }

    /// <summary>The cached plan if one finished and has not expired; never builds.</summary>
    public RecommendationPlan CachedPlan(string playerName)
    {
        if (!cache.TryGetValue(playerName, out var entry))
            return null;
        return IsExpired(entry) || entry.Invalidated ? null : entry.Completed?.Plan;
    }

    /// <summary>
    /// The latest finished plan, even past <see cref="PlanCacheDuration"/> or built from older preferences, when
    /// it finished at most <paramref name="maxAge"/> ago: the fallback while a new one is built. Never builds.
    /// Run it through <see cref="ApplyPreferences"/> before showing it.
    /// </summary>
    public RecommendationPlan LatestPlan(string playerName, TimeSpan maxAge) => Latest(playerName, maxAge)?.Plan;

    /// <summary>
    /// <see cref="LatestPlan(string, TimeSpan)"/>, only when it was built for the profile <paramref name="ctx"/> is on and
    /// while the same events ran: its task values include their bonuses, so a plan from before an event ended must not lend
    /// its values or active task.
    /// </summary>
    public RecommendationPlan LatestPlan(RecommendationContext ctx, TimeSpan maxAge, bool requireSameInputs = false)
    {
        var latest = Latest(ctx.PlayerName, maxAge);
        if (requireSameInputs && latest?.Fingerprint != PlanFingerprint(ctx))
            return null;
        return latest?.PlayerUuid == ctx.PlayerUuid && latest.ProfileId == ctx.ProfileId && latest.EventFingerprint == ctx.EventFingerprint ? latest.Plan : null;
    }

    private FinishedPlan Latest(string playerName, TimeSpan maxAge)
    {
        if (!cache.TryGetValue(playerName, out var entry) || entry.Latest is not { } latest)
            return null;
        return time.GetUtcNow().UtcDateTime - latest.CompletedAt > maxAge ? null : latest;
    }

    /// <summary>Whether a cache entry exists for the player (finished, running or failed).</summary>
    internal bool IsCached(string playerName) => cache.ContainsKey(playerName);

    /// <summary>
    /// Marks the cached plan outdated. The entry stays, so its plan remains a fallback and its replacement waits
    /// for a build still running.
    /// </summary>
    public void Invalidate(string playerName)
    {
        if (cache.TryGetValue(playerName, out var entry))
            entry.Invalidated = true;
    }

    /// <summary>Evaluates every provider against <paramref name="ctx"/>, uncached.</summary>
    public Task<RecommendationPlan> Evaluate(RecommendationContext ctx, CancellationToken ct) => Evaluate(ctx, providers, ct);

    /// <summary>
    /// A plan from the providers that need no task list, in the focus scope (no task parameters). The fallback when
    /// no full plan is available in time; not cached.
    /// </summary>
    public Task<RecommendationPlan> EvaluateWithoutTasks(RecommendationContext ctx, CancellationToken ct)
        => Evaluate(ctx.WithoutTasks(), providers.Where(p => !p.Kinds.Any(k => k.NeedsTaskList)).ToList(), FocusProviderTimeout, ct);

    /// <summary>
    /// Runs only the provider owning <paramref name="kind"/> and returns its visible recommendations of every kind it
    /// owns (hidden kinds and snoozed or disabled items removed), so one run serves all its kinds.
    /// </summary>
    public async Task<ProviderEvaluation> EvaluateProviderOf(RecommendationContext ctx, string kind, TimeSpan timeout, CancellationToken ct)
    {
        var provider = OwnerOf(kind);
        if (provider == null)
            return new ProviderEvaluation([], false);
        var run = await Run(provider, ctx, timeout, ct);
        var visible = run.Items.Where(i => IsVisible(i, ctx)).ToList();
        return new ProviderEvaluation(visible, run.Status.State == ProviderStates.Ok);
    }

    /// <summary>Checklist order (due first, then profit per active minute), other types after in their given order.</summary>
    public List<Recommendation> Rank(IEnumerable<Recommendation> items, DateTime now)
    {
        var list = items.ToList();
        var checklist = RecommendationPlanBuilder.SortChecklist(list.Where(i => RecommendationTypes.IsChecklist(i.Type)), kinds, now);
        return checklist.Concat(list.Where(i => !RecommendationTypes.IsChecklist(i.Type))).ToList();
    }

    /// <summary>
    /// A copy of <paramref name="plan"/> without the items the current preferences of <paramref name="ctx"/> hide,
    /// for a plan built from older preferences. A hidden active task is replaced by its first visible alternative.
    /// </summary>
    public RecommendationPlan ApplyPreferences(RecommendationPlan plan, RecommendationContext ctx)
    {
        List<Recommendation> Visible(IEnumerable<Recommendation> items) => items.Where(i => IsVisible(i, ctx)).ToList();
        var tasks = Visible(new[] { plan.ActiveTask }.Where(i => i != null).Concat(plan.ActiveTaskAlternatives));
        var active = tasks.FirstOrDefault();
        var companions = Visible(plan.TaskCompanions.Count > 0 ? plan.TaskCompanions : plan.Companions);
        return new RecommendationPlan
        {
            Checklist = Visible(plan.Checklist), ActiveTask = active, ActiveTaskAlternatives = tasks.Skip(1).ToList(),
            TaskCompanions = companions, Companions = companions.Where(c => active != null && c.AttachTo == active.Id).ToList(),
            Investments = Visible(plan.Investments), Scans = Visible(plan.Scans),
            Suppressed = plan.Suppressed, NextEventAt = plan.NextEventAt, ProviderStatus = plan.ProviderStatus, GeneratedAt = plan.GeneratedAt
        };
    }

    /// <summary>
    /// The plan with its items that wait for buy orders checked against the current orders of <paramref name="ctx"/>
    /// (<see cref="OpenBuyOrders.Recheck"/>) and re-sorted: a cached plan is up to <see cref="PlanCacheDuration"/> old and
    /// a fallback up to 10 min, so without this a filled order would only count after the next build. Returns the plan
    /// itself when it has no waiting item and needs no new order, else a copy; the cached plan is never changed. The
    /// companions stay only while the active task stays the same. Minion picks are checked against the current purse.
    /// </summary>
    internal RecommendationPlan WithCurrentOrders(RecommendationPlan plan, RecommendationContext ctx)
    {
        if (plan == null || ctx?.State == null)
            return plan;
        var checklist = plan.Checklist.Select(i => MinionPlaceProvider.Recheck(OpenBuyOrders.Recheck(i, ctx), ctx)).OfType<Recommendation>().ToList();
        var tasks = new[] { plan.ActiveTask }.Where(i => i != null).Concat(plan.ActiveTaskAlternatives).ToList();
        var ordered = RecommendationPlanBuilder.OrderActiveTasks(tasks.Select(i => OpenBuyOrders.Recheck(i, ctx)), ctx.Now);
        var checklistChanged = !checklist.SequenceEqual(plan.Checklist);
        if (!checklistChanged && ordered.SequenceEqual(tasks))
            return plan;
        var active = ordered.FirstOrDefault();
        // A slim task comes from a push queue. Its reordering cannot finish the pinned companion.
        var companions = active?.IsSlim == true || active?.Id == plan.ActiveTask?.Id ? plan.Companions
            : plan.TaskCompanions.Where(c => active != null && c.AttachTo == active.Id).ToList();
        var copy = new RecommendationPlan
        {
            Checklist = checklistChanged ? RecommendationPlanBuilder.SortChecklist(checklist, kinds, ctx.Now) : plan.Checklist,
            ActiveTask = active, ActiveTaskAlternatives = ordered.Skip(1).ToList(),
            TaskCompanions = plan.TaskCompanions, Companions = companions,
            Investments = plan.Investments, Scans = plan.Scans, Suppressed = plan.Suppressed,
            ProviderStatus = plan.ProviderStatus, GeneratedAt = plan.GeneratedAt
        };
        copy.NextEventAt = RecommendationPlanBuilder.NextEventAt(copy, ctx.Now);
        return copy;
    }

    public async Task SetPreference(string playerName, Guid uuid, string kind, string itemId, bool disabled, DateTime? snoozedUntil)
    {
        await preferences.Set(uuid, kind, itemId, disabled, snoozedUntil);
        AfterWrite(playerName, uuid);
    }

    public async Task ClearPreference(string playerName, Guid uuid, string kind, string itemId)
    {
        await preferences.Clear(uuid, kind, itemId);
        AfterWrite(playerName, uuid);
    }

    public async Task ClearPreferences(string playerName, Guid uuid)
    {
        await preferences.DeletePlayer(uuid);
        AfterWrite(playerName, uuid);
    }

    /// <summary>The cached plan and the reader's last-known copy no longer match the store.</summary>
    private void AfterWrite(string playerName, Guid uuid)
    {
        reader.Forget(uuid);
        Invalidate(playerName);
    }

    private Task<RecommendationPlan> Evaluate(RecommendationContext ctx, IReadOnlyList<IRecommendationProvider> selected, CancellationToken ct)
        => Evaluate(ctx, selected, ProviderTimeout, ct);

    private async Task<RecommendationPlan> Evaluate(RecommendationContext ctx, IReadOnlyList<IRecommendationProvider> selected,
        TimeSpan timeout, CancellationToken ct)
    {
        var hidden = HiddenKinds(ctx);
        var runs = await Task.WhenAll(selected.Select(p => RunUnlessHidden(p, ctx, hidden, timeout, ct)));
        var visible = runs.SelectMany(r => r.Items).Where(i => !hidden.ContainsKey(i.Kind));
        return RecommendationPlanBuilder.Build(visible, kinds, ctx.Preferences, hidden.Values, runs.Select(r => r.Status), ctx.Now);
    }

    /// <summary>Neither its kind nor the item is hidden by the preferences of <paramref name="ctx"/>.</summary>
    internal bool IsVisible(Recommendation item, RecommendationContext ctx)
        => !ctx.Preferences.IsKindHidden(kinds[item.Kind], ctx.Now) && ctx.Preferences.ItemSuppression(item.Kind, item.Id, ctx.Now) == null;

    private Dictionary<string, SuppressedRecommendation> HiddenKinds(RecommendationContext ctx)
        => kinds.Values.Where(k => ctx.Preferences.IsKindHidden(k, ctx.Now))
            .ToDictionary(k => k.Kind, k => KindSuppression(k, ctx));

    private static SuppressedRecommendation KindSuppression(RecommendationKindInfo kind, RecommendationContext ctx)
    {
        var entry = ctx.Preferences.KindSuppression(kind.Kind, ctx.Now);
        return new SuppressedRecommendation
        {
            Kind = kind.Kind, ItemId = "", Title = kind.DisplayName,
            Reason = entry?.Reason ?? SuppressionReasons.DefaultOff, SnoozedUntil = entry?.SnoozedUntil
        };
    }

    private Task<ProviderRun> RunUnlessHidden(IRecommendationProvider provider, RecommendationContext ctx,
        Dictionary<string, SuppressedRecommendation> hidden, TimeSpan budget, CancellationToken ct)
    {
        if (provider.Kinds.All(k => hidden.ContainsKey(k.Kind)))
        {
            RecommendationTelemetry.ProviderDuration.WithLabels(Name(provider), ProviderStates.Skipped).Observe(0);
            return Task.FromResult(ProviderRun.Without(provider, ProviderStates.Skipped, null, 0));
        }
        return Run(provider, ctx, budget, ct);
    }

    private async Task<ProviderRun> Run(IRecommendationProvider provider, RecommendationContext ctx, TimeSpan budget, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(budget);
        var scoped = ctx.WithTaskList(provider.Kinds.Any(k => k.NeedsTaskList));
        ProviderRun run;
        try
        {
            // Task.Run: a provider that blocks before its first await must not stall the others. Waiting on the
            // provider's own token means the timeout and the provider's cancellation are the same event.
            var (items, pending) = provider is MinionSetupProvider setup
                ? await Task.Run(() => setup.EvaluateWithRefresh(scoped), CancellationToken.None).WaitAsync(timeout.Token)
                : (await Task.Run(() => provider.Evaluate(scoped, timeout.Token), CancellationToken.None).WaitAsync(timeout.Token), false);
            // a provider that returns on the very cancellation that expired the budget still timed out
            if (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
                throw new OperationCanceledException(timeout.Token);
            run = ProviderRun.Ok(provider, OwnItems(provider, items, ctx.Now), watch.ElapsedMilliseconds);
            run.Status.RefreshPending = pending;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Recommendation provider {Provider} timed out for {Player}", Name(provider), ctx.PlayerName);
            run = ProviderRun.Without(provider, ProviderStates.Timeout, "timed out", watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            RecommendationTelemetry.ProviderDuration.WithLabels(Name(provider), "canceled").Observe(watch.Elapsed.TotalSeconds);
            throw;
        }
        catch (Exception e)
        {
            logger.LogError(e, "Recommendation provider {Provider} failed for {Player}", Name(provider), ctx.PlayerName);
            run = ProviderRun.Without(provider, ProviderStates.Failed, e.Message, watch.ElapsedMilliseconds);
        }
        RecommendationTelemetry.ProviderDuration.WithLabels(run.Status.Provider, run.Status.State).Observe(watch.Elapsed.TotalSeconds);
        return run;
    }

    /// <summary>Drops items without an id or of a kind the provider does not own.</summary>
    private List<Recommendation> OwnItems(IRecommendationProvider provider, IReadOnlyList<Recommendation> items, DateTime now)
    {
        var own = provider.Kinds.Select(k => k.Kind).ToHashSet();
        var valid = (items ?? []).Where(i => i != null && i.Id != null && own.Contains(i.Kind)).ToList();
        valid.ForEach(i => DurationEstimate.ApplyKindDefaults(i, kinds[i.Kind], now));
        if (valid.Count != (items?.Count ?? 0))
            logger.LogWarning("Recommendation provider {Provider} returned items of foreign kinds or without id", Name(provider));
        return valid;
    }

    private static string Name(IRecommendationProvider provider) => provider.GetType().Name;

    private CacheEntry NewEntry(RecommendationContext ctx, string fingerprint, CacheEntry replaced)
    {
        var entry = new CacheEntry(fingerprint, replaced);
        entry.Build = new Lazy<Task<RecommendationPlan>>(() => BuildAndStamp(entry, ctx));
        return entry;
    }

    /// <summary>Waits for the build this entry replaces, then builds; a failed build removes its entry.</summary>
    private async Task<RecommendationPlan> BuildAndStamp(CacheEntry entry, RecommendationContext ctx)
    {
        await entry.AfterPredecessor();
        try
        {
            var plan = await Evaluate(ctx, CancellationToken.None);
            entry.Completed = new FinishedPlan(plan, time.GetUtcNow().UtcDateTime, ctx.PlayerUuid, ctx.ProfileId, ctx.EventFingerprint, entry.Fingerprint);
            return plan;
        }
        catch (Exception e)
        {
            logger.LogError(e, "Recommendation plan build failed for {Player}", ctx.PlayerName);
            cache.TryRemove(new KeyValuePair<string, CacheEntry>(ctx.PlayerName, entry));
            throw;
        }
    }

    private bool IsUsable(CacheEntry entry, string fingerprint)
        => entry.Fingerprint == fingerprint && !entry.Invalidated && !IsExpired(entry)
            && !(entry.Build.IsValueCreated && entry.Build.Value.IsFaulted);

    /// <summary>Age counts from completion; a build still running has not expired.</summary>
    private bool IsExpired(CacheEntry entry)
        => entry.Completed is { } done && time.GetUtcNow().UtcDateTime - done.CompletedAt > PlanCacheDuration;

    private void SweepIfLarge()
    {
        if (cache.Count < CacheSweepThreshold)
            return;
        foreach (var (key, entry) in cache)
            if (IsExpired(entry))
                cache.TryRemove(key, out _);
    }

    private sealed record FinishedPlan(RecommendationPlan Plan, DateTime CompletedAt, Guid PlayerUuid, Guid ProfileId, string EventFingerprint, string Fingerprint);

    private sealed class CacheEntry(string fingerprint, CacheEntry replaced)
    {
        private readonly FinishedPlan previous = replaced?.Latest;
        private Task predecessor = replaced?.RunningBuild;

        public string Fingerprint { get; } = fingerprint;
        public Lazy<Task<RecommendationPlan>> Build { get; set; }
        /// <summary>The finished plan of this entry, null while it is being built or when it failed.</summary>
        public FinishedPlan Completed { get; set; }
        public volatile bool Invalidated;

        /// <summary>This entry's plan, or the one it replaced while it is still being built.</summary>
        public FinishedPlan Latest => Build.IsValueCreated && Build.Value.IsCompletedSuccessfully ? Completed : previous;

        private Task RunningBuild => Build.IsValueCreated && !Build.Value.IsCompleted ? Build.Value : null;

        /// <summary>Completes when the replaced build has finished, whatever its outcome; then forgets it.</summary>
        public async Task AfterPredecessor()
        {
            if (predecessor != null)
                await predecessor.ContinueWith(_ => { }, TaskScheduler.Default);
            predecessor = null;
        }
    }

    private sealed record ProviderRun(List<Recommendation> Items, RecommendationProviderStatus Status)
    {
        public static ProviderRun Ok(IRecommendationProvider provider, List<Recommendation> items, long ms)
            => new(items, StatusOf(provider, ProviderStates.Ok, null, ms));

        public static ProviderRun Without(IRecommendationProvider provider, string state, string error, long ms)
            => new([], StatusOf(provider, state, error, ms));

        private static RecommendationProviderStatus StatusOf(IRecommendationProvider provider, string state, string error, long ms) => new()
        {
            Provider = Name(provider), Kinds = provider.Kinds.Select(k => k.Kind).ToList(), State = state, Error = error, DurationMs = ms
        };
    }
}
