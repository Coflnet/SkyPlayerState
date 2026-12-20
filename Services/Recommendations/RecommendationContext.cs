using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Services.Gear;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Runs tasks for one player against its lazily built <see cref="TaskParams"/>.</summary>
public interface IRecommendationTaskSource
{
    Task<TaskParams> Parameters();
    Task<TaskResult> Execute(string registryName);
    Task<IReadOnlyList<TaskResult>> ExecuteAll();
}

/// <summary>
/// Everything a provider may look at, built once per evaluation and shared by all providers. Task access is lazy
/// and memoised; in the focus scope there is no task source, so <see cref="TaskParams"/> and <see cref="Task"/>
/// return null and <see cref="AllTasks"/> an empty list.
/// </summary>
public sealed class RecommendationContext
{
    private readonly TaskMemo memo;
    private readonly bool taskListAllowed;

    public RecommendationContext(string playerName, StateObject state, DateTime now, RecommendationPreferences preferences,
        Dictionary<string, long> prices, IRecommendationTaskSource taskSource, Dictionary<string, long>? buyPrices = null)
        : this(playerName, state, now, preferences, prices, new TaskMemo(taskSource), true, buyPrices)
    {
    }

    private RecommendationContext(string playerName, StateObject state, DateTime now, RecommendationPreferences preferences,
        Dictionary<string, long> prices, TaskMemo memo, bool taskListAllowed, Dictionary<string, long>? buyPrices)
    {
        BuyPrices = buyPrices ?? new Dictionary<string, long>();
        PlayerName = playerName;
        State = state;
        Now = now;
        Preferences = preferences ?? new RecommendationPreferences();
        Prices = prices ?? new Dictionary<string, long>();
        this.memo = memo;
        this.taskListAllowed = taskListAllowed;
    }

    /// <summary>The state key (Minecraft name).</summary>
    public string PlayerName { get; }
    public Guid PlayerUuid => State?.McInfo?.Uuid ?? Guid.Empty;
    public Guid ProfileId => State?.ExtractedInfo?.CurrentProfileId ?? Guid.Empty;
    /// <summary>Read only, may be null.</summary>
    public StateObject State { get; }
    public ExtractedInfo Info => State?.ExtractedInfo;
    private Dictionary<string, int>? inventory;
    internal IReadOnlyDictionary<string, int> Inventory => inventory ??= PassiveSlotSteps.InventoryCounts(State);
    public DateTime Now { get; }
    /// <summary>Null when unknown (the task parameters would assume 1,000,000,000).</summary>
    public long? Purse => PlayerTaskContext.PurseOf(State);
    /// <summary>When a logged-in sender first wrote this state; input seen before it may come from anyone.</summary>
    public DateTime? AuthenticatedSince => State?.AuthenticatedSince;
    public RecommendationPreferences Preferences { get; }
    /// <summary>Cached clean prices.</summary>
    public Dictionary<string, long> Prices { get; }
    /// <summary>
    /// Instant-buy price of every bazaar product (key present = it is a bazaar product), 0 when it has no buy offer.
    /// Same fetch and cache as <see cref="Prices"/>, no extra call. Empty when the bazaar data is unavailable.
    /// </summary>
    public Dictionary<string, long> BuyPrices { get; }
    /// <summary>False in the focus scope.</summary>
    public bool HasTasks => memo.Source != null;
    /// <summary>The preferences could not be read; <see cref="Preferences"/> is a last-known copy or empty.</summary>
    public bool PreferencesDegraded { get; init; }
    /// <summary>
    /// <see cref="EventStates.Fingerprint"/> when the context was built: the task values include the bonuses of the events
    /// running now, so a cached plan is only reused while they still run. Empty when unknown.
    /// </summary>
    public string EventFingerprint { get; init; } = "";

    /// <summary>
    /// State, uuid and preferences were all read. A plan built from anything less must not be cached: it would
    /// keep showing hidden kinds or scans for data the player has.
    /// </summary>
    public bool IsComplete => State != null && PlayerUuid != Guid.Empty && !PreferencesDegraded;

    /// <summary>Lazy: history, estimates, profile (seconds). Null in the focus scope.</summary>
    public Task<TaskParams> TaskParams()
        => memo.Source == null ? System.Threading.Tasks.Task.FromResult<TaskParams>(null) : memo.Source.Parameters();

    /// <summary>One task's result, memoised. Null in the focus scope or for an unknown task.</summary>
    public Task<TaskResult> Task(string registryName) => memo.Task(registryName);

    /// <summary>Every public task's result, memoised. Only providers of a <see cref="RecommendationKindInfo.NeedsTaskList"/> kind may call it.</summary>
    public Task<IReadOnlyList<TaskResult>> AllTasks()
    {
        if (!taskListAllowed)
            throw new InvalidOperationException("Only providers with a NeedsTaskList kind may run every task");
        return memo.AllTasks();
    }

    /// <summary>Share the same shortlist and order checks across task, companion and upgrade providers.</summary>
    internal Task<List<ActiveTaskProvider.Candidate>> ActiveTasks()
    {
        if (!taskListAllowed)
            throw new InvalidOperationException("Only task-list providers may rank active tasks");
        lock (memo)
            return memo.Active ??= ActiveTaskProvider.Candidates(this);
    }

    /// <summary>True when the input was seen before the first login, so an anonymous session may have written it.</summary>
    public bool IsStale(DateTime seenAt) => AuthenticatedSince != null && seenAt < AuthenticatedSince;

    internal List<ExtractedInfo.PetState>? CurrentProfilePets =>
        ReceivedAtGuard.CurrentProfileReadingAt(State, ReceivedAtGuard.ProfilePets) is { } seen && !IsStale(seen) ? Info.Pets : null;

    internal GearPet? CurrentProfileLivePet =>
        ReceivedAtGuard.CurrentProfileReadingAt(State, ReceivedAtGuard.LivePet) is { } seen && !IsStale(seen)
        && Now - seen <= GearObservationBuilder.PetMaxAge ? Info.LivePet : null;

    /// <summary>The <see cref="DataStates"/> value of an input with a timestamp.</summary>
    public string DataStateOf(DateTime seenAt) => IsStale(seenAt) ? DataStates.Stale : DataStates.Fresh;

    /// <summary>Keeps the first visible items up to the limit, plus preceding hidden items for the plan's suppressed list.</summary>
    internal IEnumerable<T> TakeVisible<T>(IEnumerable<T> ordered, string kind, Func<T, string> id, int limit)
    {
        foreach (var item in ordered)
        {
            if (Preferences.ItemSuppression(kind, id(item), Now) == null)
                limit--;
            yield return item;
            if (limit == 0)
                yield break;
        }
    }

    /// <summary>The same context with <see cref="AllTasks"/> allowed or not; the memo is shared.</summary>
    internal RecommendationContext WithTaskList(bool allowed)
        => new(PlayerName, State, Now, Preferences, Prices, memo, allowed, BuyPrices)
        {
            PreferencesDegraded = PreferencesDegraded,
            EventFingerprint = EventFingerprint
        };

    /// <summary>
    /// The focus scope of this context: same state, preferences and prices, but no task source, so nothing can
    /// build <see cref="TaskParams"/>.
    /// </summary>
    public RecommendationContext WithoutTasks()
        => new(PlayerName, State, Now, Preferences, Prices, new TaskMemo(null), true, BuyPrices)
        {
            PreferencesDegraded = PreferencesDegraded,
            EventFingerprint = EventFingerprint
        };

    /// <summary>Shares task results between all providers of one evaluation.</summary>
    private sealed class TaskMemo(IRecommendationTaskSource source)
    {
        private readonly ConcurrentDictionary<string, Lazy<Task<TaskResult>>> single = new(StringComparer.OrdinalIgnoreCase);
        private readonly Lazy<Task<IReadOnlyList<TaskResult>>> all =
            new(() => source?.ExecuteAll() ?? System.Threading.Tasks.Task.FromResult<IReadOnlyList<TaskResult>>([]), LazyThreadSafetyMode.ExecutionAndPublication);

        public Task<List<ActiveTaskProvider.Candidate>>? Active { get; set; }
        public IRecommendationTaskSource Source => source;

        public Task<TaskResult> Task(string name)
        {
            if (source == null)
                return System.Threading.Tasks.Task.FromResult<TaskResult>(null);
            return single.GetOrAdd(name, n => new Lazy<Task<TaskResult>>(() => source.Execute(n), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        }

        public Task<IReadOnlyList<TaskResult>> AllTasks() => all.Value;
    }
}
