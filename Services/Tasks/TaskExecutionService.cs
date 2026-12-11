using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Items.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.Core;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Builds <see cref="TaskParams"/> from local state and runs every registered task's
/// <see cref="ProfitTask.Execute"/> for one player, entirely in-process - the port of what
/// SkyModCommands' TaskCommand.BuildParameters/TaskService.ExecuteAll and
/// Controllers/TaskController.GetTaskResults used to do over HTTP against this same service.
/// Server side, <see cref="TaskParams.ServerEstimates"/> (via <see cref="TaskEstimator"/>) is
/// computed in-process instead of round tripping through this service's own REST API.
/// </summary>
public class TaskExecutionService
{
    private readonly IPersistenceService persistence;
    private readonly TrackedProfitService profitService;
    private readonly TaskPriceService priceService;
    private readonly TaskEstimator estimator;
    private readonly CurrentMayorService mayorService;
    private readonly TaskRegistry registry;
    private readonly IItemsApi itemsApi;
    private readonly IServiceProvider serviceProvider;
    private readonly ILogger<TaskExecutionService> logger;

    private static readonly TimeSpan NamesCacheDuration = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan OptionalReadTimeout = TimeSpan.FromSeconds(2);
    /// <summary>
    /// Guard for the player-specific reads in <see cref="LoadStateAndHistory"/> and
    /// <see cref="BuildParameters"/> (state, history, mayor) - mirrors the ~1s guard
    /// <see cref="Controllers.TaskController.GetEstimates"/> already applies to its own state read.
    /// </summary>
    private static readonly TimeSpan PlayerDataReadTimeout = TimeSpan.FromSeconds(1);
    /// <summary>Guard for <see cref="TaskEstimator.EstimateAll"/>, which computes every registered task.</summary>
    private static readonly TimeSpan EstimatesReadTimeout = TimeSpan.FromSeconds(5);
    private Dictionary<string, string> cachedNames;
    private DateTime namesFetchedAt = DateTime.MinValue;
    private readonly SemaphoreSlim namesRefreshLock = new(1, 1);

    public TaskExecutionService(IPersistenceService persistence, TrackedProfitService profitService,
        TaskPriceService priceService, TaskEstimator estimator, CurrentMayorService mayorService,
        TaskRegistry registry, IItemsApi itemsApi, IServiceProvider serviceProvider,
        ILogger<TaskExecutionService> logger)
    {
        this.persistence = persistence;
        this.profitService = profitService;
        this.priceService = priceService;
        this.estimator = estimator;
        this.mayorService = mayorService;
        this.registry = registry;
        this.itemsApi = itemsApi;
        this.serviceProvider = serviceProvider;
        this.logger = logger;
    }

    /// <summary>
    /// Executes every registered task for <paramref name="playerId"/> and returns all results,
    /// best profit/hour first (accessible tasks before inaccessible ones).
    /// </summary>
    public async Task<List<TaskResult>> ExecuteAll(string playerId, CancellationToken cancellationToken = default)
    {
        var parameters = await BuildParameters(playerId, cancellationToken);
        return await ExecuteAll(parameters);
    }

    /// <summary>
    /// Core loop: runs every registered task against an already-built <see cref="TaskParams"/> and
    /// returns all results, best profit/hour first (accessible tasks before inaccessible ones). Split
    /// out from the <c>playerId</c> overload so it can be unit tested against a
    /// hand-built <see cref="TaskParams"/> without needing every upstream dependency (persistence,
    /// prices, estimator, ...) wired up.
    /// </summary>
    public async Task<List<TaskResult>> ExecuteAll(TaskParams parameters)
    {
        // hidden accounting tasks (see MethodTask.Hidden) are excluded from this player-facing
        // listing - ExecuteOne(name) below deliberately still returns them for debugging.
        var all = await Task.WhenAll(registry.PublicTasks.Select(task => ExecuteSafe(task, parameters)));
        return all
            .OrderBy(r => r.IsAccessible ? 0 : 1)
            .ThenByDescending(r => r.ProfitPerHour)
            .ToList();
    }

    /// <summary>
    /// Executes a single registered task (looked up the same way the classifier/estimator name
    /// tasks - <see cref="TaskRegistry.GetByName"/>) for <paramref name="playerId"/>. Returns null
    /// when no task is registered under that name.
    /// </summary>
    public async Task<TaskResult> ExecuteOne(string playerId, string taskName, CancellationToken cancellationToken = default)
    {
        var task = registry.GetByName(taskName);
        if (task == null)
            return null;
        var parameters = await BuildParameters(playerId, cancellationToken);
        return await ExecuteSafe(task, parameters);
    }

    /// <summary>Same lookup/execute as the <c>playerId</c> overload, against an already-built <see cref="TaskParams"/>.</summary>
    public Task<TaskResult> ExecuteOne(TaskParams parameters, string taskName)
    {
        var task = registry.GetByName(taskName);
        return task == null ? Task.FromResult<TaskResult>(null) : ExecuteSafe(task, parameters);
    }

    private static async Task<TaskResult> ExecuteSafe(ProfitTask task, TaskParams parameters)
    {
        try
        {
            var result = await task.ExecuteWithRequirements(parameters);
            result.Name ??= task.Name;
            // additive gear ownership info, never affects profit/sorting/accessibility
            GearOwnership.Annotate(result, parameters);
            return result;
        }
        catch (Exception e)
        {
            return new TaskResult
            {
                ProfitPerHour = 0,
                Name = task.Name,
                Message = $"Error calculating {task.Name}",
                Details = e.ToString()
            };
        }
    }

    /// <summary>
    /// Loads only the player state and defers everything slow (history, estimates, owned items, profile, prices,
    /// mayor) to <see cref="PlayerTaskContext.Parameters"/>, which builds the <see cref="TaskParams"/> on first use
    /// and memoises it. Callers that can answer from state alone (the recommendation focus scope) never pay for it.
    /// </summary>
    public async Task<PlayerTaskContext> BuildContext(string playerId, CancellationToken cancellationToken = default)
        => ContextFor(playerId, await LoadState(playerId, cancellationToken), cancellationToken);

    /// <summary>Like <see cref="BuildContext"/> for a state the caller already read; reads nothing itself.</summary>
    public PlayerTaskContext ContextFor(string playerId, StateObject state, CancellationToken cancellationToken = default)
        => new(playerId, state, () => BuildParameters(playerId, state, StartSharedReads(playerId, cancellationToken), cancellationToken));

    private async Task<TaskParams> BuildParameters(string playerId, CancellationToken cancellationToken)
    {
        // the shared reads start before the state read so they run in parallel with it, as before
        var shared = StartSharedReads(playerId, cancellationToken);
        var state = await LoadState(playerId, cancellationToken);
        return await BuildParameters(playerId, state, shared, cancellationToken);
    }

    /// <summary>Reads that do not depend on the player: prices, bazaar prices, item names and the mayor.</summary>
    private sealed record SharedReads(Task<Dictionary<string, double>> Prices, Task<List<Coflnet.Sky.Bazaar.Client.Model.ItemPrice>> BazaarPrices,
        Task<Dictionary<string, string>> Names, Task<MayorSnapshot> Mayor);

    private SharedReads StartSharedReads(string playerId, CancellationToken cancellationToken)
    {
        var pricesTask = priceService.GetPrices(cancellationToken);
        var bazaarPricesTask = priceService.GetBazaarPrices(cancellationToken);
        var namesTask = GetNames(cancellationToken);
        // GetCurrentMayorSnapshot neither times out nor honours a cancellation token internally (it only
        // guards against the mayor API returning an error, not against it hanging) - guard it here
        // the same way as the state/history reads below instead of letting a stuck mayor API call
        // hang the whole request.
        var mayorTask = LoadOptional(() => mayorService.GetCurrentMayorSnapshot(), (MayorSnapshot)null,
            "current mayor", playerId, PlayerDataReadTimeout, cancellationToken);
        return new SharedReads(pricesTask, bazaarPricesTask, namesTask, mayorTask);
    }

    private async Task<TaskParams> BuildParameters(string playerId, StateObject state, SharedReads shared,
        CancellationToken cancellationToken)
    {
        // State is keyed by name and history by uuid (see LoadStateAndHistory), so history can only
        // be requested once the state (and thus the uuid to resolve it from) has loaded - it cannot
        // be kicked off eagerly alongside the shared reads.
        var resolvedId = ResolveId(state, playerId);
        var (history, ownedTags, ownedIncomplete, snapshot) = await LoadPlayerReads(state, resolvedId, cancellationToken);

        var prices = await shared.Prices;
        var bazaarPrices = await shared.BazaarPrices;
        var names = await shared.Names;
        var mayor = await shared.Mayor;

        var locationProfit = history
            .Where(p => p.EndTime - p.StartTime < TimeSpan.FromHours(1))
            .GroupBy(p => p.Location)
            .ToDictionary(g => g.Key, g => g.ToArray());

        // Stat aware, saturation adjusted estimates - this is the community tier, computed
        // in-process instead of over this service's own REST api (see GetEstimates). Guarded like
        // the reads above: EstimateAll already swallows failures in its own sub-fetches internally,
        // but this is a defense-in-depth backstop so a bug or an unexpectedly slow task estimate
        // cannot fail/hang the whole /results request - callers degrade to formula/no-data tasks
        // instead (see MethodTask.Execute).
        var serverEstimates = await LoadOptional(() => estimator.EstimateAll(state, prices, cancellationToken),
            new List<TaskEstimate>(), "task estimates", resolvedId, EstimatesReadTimeout, cancellationToken);

        return new TaskParams
        {
            TestTime = DateTime.UtcNow,
            ExtractedInfo = state?.ExtractedInfo ?? new ExtractedInfo(),
            Formatter = new SimpleTaskFormatProvider(),
            Cache = new ConcurrentDictionary<Type, TaskParams.CalculationCache>(),
            CleanPrices = prices.ToDictionary(p => p.Key, p => (long)p.Value),
            BazaarPrices = bazaarPrices,
            Names = names,
            LocationProfit = locationProfit,
            MaxAvailableCoins = state?.ExtractedInfo?.Purse > 0 ? state.ExtractedInfo.Purse : 1_000_000_000,
            CurrentMayor = mayor?.Name,
            Mayor = mayor,
            // Superseded by ServerEstimates: unlike SkyModCommands' in-memory-only global averages
            // (reset on every restart, not shared across replicas), this service's TaskAggregateService
            // already persists community data in Cassandra and TaskEstimator blends it above.
            GlobalAverageDrops = null,
            ServerEstimates = serverEstimates.ToDictionary(e => e.TaskName, e => e, StringComparer.OrdinalIgnoreCase),
            ServiceProvider = serviceProvider,
            PlayerUuid = resolvedId,
            PlayerName = playerId,
            OwnedItemTags = ownedTags,
            OwnedItemsIncomplete = ownedIncomplete,
            ProfileSnapshot = snapshot
        };
    }

    /// <summary>
    /// The player's profile progression for the requirement check. Optional like the other reads: a missing
    /// service, a name instead of a uuid, a timeout or a failure yield null, which leaves requirements unknown
    /// (non blocking). A timed out download keeps running inside <see cref="ProfileSnapshotService"/> and is
    /// picked up by the next request.
    /// </summary>
    private async Task<PlayerProfileSnapshot> LoadProfileSnapshot(string uuid, Guid profileId, CancellationToken cancellationToken)
    {
        var service = serviceProvider?.GetService(typeof(ProfileSnapshotService)) as ProfileSnapshotService;
        if (service == null || !Guid.TryParse(uuid, out _))
            return null;
        return await LoadOptional(() => service.Get(uuid, profileId), (PlayerProfileSnapshot)null,
            "profile snapshot", uuid, OptionalReadTimeout, cancellationToken);
    }

    /// <summary>
    /// Builds the owned item tag set once per request (see <see cref="GearOwnership.BuildOwnedTags"/>).
    /// Null when there is no player state. The persisted storage containers (ender chest, backpacks)
    /// live in <see cref="StorageService"/> keyed by (player, active profile); when they cannot be read
    /// the set is flagged incomplete so absent items stay unknown instead of "missing".
    /// </summary>
    /// <summary>
    /// An empty list is what a failed or not yet uploaded storage looks like too, so only a non empty one lets absent items
    /// count as missing; otherwise they stay unknown.
    /// </summary>
    internal static bool StorageIsComplete(List<StorageService.StorageItem> items) => items is { Count: > 0 };

    internal sealed record PlayerReads(List<TrackedProfitService.Period> History, HashSet<string> OwnedTags, bool OwnedIncomplete,
        PlayerProfileSnapshot Snapshot);

    /// <summary>
    /// The player's history, owned tags and profile snapshot, read at the same time: they are independent, so the request waits
    /// for the slowest one instead of the sum. Each read keeps its own timeout and fallback.
    /// </summary>
    internal async Task<PlayerReads> LoadPlayerReads(StateObject state, string resolvedId, CancellationToken cancellationToken)
    {
        var historyTask = LoadHistory(resolvedId, cancellationToken);
        var ownedTask = LoadOwnedTags(state, cancellationToken);
        var snapshotTask = LoadProfileSnapshot(resolvedId, state?.ExtractedInfo?.CurrentProfileId ?? Guid.Empty, cancellationToken);
        await Task.WhenAll(historyTask, ownedTask, snapshotTask);
        var (owned, incomplete) = await ownedTask;
        return new PlayerReads(await historyTask, owned, incomplete, await snapshotTask);
    }

    private async Task<(HashSet<string> Owned, bool Incomplete)> LoadOwnedTags(StateObject state, CancellationToken cancellationToken)
    {
        if (state == null)
            return (null, false);
        var storage = serviceProvider?.GetService(typeof(StorageService)) as StorageService;
        var uuid = state.McInfo?.Uuid ?? Guid.Empty;
        var profile = state.Profiles?.FirstOrDefault()?.Uuid ?? Guid.Empty;
        // storage and the upgrade map are independent: both reads run at the same time
        var upgradeTask = LoadUpgradeBases(state, cancellationToken);
        var containers = await LoadContainers(state, storage, uuid, profile, cancellationToken);
        var incomplete = containers == null;
        var upgradeBases = await upgradeTask;
        return (GearOwnership.BuildOwnedTags(state, containers, upgradeBases), incomplete);
    }

    private async Task<List<IEnumerable<Models.Item>>> LoadContainers(StateObject state, StorageService storage, Guid uuid, Guid profile,
        CancellationToken cancellationToken)
    {
        if (storage == null || uuid == Guid.Empty || profile == Guid.Empty)
            return null;
        var items = await LoadOptional(() => storage.GetStorageItems(uuid, profile), (List<StorageService.StorageItem>)null,
            "player storage", state.PlayerId, PlayerDataReadTimeout, cancellationToken);
        if (!StorageIsComplete(items))
            return null;
        return items.Select(i => (IEnumerable<Models.Item>)i.Items).ToList();
    }

    /// <summary>Upgraded gear (Storm's Chestplate) counts as its base; without the map ownership works as before.</summary>
    private async Task<IReadOnlyDictionary<string, HashSet<string>>> LoadUpgradeBases(StateObject state, CancellationToken cancellationToken)
    {
        var upgrades = serviceProvider?.GetService(typeof(ItemUpgradeService)) as ItemUpgradeService;
        if (upgrades == null)
            return null;
        return await LoadOptional(() => upgrades.GetBases(cancellationToken), (IReadOnlyDictionary<string, HashSet<string>>)null,
            "item upgrade map", state.PlayerId, OptionalReadTimeout, cancellationToken);
    }

    /// <summary>
    /// Loads the player state (keyed by NAME - see <see cref="IPersistenceService.GetStateObject"/>)
    /// and the tracked profit history (keyed by UUID - see
    /// <see cref="TrackedProfitService.GetHistoryForPlayer"/>) for one player, resolving the id used
    /// for the history lookup (and <see cref="TaskParams.PlayerUuid"/>) from the loaded state's
    /// <see cref="McInfo.Uuid"/> rather than reusing <paramref name="playerId"/> for both - state and
    /// history are keyed differently, so using the same id for both (as this used to) leaves the
    /// state lookup fine but silently queries history under the wrong id whenever the two differ.
    /// <paramref name="playerId"/> is normally the player's name (matching how every caller - both
    /// SkyModCommands' TaskClaimCommand and the update pipeline itself - identifies players). Called
    /// with a uuid instead (the shape SkyModCommands' task commands used to send), the state lookup
    /// still runs (there is no uuid-&gt;state path to prefer instead - see <see cref="PersistenceService"/>
    /// - so it comes back empty), and that same uuid is used directly for history/PlayerUuid since
    /// the empty state carries none of its own. Exposed (not private) so
    /// <c>TaskExecutionService.Tests.cs</c> can verify this resolution against a mocked
    /// <see cref="IPersistenceService"/>/<see cref="TrackedProfitService"/> without needing the
    /// prices/estimator/mayor dependencies <see cref="BuildParameters"/> also wires up.
    /// </summary>
    internal async Task<(StateObject State, List<TrackedProfitService.Period> History, string ResolvedId)> LoadStateAndHistory(
        string playerId, CancellationToken cancellationToken)
    {
        // Guarded like TaskController.GetEstimates/LoadState: a thrown or hanging read must not
        // fail/hang the whole /results request - degrade to an empty ExtractedInfo (state) or empty
        // LocationProfit (history) instead. The call itself (not just the await) has to happen
        // inside LoadOptional's try, so a mock (or a real dependency) that throws synchronously is
        // caught the same as one that returns a faulted/never-completing task.
        var state = await LoadState(playerId, cancellationToken);
        var resolvedId = ResolveId(state, playerId);
        var history = await LoadHistory(resolvedId, cancellationToken);
        return (state, history, resolvedId);
    }

    private Task<StateObject> LoadState(string playerId, CancellationToken cancellationToken)
        => LoadOptional(() => persistence.GetStateObject(playerId), (StateObject)null,
            "player state", playerId, PlayerDataReadTimeout, cancellationToken);

    private Task<List<TrackedProfitService.Period>> LoadHistory(string resolvedId, CancellationToken cancellationToken)
        => LoadOptional(() => profitService.GetHistoryForPlayer(resolvedId, DateTime.UtcNow, 300),
            new List<TrackedProfitService.Period>(), "task history", resolvedId, PlayerDataReadTimeout, cancellationToken);

    /// <summary>The state's own uuid (dashless) when it has one, otherwise the id it was requested under.</summary>
    private static string ResolveId(StateObject state, string playerId)
        => state?.McInfo?.Uuid != null && state.McInfo.Uuid != Guid.Empty
            ? state.McInfo.Uuid.ToString("N") : playerId;

    /// <summary>
    /// Runs <paramref name="operation"/> with a bounded timeout, falling back to
    /// <paramref name="fallback"/> and logging a warning instead of throwing/hanging on a timeout or
    /// any other failure - honours <paramref name="cancellationToken"/> (a client disconnect still
    /// cancels the request rather than being swallowed as an optional-read failure). Mirrors the
    /// pattern already used by <see cref="Controllers.TaskController.LoadState"/> and
    /// <see cref="TaskEstimator.LoadPlayerStats"/>, generalized here since <see cref="BuildParameters"/>
    /// needs it for several independent optional reads (state, history, mayor, estimates).
    /// </summary>
    private async Task<T> LoadOptional<T>(Func<Task<T>> operation, T fallback, string name, string playerId,
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task<T> running = null;
        try
        {
            running = operation();
            return await running.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException e)
        {
            logger.LogWarning(e, "{name} timed out for {player}; continuing without it", name, playerId);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "{name} unavailable for {player}; continuing without it", name, playerId);
        }
        finally
        {
            ObserveIfRunning(running);
        }
        return fallback;
    }

    /// <summary>
    /// A read left running (timeout, or the request was cancelled) keeps going, e.g. as a cache fill; a later failure of
    /// it must not become an unobserved task exception. Anything not completed successfully is observed: a read that
    /// failed just after the check would otherwise slip through.
    /// </summary>
    internal static void ObserveIfRunning(Task running)
    {
        if (running is { IsCompletedSuccessfully: false })
            _ = running.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    private async Task<Dictionary<string, string>> GetNames(CancellationToken cancellationToken)
    {
        if (cachedNames != null && DateTime.UtcNow - namesFetchedAt < NamesCacheDuration)
            return cachedNames;
        if (!await namesRefreshLock.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken))
            return cachedNames ?? new();
        try
        {
            if (cachedNames != null && DateTime.UtcNow - namesFetchedAt < NamesCacheDuration)
                return cachedNames;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(OptionalReadTimeout);
            var names = await itemsApi.ItemNamesGetAsync(cancellationToken: cts.Token);
            cachedNames = names?.ToDictionary(i => i.Tag, i => i.Name) ?? new();
            namesFetchedAt = DateTime.UtcNow;
            return cachedNames;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            namesFetchedAt = DateTime.UtcNow - NamesCacheDuration + TimeSpan.FromSeconds(30);
            logger.LogWarning(e, "item names unavailable for task results, serving {count} stale/tags", cachedNames?.Count ?? 0);
            return cachedNames ?? new();
        }
        finally
        {
            namesRefreshLock.Release();
        }
    }
}
