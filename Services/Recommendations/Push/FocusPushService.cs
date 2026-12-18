using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Recommendations.Push;

/// <summary>
/// After the owning pod applied an update, re-evaluates the player's focus and tells the mod service when it changed
/// (WP3). Runs off the per-player update lock: an update only schedules a run, which waits <see cref="DebounceDelay"/>
/// so a burst of updates (chest open, inventory, scoreboard) coalesces into one evaluation on a copy of the newest
/// state. Only players whose mod read the focus within <see cref="ActiveWindow"/> are evaluated; everybody else costs a
/// dictionary lookup per update and one Redis read per <see cref="InactiveCacheFor"/>. Disposing (at shutdown) cancels
/// the waiting and running evaluations.
/// </summary>
public class FocusPushService : IDisposable
{
    private static readonly Prometheus.Counter Runs = Prometheus.Metrics.CreateCounter("sky_playerstate_focus_push",
        "Focus re-evaluations after updates, by result (published, unchanged, inactive, check_failed, nobody_listening, not_sent, failed).",
        new Prometheus.CounterConfiguration { LabelNames = ["result"] });

    private readonly RecommendationFocusService focus;
    private readonly IFocusSessionStore sessions;
    private readonly IModUserPublisher publisher;
    private readonly TimeProvider time;
    private readonly ILogger<FocusPushService> logger;
    private readonly Dictionary<Guid, Pending> pending = new();
    private readonly Dictionary<Guid, DateTime> inactiveUntil = new();
    private readonly Dictionary<Guid, DateTime> rechecks = new();
    private readonly CancellationTokenSource stopping = new();
    private DateTime nextSweepAt;
    private int checkFailures;

    public FocusPushService(RecommendationFocusService focus, IFocusSessionStore sessions, IModUserPublisher publisher,
        TimeProvider time, ILogger<FocusPushService> logger)
    {
        this.focus = focus;
        this.sessions = sessions;
        this.publisher = publisher;
        this.time = time;
        this.logger = logger;
        if (!publisher.Enabled)
            logger.LogInformation("Advisor focus push is off: {Key} is not set", RedisFocusPublisher.HostKey);
    }

    /// <summary>Wait after the first update of a burst before the evaluation runs.</summary>
    public TimeSpan DebounceDelay { get; set; } = TimeSpan.FromMilliseconds(400);
    /// <summary>A focus read by the mod within this window marks the session active.</summary>
    public TimeSpan ActiveWindow { get; set; } = FocusSessionRules.ActiveWindow;
    /// <summary>How long "no active session" is remembered in memory before Redis is asked again.</summary>
    /// <remarks>Also the longest wait before pushes start after an opt-in; the mod's first focus GET draws meanwhile.</remarks>
    public TimeSpan InactiveCacheFor { get; set; } = TimeSpan.FromSeconds(60);
    /// <summary>Budget of one evaluation including the state copy and the publish.</summary>
    public TimeSpan RunTimeout { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>Budget of the "is the session active" read on the state Redis.</summary>
    public TimeSpan CheckTimeout { get; set; } = TimeSpan.FromSeconds(1);
    /// <summary>How long the run waits for the per-player lock to copy the state.</summary>
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Called after an update was applied to the real state, outside its lock. Updates without a user id, the
    /// anonymous states and players without a uuid never push.
    /// </summary>
    public void OnApplied(UpdateMessage msg, StateObject state)
    {
        if (!publisher.Enabled || stopping.IsCancellationRequested || !IsPushable(msg, state))
            return;
        var uuid = state.McInfo.Uuid;
        if (IsKnownInactive(uuid))
            return;
        Schedule(new PushTarget(state.PlayerId, uuid, msg.UserId, state));
    }

    internal static bool IsPushable(UpdateMessage msg, StateObject state)
        => !string.IsNullOrWhiteSpace(msg?.UserId) && state != null && !StateObject.IsAnonymous(state.PlayerId)
            && (state.McInfo?.Uuid ?? Guid.Empty) != Guid.Empty;

    /// <summary>Completes when every scheduled run finished (tests).</summary>
    internal async Task Drain()
    {
        while (true)
        {
            Task[] running;
            lock (pending)
                running = pending.Values.Select(p => p.Run).Where(t => t != null).ToArray();
            if (running.Length == 0)
                return;
            await Task.WhenAll(running);
        }
    }

    private bool IsKnownInactive(Guid uuid)
    {
        lock (inactiveUntil)
            return inactiveUntil.TryGetValue(uuid, out var until) && until > Now;
    }

    private void MarkInactive(Guid uuid)
    {
        lock (inactiveUntil)
        {
            SweepIfDue();
            inactiveUntil[uuid] = Now + InactiveCacheFor;
        }
    }

    /// <summary>Planned rechecks (tests).</summary>
    internal int RecheckCount
    {
        get { lock (rechecks) return rechecks.Count; }
    }

    /// <summary>Sweeps (tests).</summary>
    internal int Sweeps { get; private set; }

    /// <summary>Entries in the inactive cache (tests).</summary>
    internal int InactiveCount
    {
        get { lock (inactiveUntil) return inactiveUntil.Count; }
    }

    /// <summary>
    /// Drops expired entries at most once per <see cref="InactiveCacheFor"/>, so the cache holds only players seen
    /// within about two windows and a large cache is not scanned on every insert under the lock updates take.
    /// </summary>
    private void SweepIfDue()
    {
        if (Now < nextSweepAt)
            return;
        nextSweepAt = Now + InactiveCacheFor;
        Sweeps++;
        foreach (var key in inactiveUntil.Where(e => e.Value <= Now).Select(e => e.Key).ToList())
            inactiveUntil.Remove(key);
    }

    /// <summary>
    /// One run per player at a time; updates during the delay or the run are picked up by it or by one follow-up run.
    /// A recheck (<paramref name="isRecheck"/>) carries an older state copy, so it never replaces a pending run's target.
    /// </summary>
    private void Schedule(PushTarget target, bool isRecheck = false)
    {
        lock (pending)
        {
            if (pending.TryGetValue(target.Uuid, out var existing))
            {
                if (!isRecheck)
                    existing.Target = target;
                existing.Dirty = true;
                return;
            }
            var entry = new Pending { Target = target };
            pending[target.Uuid] = entry;
            entry.Run = Task.Run(() => RunWhileDirty(target.Uuid, entry));
        }
    }

    private async Task RunWhileDirty(Guid uuid, Pending entry)
    {
        try
        {
            do
            {
                await Task.Delay(DebounceDelay, stopping.Token);
                await RunSafely(TakeTarget(entry));
            } while (ShouldRunAgain(uuid, entry));
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        finally
        {
            Release(uuid, entry);
        }
    }

    private void Release(Guid uuid, Pending entry)
    {
        lock (pending)
            if (pending.TryGetValue(uuid, out var current) && current == entry)
                pending.Remove(uuid);
    }

    private PushTarget TakeTarget(Pending entry)
    {
        lock (pending)
        {
            entry.Dirty = false;
            return entry.Target;
        }
    }

    /// <summary>
    /// Updates during the run ask for one more, unless the run found the session inactive (no second read). Decided
    /// and released under the same lock, so an update arriving right now is never dropped.
    /// </summary>
    private bool ShouldRunAgain(Guid uuid, Pending entry)
    {
        lock (pending)
        {
            if (entry.Dirty && !IsKnownInactive(uuid) && !stopping.IsCancellationRequested)
                return true;
            pending.Remove(uuid);
            return false;
        }
    }

    private async Task RunSafely(PushTarget target)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        cts.CancelAfter(RunTimeout);
        try
        {
            var (result, refreshAt) = await Push(target, cts.Token);
            Runs.WithLabels(result).Inc();
            ScheduleRecheck(target, refreshAt);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Runs.WithLabels("failed").Inc();
            logger.LogWarning(e, "focus push failed for {Player}", target.PlayerName);
        }
    }

    /// <summary>Cancels waiting and running evaluations; the token source stays undisposed so late callers never throw.</summary>
    public void Dispose() => stopping.Cancel();

    private async Task<(string Result, DateTime? RefreshAt)> Push(PushTarget target, CancellationToken ct)
    {
        var (result, publication) = await Republished(target, ct);
        return (result, publication?.RefreshAt);
    }

    /// <summary>
    /// The focus asked to be evaluated again at <paramref name="at"/> (a throttled read ends): nothing else would run then when the
    /// evaluation found no visible change, as the mod only learns of a refresh time from a changed snapshot. One pending recheck per player.
    /// </summary>
    /// <remarks>
    /// Only times within <see cref="ActiveWindow"/> are kept: a recheck holds the state copy, and a later one (a forge craft
    /// ending in days) would keep an evicted state alive although the session counts as inactive by then; the mod's next
    /// focus GET evaluates afresh anyway. The cap also keeps the delay far below <see cref="Task.Delay(TimeSpan)"/>'s limit.
    /// </remarks>
    private void ScheduleRecheck(PushTarget target, DateTime? at)
    {
        if (at == null || at <= Now || at > Now + ActiveWindow || stopping.IsCancellationRequested)
            return;
        var due = Max(at.Value, Now + MinRecheckSpacing);
        lock (rechecks)
        {
            if (rechecks.TryGetValue(target.Uuid, out var planned) && planned > Now && planned <= due)
                return;
            rechecks[target.Uuid] = due;
        }
        _ = Task.Run(() => RecheckAt(target, due));
    }

    private async Task RecheckAt(PushTarget target, DateTime at)
    {
        try
        {
            await Task.Delay(TimeSpan.FromTicks(Math.Max(0, (at - Now).Ticks)), time, stopping.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!TakeRecheck(target.Uuid, at) || IsKnownInactive(target.Uuid))
            return;
        Schedule(target, isRecheck: true);
    }

    /// <summary>False when an earlier recheck replaced this one: only the planned one runs.</summary>
    private bool TakeRecheck(Guid uuid, DateTime at)
    {
        lock (rechecks)
        {
            if (!rechecks.TryGetValue(uuid, out var planned) || planned != at)
                return false;
            rechecks.Remove(uuid);
            return true;
        }
    }

    /// <summary>A refresh time that keeps landing just ahead must not turn rechecks into a tight loop.</summary>
    private static readonly TimeSpan MinRecheckSpacing = TimeSpan.FromSeconds(1);

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private async Task<(string Result, FocusPublication Publication)> Republished(PushTarget target, CancellationToken ct)
    {
        var active = await IsActive(target.Uuid, ct);
        if (active != true)
        {
            MarkInactive(target.Uuid);
            return (active == null ? "check_failed" : "inactive", null);
        }
        var copy = await CopyOf(target.State, ct);
        var publication = await focus.Republish(target.PlayerName, copy, ct);
        if (publication?.Changed != true)
            return ("unchanged", publication);
        var receivers = await publisher.PublishFocusChanged(target.UserId, target.Uuid, publication.Snapshot.Revision);
        if (receivers == null)
            return ("not_sent", publication);
        if (receivers > 0)
            return ("published", publication);
        MarkInactive(target.Uuid);
        return ("nobody_listening", publication);
    }

    /// <summary>
    /// Null when the state Redis could not answer in time: the caller treats that as inactive for
    /// <see cref="InactiveCacheFor"/>, so an outage costs one read per player and minute, not one per update.
    /// </summary>
    private async Task<bool?> IsActive(Guid uuid, CancellationToken ct)
    {
        try
        {
            var read = await sessions.LastRead(uuid).WaitAsync(CheckTimeout, ct);
            CheckSucceeded();
            return read != null && Now - read.Value <= ActiveWindow;
        }
        catch (Exception e) when (!stopping.IsCancellationRequested)
        {
            CheckFailed(e);
            return null;
        }
    }

    private void CheckSucceeded()
    {
        if (Interlocked.Exchange(ref checkFailures, 0) > 0)
            logger.LogInformation("focus session checks work again");
    }

    /// <summary>One warning per failure streak, not one per player.</summary>
    private void CheckFailed(Exception e)
    {
        if (Interlocked.Increment(ref checkFailures) == 1)
            logger.LogWarning(e, "focus session check failed, skipping pushes for the affected players for {Pause}", InactiveCacheFor);
    }

    /// <summary>A copy taken under the per-player lock, held only for the copy, so providers never see a state mid-update.</summary>
    private async Task<StateObject> CopyOf(StateObject live, CancellationToken ct)
    {
        if (!await live.Lock.WaitAsync(LockTimeout, ct))
            throw new TimeoutException("the player state stayed locked");
        try
        {
            return new StateObject(live);
        }
        finally
        {
            live.Lock.Release();
        }
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private sealed record PushTarget(string PlayerName, Guid Uuid, string UserId, StateObject State);

    private sealed class Pending
    {
        public PushTarget Target;
        public bool Dirty;
        public Task Run;
    }
}
