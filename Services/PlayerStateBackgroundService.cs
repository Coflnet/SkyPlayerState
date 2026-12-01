using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using System.Linq;
using Microsoft.Extensions.Logging;
using Coflnet.Sky.PlayerState.Controllers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System;
using Newtonsoft.Json;
using Confluent.Kafka.Admin;
using Coflnet.Sky.PlayerState.Bazaar;
using System.Diagnostics;

namespace Coflnet.Sky.PlayerState.Services;

public interface IPlayerStateService
{
    public Task ExecuteInScope(Func<IServiceProvider, Task> todo);
    public void TryExecuteInScope(Func<IServiceProvider, Task> todo);
    public AsyncServiceScope CreateAsyncScope();
}

public class PlayerStateBackgroundService : BackgroundService, IPlayerStateService
{
    public IServiceScopeFactory scopeFactory { private set; get; }
    private IConfiguration config;
    private ILogger<PlayerStateBackgroundService> logger;
    private ILoggerFactory loggerFactory;
    private Prometheus.Counter consumeCount = Prometheus.Metrics.CreateCounter("sky_playerstate_conume", "How many messages were consumed");
    private Prometheus.Counter droppedCount = Prometheus.Metrics.CreateCounter("sky_playerstate_dropped", "How many messages were dropped after exhausting retries");
    private static readonly Prometheus.Gauge consumerLagSeconds = Prometheus.Metrics.CreateGauge(
        "sky_playerstate_consumer_lag_seconds",
        "Age in seconds of the oldest message in the current partition batch.",
        new Prometheus.GaugeConfiguration { LabelNames = new[] { "partition" } });
    private static readonly Prometheus.Gauge partitionLastCompleted = Prometheus.Metrics.CreateGauge(
        "sky_playerstate_partition_last_completed_timestamp_seconds",
        "Unix timestamp of the last fully processed partition batch.",
        new Prometheus.GaugeConfiguration { LabelNames = new[] { "partition" } });
    private static readonly Prometheus.Counter optionalHandlerFailedCount = Prometheus.Metrics.CreateCounter("sky_playerstate_optional_handler_failed", "How many times an optional handler threw and was skipped (state still saved), by handler.", new Prometheus.CounterConfiguration { LabelNames = new[] { "handler" } });
    private static readonly Prometheus.Histogram chainSeconds = Prometheus.Metrics.CreateHistogram(
        "sky_playerstate_batch_chain_seconds",
        "Wall time of each per-player update chain within a partition batch.",
        new Prometheus.HistogramConfiguration { Buckets = Prometheus.Histogram.ExponentialBuckets(0.01, 2, 12) });
    private static readonly Prometheus.Histogram chainUpdates = Prometheus.Metrics.CreateHistogram(
        "sky_playerstate_batch_chain_updates",
        "Number of updates in each per-player update chain within a partition batch.",
        new Prometheus.HistogramConfiguration { Buckets = Prometheus.Histogram.ExponentialBuckets(1, 2, 8) });
    private static readonly Prometheus.Gauge slowestChainSeconds = Prometheus.Metrics.CreateGauge(
        "sky_playerstate_batch_slowest_chain_seconds",
        "Duration of the slowest per-player update chain in the last batch of the partition.",
        new Prometheus.GaugeConfiguration { LabelNames = new[] { "partition" } });
    private static readonly TimeSpan staleUpdateThreshold = TimeSpan.FromMinutes(15);

    public ConcurrentDictionary<string, StateObject> States = new();
    private IPersistenceService persistenceService;
    private ActivitySource activitySource;
    private long nextStateCleanupTicks;
    private readonly ConcurrentDictionary<int, DateTime> revokedAt = new();

    /// <summary>The host's limit for stopping all services together, see Startup.</summary>
    internal static readonly TimeSpan HostShutdownTimeout = TimeSpan.FromSeconds(25);
    /// <summary>Stop waiting for late saves here, the rest of the 30s termination grace period is for cleanup.</summary>
    private static readonly TimeSpan FlushEnd = TimeSpan.FromSeconds(28);
    private static readonly TimeSpan LastAttempt = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan UnfinishedCheckInterval = TimeSpan.FromMilliseconds(100);
    private readonly TimeProvider time;
    private long? stopStartedAt;
    private volatile UpdateGate updateGate;

    private enum UpdateGate
    {
        Open,
        /// <summary>No update may start, started ones may finish including their retries. Needs a closed consumer.</summary>
        Closed,
        /// <summary>Running updates fail before their next handler, so their batch isn't committed.</summary>
        Sealed
    }

    private enum FlushResult { Saved, LockHeld, Interrupted, NotStarted, Failed, StillRunning }

    /// <param name="HostLimit">Saves started before it may take as long as they need.</param>
    /// <param name="NoNewSaves">No save may start after it.</param>
    /// <param name="LateSavesEnd">Ends the wait for saves started after <paramref name="HostLimit"/>.</param>
    private sealed record FlushLimits(CancellationToken HostLimit, CancellationToken NoNewSaves, Task LateSavesEnd);

    private sealed class UpdatesStoppedException() : Exception("Updates are stopped for shutdown, the batch is consumed again after the restart");

    private readonly ItemIdCache itemIdCache;
    /// <summary>
    /// Wait before each retry of a failed update, so a sub-second database blip doesn't burn every attempt.
    /// Configurable via UPDATE_RETRY_DELAYS_MS (comma separated milliseconds); one entry per retry.
    /// Kept far below the lag watchdog's 3 minute no-commit restart.
    /// </summary>
    private readonly TimeSpan[] retryDelays;

    private ConcurrentDictionary<UpdateMessage.UpdateKind, List<UpdateListener>> Handlers = new();

    public PlayerStateBackgroundService(
        IServiceScopeFactory scopeFactory, IConfiguration config, ILogger<PlayerStateBackgroundService> logger, IPersistenceService persistenceService, ActivitySource activitySource, ILoggerFactory loggerFactory, ItemIdCache? itemIdCache = null,
        TimeProvider? time = null, IHostApplicationLifetime? lifetime = null)
    {
        this.time = time ?? TimeProvider.System;
        lifetime?.ApplicationStopping.Register(MarkStopStarted);
        this.itemIdCache = itemIdCache ?? new ItemIdCache();
        this.scopeFactory = scopeFactory;
        this.config = config;
        this.logger = logger;
        this.loggerFactory = loggerFactory;
        retryDelays = ParseRetryDelays(config["UPDATE_RETRY_DELAYS_MS"], logger);
        AddHandler<SettingsListener>(UpdateMessage.UpdateKind.Setting);
        // handlers are executed in this order
        AddHandler<ChatHistoryUpdate>(UpdateMessage.UpdateKind.CHAT);
        AddHandler<CoinCounterListener>(UpdateMessage.UpdateKind.CHAT);
        AddHandler<PurchaseListener>(UpdateMessage.UpdateKind.CHAT);
        // Independent of CollectionListener's own scoreboard/inventory handling (parses purse itself
        // rather than relying on CollectionListener.HandleScoreboard's ExtractedInfo.Purse, and reads
        // ExtractedInfo.LastDungeonFloor which is only ever set by earlier ticks, never this one) -
        // registered early so its ordering relative to CollectionListener never matters either way.
        AddHandler<DungeonRewardListener>(UpdateMessage.UpdateKind.INVENTORY | UpdateMessage.UpdateKind.Scoreboard | UpdateMessage.UpdateKind.CHAT);
        AddHandler<ProfileSwitchListener>(UpdateMessage.UpdateKind.CHAT | UpdateMessage.UpdateKind.Tab);
        AddHandler<NucleusRunListener>(UpdateMessage.UpdateKind.CHAT);
        AddHandler<ProfileAndNameUpdate>(UpdateMessage.UpdateKind.CHAT | UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<BazaarOrderListener>(UpdateMessage.UpdateKind.CHAT);
        AddHandler<TradeLimitsUpdate>(UpdateMessage.UpdateKind.CHAT);
        AddHandler<KatChatListener>(UpdateMessage.UpdateKind.CHAT);
        AddHandler<AchievementListener>(UpdateMessage.UpdateKind.Achievement);
        AddHandler<TaskClaimListener>(UpdateMessage.UpdateKind.TaskClaim);


        AddHandler(new ItemIdAssignUpdate(this.itemIdCache), UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<InventoryChangeUpdate>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<AhBrowserListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<BazaarListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<RecentViewsUpdate>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<BoosterCookieExtractor>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<ActivePetListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<WornGearListener>(UpdateMessage.UpdateKind.INVENTORY);
        // after ActivePetListener (reads its pets) and before PlayerStatsListener (stores the tool held with the stats)
        AddHandler<GearSnapshotListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<PlayerStatsListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<RecipeUpdate>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<RngMeterUpdate>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<KatInventoryListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<ForgeListener>(UpdateMessage.UpdateKind.INVENTORY);

        AddHandler<HeartOfTheListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<HuntingListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<KuudraListener>(UpdateMessage.UpdateKind.INVENTORY | UpdateMessage.UpdateKind.Scoreboard);
        AddHandler<TabListUpdate>(UpdateMessage.UpdateKind.Tab);
        // before CollectionListener: a session flushed by this tab update already holds the sample
        AddHandler<TabStatsListener>(UpdateMessage.UpdateKind.Tab);
        AddHandler<CollectionListener>(UpdateMessage.UpdateKind.INVENTORY | UpdateMessage.UpdateKind.Scoreboard | UpdateMessage.UpdateKind.CHAT | UpdateMessage.UpdateKind.Tab);
        AddHandler<TradeDetect>(UpdateMessage.UpdateKind.INVENTORY | UpdateMessage.UpdateKind.CHAT);
        AddHandler<TradeInfoListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<ShensListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<SkillListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<StorageListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<AccessoryBagListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<AttributeMenuListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<MayorAuraListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<PlayerElectionListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<MythologicalRitualListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<BitListener>(UpdateMessage.UpdateKind.INVENTORY);
        AddHandler<MenuSamplerListener>(UpdateMessage.UpdateKind.INVENTORY);
        this.persistenceService = persistenceService;
        this.activitySource = activitySource;
    }

    private static readonly TimeSpan[] defaultRetryDelays = { TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5) };
    private const int maxRetries = 5;
    private static readonly TimeSpan maxRetryBudget = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Parses the configured retry delays; anything unparsable, negative, longer than <see cref="maxRetries"/>
    /// entries or summing past <see cref="maxRetryBudget"/> falls back to the default so a bad setting can
    /// neither block a partition forever nor approach the lag watchdog.
    /// </summary>
    private static TimeSpan[] ParseRetryDelays(string? configured, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return defaultRetryDelays;
        var parts = configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var delays = new List<TimeSpan>();
        foreach (var part in parts)
        {
            if (!int.TryParse(part, out var ms) || ms < 0)
                break;
            delays.Add(TimeSpan.FromMilliseconds(ms));
        }
        var valid = delays.Count == parts.Length && delays.Count <= maxRetries
            && delays.Aggregate(TimeSpan.Zero, (sum, d) => sum + d) <= maxRetryBudget;
        if (valid)
            return delays.ToArray();
        logger.LogWarning("Ignoring invalid UPDATE_RETRY_DELAYS_MS {value}, using the default retry delays", configured);
        return defaultRetryDelays;
    }

    private void AddHandler<T>(UpdateMessage.UpdateKind kinds = UpdateMessage.UpdateKind.UNKOWN) where T : UpdateListener
    {
        T handler;
        try
        {
            handler = Activator.CreateInstance<T>();
        }
        catch (System.Exception)
        {
            var scope = scopeFactory.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            // Try to resolve the listener from DI, otherwise create with ActivatorUtilities
            var resolved = sp.GetService(typeof(T));
            if (resolved != null)
                handler = (T)resolved;
            else
                handler = (T)ActivatorUtilities.CreateInstance(sp, typeof(T));
        }
        AddHandler(handler, kinds);
    }

    private void AddHandler<T>(T handler, UpdateMessage.UpdateKind kinds) where T : UpdateListener
    {
        handler.SetLogger(loggerFactory.CreateLogger(typeof(T)));
        foreach (var item in Enum.GetValues<UpdateMessage.UpdateKind>())
        {
            if (kinds != UpdateMessage.UpdateKind.UNKOWN && (item == UpdateMessage.UpdateKind.UNKOWN || !kinds.HasFlag(item)))
                continue;
            Handlers.GetOrAdd(item, k => new List<UpdateListener>()).Add(handler);
        }
    }
    /// <summary>
    /// Called by asp.net on startup
    /// </summary>
    /// <param name="stoppingToken">is canceled when the applications stops</param>
    /// <returns></returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("booting handlers");
        foreach (var item in Handlers.SelectMany(h => h.Value).GroupBy(h => h.GetType()).Select(g => g.First()))
        {
            await item.Load(stoppingToken);
        }
        logger.LogInformation("Initialized handlers, consuming");
        var consumerConfig = new ConsumerConfig(Kafka.KafkaCreator.GetClientConfig(config))
        {
            // 9 s let a short broker hiccup drop the whole assignment (2026-10-26 23:55); a crashed pod still hands off within 30 s
            SessionTimeoutMs = 30_000,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
            PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky,
            GroupId = config["KAFKA_GROUP_ID"]
        };
        await TestCassandraConnection();
        var batchSizePerPartition = config.GetValue("STATE_UPDATE_BATCH_SIZE_PER_PARTITION", 120);

        var stallMinutes = config.GetValue("STATE_UPDATE_PARTITION_STALL_MINUTES", 10.0);
        if (stallMinutes <= 0)
            stallMinutes = 10;
        var slowChainSeconds = config.GetValue("PLAYER_STATE_SLOW_CHAIN_SECONDS", 5.0);
        if (slowChainSeconds <= 0)
            slowChainSeconds = 5;
        logger.LogInformation("Consuming up to {batchSize} updates per partition batch", batchSizePerPartition);
        var backoff = new ConsumeBackoff();
        await ConsumeRetryLoop.RunAsync("player-state-updates", () => ConsumeBatches(consumerConfig, async (partition, batch) =>
        {
            var updates = batch.ToList();
            var now = DateTime.UtcNow;
            var oldestMessageLag = now - updates.Min(update => update.ReceivedAt);
            var newestMessageLag = now - updates.Max(update => update.ReceivedAt);
            consumerLagSeconds.WithLabels(partition.Partition.Value.ToString()).Set(Math.Max(0, oldestMessageLag.TotalSeconds));
            if (newestMessageLag > staleUpdateThreshold)
            {
                logger.LogWarning(
                    "Received stale batch of {count} messages from {partition} ({lagSeconds:F0}s behind); processing every update",
                    updates.Count, partition, newestMessageLag.TotalSeconds);
            }
            else
                logger.LogInformation("Consuming batch of {count} messages from {partition}", updates.Count, partition);
            using var span = activitySource.StartActivity("Batch", ActivityKind.Consumer);
            span?.SetTag("partition", partition.Partition.Value);
            // Await the whole partition batch so its offset is only committed (by the consumer,
            // after this returns) once every message has actually been processed.
            // Per-message failures are retried inside Update and dropped there after 3 attempts,
            // so a single failing/poison message no longer stalls or backs off the whole pipeline.
            var batchStarted = DateTime.UtcNow;
            await PrefetchItemIds(updates);
            var chains = await ProcessGrouped(updates, async update =>
            {
                await Update(update);
                consumeCount.Inc();
            }, batchSizePerPartition);
            ReportChains(chains, partition.Partition.Value, updates.Count, slowChainSeconds, logger, GetPlayerName);
            // a batch finishing after its partition was revoked/lost must not resurrect the series
            if (revokedAt.TryGetValue(partition.Partition.Value, out var revoked) && revoked >= batchStarted)
                return;
            partitionLastCompleted.WithLabels(partition.Partition.Value.ToString())
                .Set(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            // a state evicted while stopping would miss the flush
            if (!stoppingToken.IsCancellationRequested)
                KeepStateCountInCheck();
            backoff.Reset();
        }, stoppingToken, batchSizePerPartition,
            partitions =>
            {
                foreach (var partition in partitions)
                {
                    revokedAt[partition.Partition.Value] = DateTime.UtcNow;
                    consumerLagSeconds.RemoveLabelled(partition.Partition.Value.ToString());
                    partitionLastCompleted.RemoveLabelled(partition.Partition.Value.ToString());
                    slowestChainSeconds.RemoveLabelled(partition.Partition.Value.ToString());
                }
            },
            TimeSpan.FromMinutes(stallMinutes)), backoff, logger, stoppingToken, isFatal: IsPartitionStall);
        var retrieved = new UpdateMessage();
    }

    /// <summary>Overridden in tests to run the same consume loop with a fake consumer.</summary>
    protected virtual Task ConsumeBatches(ConsumerConfig consumerConfig, Func<TopicPartition, IEnumerable<UpdateMessage>, Task> action,
        CancellationToken stoppingToken, int batchSize, Action<IEnumerable<TopicPartition>> partitionsRevoked, TimeSpan stallTimeout)
        => Kafka.KafkaConsumer.ConsumePartitionedParallelBatch(consumerConfig, new string[] { config["TOPICS:STATE_UPDATE"]! }, action,
            stoppingToken, batchSize, partitionsRevoked: partitionsRevoked, partitionStallTimeout: stallTimeout);

    /// <summary>
    /// The consumer host throws this on a partition stall so the pod restarts (StopHost). Rebuilding in-process
    /// could leave a hung batch task holding a state lock, so it must not be retried.
    /// </summary>
    internal static bool IsPartitionStall(Exception e)
        => e is TimeoutException && e.Message.Contains("while lagging");

    /// <summary>
    /// Called by the host on shutdown (planned restarts are the common case). Stops the consumer, or
    /// blocks its updates if it doesn't stop in time, then saves every in-memory state. Otherwise
    /// changes that haven't reached their 8s save window would be lost on restart.
    /// All limits count from when the host began to stop, as services stopped earlier use the same time.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        MarkStopStarted();
        using var timeout = new CancellationTokenSource(TimeUntil(HostShutdownTimeout), time);
        using var hostLimit = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
        await base.StopAsync(hostLimit.Token);
        // a consumer that may still commit needs its running updates to fail, otherwise they can finish and be saved
        updateGate = IsConsumerClosed() ? UpdateGate.Closed : UpdateGate.Sealed;
        persistenceService.StopSavingUnfinishedStates();
        await FlushStates(hostLimit.Token);
    }

    /// <summary>
    /// Only the thread of a consume call commits, it closes its consumer before it ends, and the retry loop waits
    /// for that before it retries or ends. Batches can still run after that (stall, consume error), but not be
    /// committed. False when unsure.
    /// </summary>
    private bool IsConsumerClosed() => ExecuteTask is { IsCompleted: true };

    private void MarkStopStarted() => stopStartedAt ??= time.GetTimestamp();

    private TimeSpan TimeUntil(TimeSpan afterStopStarted)
    {
        var left = afterStopStarted - time.GetElapsedTime(stopStartedAt!.Value);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private async Task FlushStates(CancellationToken hostLimit)
    {
        // anonymous states and states that never loaded (no id yet) are never saved
        var states = States.Values.Where(state => !StateObject.IsAnonymous(state.PlayerId)).ToList();
        logger.LogInformation("Shutdown: flushing {count} in-memory player states to cassandra", states.Count);
        var started = time.GetTimestamp();
        using var noNewSaves = LimitNewSaves(hostLimit);
        var lateSavesEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limits = new FlushLimits(hostLimit, noNewSaves.Token, lateSavesEnd.Task);
        // bound concurrency so the flush burst doesn't overwhelm cassandra
        using var slots = new SemaphoreSlim(20);
        var saves = states.Select(state => FlushState(state, slots, limits)).ToList();
        await Task.WhenAny(Task.WhenAll(saves), Task.Delay(TimeUntil(FlushEnd), time));
        // has to come first: late saves that are no longer awaited free their slots for waiting ones
        noNewSaves.Cancel();
        lateSavesEnd.SetResult();
        LogFlush(await Task.WhenAll(saves), time.GetElapsedTime(started));
    }

    private CancellationTokenSource LimitNewSaves(CancellationToken hostLimit)
    {
        if (!hostLimit.IsCancellationRequested && TimeUntil(HostShutdownTimeout) >= LastAttempt)
            return CancellationTokenSource.CreateLinkedTokenSource(hostLimit);
        // the host's time is (nearly) used up: one short attempt within the grace period
        return new CancellationTokenSource(Min(LastAttempt, TimeUntil(FlushEnd)), time);
    }

    private void LogFlush(FlushResult[] results, TimeSpan elapsed)
    {
        int Count(FlushResult result) => results.Count(r => r == result);
        logger.LogInformation("Shutdown: {saved}/{total} states saved or unchanged, {locked} skipped (lock held), {interrupted} skipped (update interrupted), "
            + "{notStarted} not started in time, {failed} failed, {running} still running after {ms}ms",
            Count(FlushResult.Saved), results.Length, Count(FlushResult.LockHeld), Count(FlushResult.Interrupted),
            Count(FlushResult.NotStarted), Count(FlushResult.Failed), Count(FlushResult.StillRunning), (long)elapsed.TotalMilliseconds);
    }

    private async Task<FlushResult> FlushState(StateObject state, SemaphoreSlim slots, FlushLimits limits)
    {
        var result = FlushResult.NotStarted;
        try
        {
            do
                result = await TrySaveInSlot(state, slots, limits);
            while (await WaitToTryAgain(state, result, limits.NoNewSaves));
        }
        catch (OperationCanceledException e)
        {
            logger.LogError(e, "no time left to flush state for {playerId} on shutdown", state.PlayerId);
        }
        return result;
    }

    private async Task<FlushResult> TrySaveInSlot(StateObject state, SemaphoreSlim slots, FlushLimits limits)
    {
        await slots.WaitAsync(limits.NoNewSaves);
        try
        {
            // a freed slot can still go to a wait that was just cancelled
            limits.NoNewSaves.ThrowIfCancellationRequested();
            // honour the per-player lock so we don't serialize a state mid-update
            if (!state.Lock.Wait(0))
                return FlushResult.LockHeld;
            var startedInTime = !limits.HostLimit.IsCancellationRequested;
            var save = SaveAndUnlock(state);
            if (startedInTime || await Task.WhenAny(save, limits.LateSavesEnd) == save)
                return await save;
            return FlushResult.StillRunning;
        }
        finally
        {
            slots.Release();
        }
    }

    /// <summary>Waits without a slot, so these states can't keep other ones from being saved.</summary>
    private async Task<bool> WaitToTryAgain(StateObject state, FlushResult result, CancellationToken noNewSaves)
    {
        if (result == FlushResult.LockHeld)
        {
            await state.Lock.WaitAsync(noNewSaves);
            state.Lock.Release();
            return true;
        }
        // between two attempts the lock is free, but only a sealed gate stops the next one
        if (result != FlushResult.Interrupted || updateGate == UpdateGate.Sealed)
            return false;
        await Task.Delay(UnfinishedCheckInterval, time, noNewSaves);
        return true;
    }

    private async Task<FlushResult> SaveAndUnlock(StateObject state)
    {
        try
        {
            if (state.UnfinishedUpdates.Count > 0)
                return FlushResult.Interrupted;
            await persistenceService.ForceSave(state);
            return FlushResult.Saved;
        }
        catch (Exception e)
        {
            logger.LogError(e, "failed to flush state for {playerId} on shutdown", state.PlayerId);
            return FlushResult.Failed;
        }
        finally
        {
            state.Lock.Release();
        }
    }

    private void ThrowIfGateAtLeast(UpdateGate gate)
    {
        if (updateGate >= gate)
            throw new UpdatesStoppedException();
    }

    private void KeepStateCountInCheck()
    {
        var now = DateTime.UtcNow;
        var scheduledCleanup = Interlocked.Read(ref nextStateCleanupTicks);
        if (now.Ticks < scheduledCleanup
            || Interlocked.CompareExchange(ref nextStateCleanupTicks, now.AddMinutes(1).Ticks, scheduledCleanup) != scheduledCleanup)
            return;
        if (States.Count < 200)
            return;
        foreach (var key in States.Keys)
        {
            if (States.TryGetValue(key, out var item)
                && item.Lock.CurrentCount > 0
                && item.LastAccess < now - TimeSpan.FromHours(0.5))
            {
                States.TryRemove(key, out _);
            }
        }

        if (States.Count < 600)
            return;

        var oldest = States.Where(state => state.Value.Lock.CurrentCount > 0)
            .OrderBy(state => state.Value.LastAccess).FirstOrDefault();
        if (oldest.Key == null)
            return;
        States.TryRemove(oldest.Key, out var removed);
        logger.LogWarning("States count is {0} removed {1}, last used {used}", States.Count, removed?.PlayerId, removed?.LastAccess);
    }

    protected virtual async Task TestCassandraConnection()
    {
        await ExecuteInScope(async sp =>
        {
            var transactionService = sp.GetRequiredService<ITransactionService>();
            logger.LogInformation("testing cassandra connection");
            await transactionService.GetItemTransactions(0, 1);
            logger.LogInformation("Cassandra connection works");
            // Use the shared Kafka client config (brokers + SASL + TLS from KAFKA:* / OpenBao),
            // not the bare KAFKA_HOST default which points at the unresolvable "kafka" host and
            // carries no auth - that blocked startup before the consumer ever started.
            using var adminClient = new AdminClientBuilder(Kafka.KafkaCreator.GetClientConfig(config)).Build();
            try
            {
                // increase the number of partitions for the topic "my-topic"
                adminClient.CreatePartitionsAsync(new PartitionsSpecification[] { new PartitionsSpecification(){
                    Topic = config["TOPICS:STATE_UPDATE"],
                    IncreaseTo = 6
                } }).Wait();
            }
            catch (Exception e)
            {
                if (!e.Message.Contains("Partition count must be greater then current number of partitions") && !e.Message.Contains("already has"))
                    logger.LogError(e, "failed to increase partitions");
            }
        });

    }

    /// <summary>
    /// Key of the shared in-memory state an update works on. Real players use their id. Anonymous
    /// updates (no uuid) used to share one state (and its lock) which serialized unrelated sessions;
    /// they are now separated per <see cref="UpdateMessage.UserId"/>. Anonymous states are never persisted.
    /// </summary>
    public static string StateKey(UpdateMessage msg)
    {
        if (!StateObject.IsAnonymous(msg.PlayerId))
            return msg.PlayerId;
        return string.IsNullOrWhiteSpace(msg.UserId) ? StateObject.AnonymousId : StateObject.AnonymousId + ":" + msg.UserId;
    }

    /// <summary>
    /// Wall time of one per-player chain of a batch.
    /// </summary>
    public record ChainResult(string StateKey, int Updates, TimeSpan Elapsed);

    /// <summary>
    /// Runs updates serially per <see cref="StateKey"/> (keeps per player ordering) while different
    /// keys run concurrently, at most <paramref name="maxParallelGroups"/> at a time.
    /// Returns how long each chain took (excluding the wait for a free slot).
    /// </summary>
    public static async Task<IReadOnlyList<ChainResult>> ProcessGrouped(IEnumerable<UpdateMessage> updates, Func<UpdateMessage, Task> process, int maxParallelGroups = 120)
    {
        var limiter = new SemaphoreSlim(maxParallelGroups);
        return await Task.WhenAll(updates.GroupBy(StateKey).Select(async group =>
        {
            await limiter.WaitAsync();
            var watch = Stopwatch.StartNew();
            var count = 0;
            try
            {
                foreach (var update in group)
                {
                    await process(update);
                    count++;
                }
            }
            finally
            {
                limiter.Release();
            }
            return new ChainResult(group.Key, count, watch.Elapsed);
        }));
    }

    /// <summary>
    /// Records chain metrics of a batch and warns about the slowest chain when it exceeds the threshold.
    /// Only aggregate histograms and a per partition gauge are exported, the player is only in the log.
    /// </summary>
    internal static void ReportChains(IReadOnlyList<ChainResult> chains, int partition, int batchSize,
        double slowThresholdSeconds, ILogger logger, Func<string, string?> getPlayerName)
    {
        if (chains.Count == 0)
            return;
        foreach (var chain in chains)
        {
            chainSeconds.Observe(chain.Elapsed.TotalSeconds);
            chainUpdates.Observe(chain.Updates);
        }
        var slowest = chains.MaxBy(c => c.Elapsed)!;
        slowestChainSeconds.WithLabels(partition.ToString()).Set(slowest.Elapsed.TotalSeconds);
        if (slowest.Elapsed.TotalSeconds > slowThresholdSeconds)
            logger.LogWarning("Slow player chain {StateKey} {PlayerName} updates {Updates} took {ElapsedMs} ms partition {Partition} batch {BatchSize}",
                slowest.StateKey, getPlayerName(slowest.StateKey), slowest.Updates, (long)slowest.Elapsed.TotalMilliseconds, partition, batchSize);
    }

    private string? GetPlayerName(string stateKey)
        => States.TryGetValue(stateKey, out var state) ? state.McInfo?.Name : null;

    /// <summary>
    /// Resolves the item ids of the whole batch up front so the serial per player processing
    /// hits the cache instead of doing a database round trip per message.
    /// </summary>
    private async Task PrefetchItemIds(IEnumerable<UpdateMessage> updates)
    {
        try
        {
            await ExecuteInScope(sp => itemIdCache.Prefetch(updates, sp.GetRequiredService<IItemsService>(),
                key => States.TryGetValue(key, out var state) && !string.IsNullOrEmpty(state.PlayerId) ? state : null, logger));
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Item id prefetch could not run, falling back to per message lookups");
        }
    }

    private async Task<bool> Update(UpdateMessage msg, int attempt = 0)
    {
        // an update that already started may still retry while the gate is only closed
        var stoppedBy = attempt == 0 ? UpdateGate.Closed : UpdateGate.Sealed;
        ThrowIfGateAtLeast(stoppedBy);
        // null OR empty/whitespace: no identifiable player on the message. Funnel both into the
        // anonymous sentinel so an empty string can never reach Cassandra as an empty partition key.
        if (string.IsNullOrWhiteSpace(msg.PlayerId))
            msg.PlayerId = StateObject.AnonymousId;
        if (msg.PlayerId == "Ekwav")
        {
            // dump for debug
            logger.LogInformation("Received update for Ekwav {0}", JsonConvert.SerializeObject(msg));
        }
        var state = States.GetOrAdd(StateKey(msg), (p) => new StateObject() { });
        using var args = new UpdateArgs()
        {
            currentState = state,
            msg = msg,
            stateService = this
        };
        var error = false;
        try
        {
            await state.Lock.WaitAsync();
            ThrowIfGateAtLeast(stoppedBy);
            // A freshly created StateObject has an empty PlayerId (the field defaults to string.Empty),
            // so check for null OR empty here - otherwise the id is never stamped and prior state is
            // never loaded, which surfaces downstream as a "Key may not be empty" save error.
            if (string.IsNullOrEmpty(state.PlayerId))
                state = await InitializeState(state, args);
            args.currentState = state;
            ThrowIfGateAtLeast(stoppedBy);
            state.UnfinishedUpdates.Add(msg);
            using var span = activitySource.StartActivity("Update", ActivityKind.Consumer);
            span?.SetTag("playerId", msg.PlayerId);
            span?.SetTag("kind", msg.Kind.ToString());
            foreach (var item in Handlers[msg.Kind])
            {
                ThrowIfGateAtLeast(UpdateGate.Sealed);
                using var procSpan = activitySource.StartActivity("Process", ActivityKind.Consumer);
                procSpan?.SetTag("handler", item.GetType().Name);
                try
                {
                    await item.Process(args);
                }
                catch (Exception e) when (item.Optional)
                {
                    // optional enrichment failed - log, count and carry on so the remaining handlers
                    // still run and the state is still persisted. Core handlers are NOT caught here:
                    // their failure propagates to the retry/drop path below (manual-intervention signal).
                    optionalHandlerFailedCount.WithLabels(item.GetType().Name).Inc();
                    procSpan?.SetTag("optional_failed", true);
                    logger.LogWarning(e, "optional handler {handler} failed for {player} on {kind}, continuing", item.GetType().Name, msg.PlayerId, msg.Kind);
                }
            }
            // checked under the lock: an update that passes is complete before the flush can get the lock
            ThrowIfGateAtLeast(UpdateGate.Sealed);
            state.UnfinishedUpdates.Remove(msg);
            _ = Task.Run(async () =>
            {
                try
                {
                    await persistenceService.SaveStateObject(state);
                }
                catch (Exception e)
                {
                    logger.LogError(e, "failed to save state");
                }
            });
            state.LastAccess = DateTime.UtcNow;
        }
        catch (UpdatesStoppedException)
        {
            // neither retried nor dropped: it has to fail the batch so its offset isn't committed
            throw;
        }
        catch (Exception e)
        {
            logger.LogError(e, "failed update state for {player} on {kind} in attempt {attempt}", msg.PlayerId, msg.Kind, attempt + 1);
            error = true;
            if (attempt >= retryDelays.Length)
            {
                ThrowIfGateAtLeast(UpdateGate.Sealed);
                state.UnfinishedUpdates.Remove(msg);
            }
        }
        finally
        {
            state.Lock.Release();
        }
        if (error && attempt < retryDelays.Length) // after finally to avoid semaphore lock
        {
            await Task.Delay(retryDelays[attempt], time);
            return await Update(msg, attempt + 1);
        }
        if (error)
        {
            // exhausted retries: drop the message so it can't stall the partition, but make the
            // loss observable via a metric (alerted on) and a log line instead of silently skipping.
            droppedCount.Inc();
            logger.LogError("Dropping update for {player} on {kind} after {attempts} failed attempts", msg.PlayerId, msg.Kind, attempt + 1);
        }
        return error;
    }

    /// <summary>
    /// Gives a new state its player id, after replacing it with the persisted state for real players.
    /// The id marks a state as loaded and saveable, so it must only be set once the load succeeded:
    /// otherwise a retry would process an empty state and save it over the persisted one.
    /// </summary>
    private async Task<StateObject> InitializeState(StateObject placeholder, UpdateArgs args)
    {
        var playerId = args.msg.PlayerId;
        // Anonymous states are never persisted, so skip the (shared) load entirely.
        if (StateObject.IsAnonymous(playerId))
        {
            placeholder.PlayerId = playerId;
            return placeholder;
        }
        var loaded = await persistenceService.GetStateObject(playerId);
        loaded.Lock = placeholder.Lock;
        loaded.PlayerId = playerId;
        States[playerId] = loaded;
        TryBackfillBazaarHistory(args, loaded);
        return loaded;
    }

    public async Task ExecuteInScope(Func<IServiceProvider, Task> todo)
    {
        using var scope = scopeFactory.CreateScope();
        await todo(scope.ServiceProvider);
    }

    public void TryExecuteInScope(Func<IServiceProvider, Task> todo)
    {
        Task.Run(async () =>
        {
            try
            {
                await ExecuteInScope(todo);
            }
            catch (Exception e)
            {
                logger.LogError(e, "failed to execute in scope");
            }
        });
    }

    public AsyncServiceScope CreateAsyncScope()
    {
        return scopeFactory.CreateAsyncScope();
    }

    /// <summary>
    /// Opt-in (BAZAAR_HISTORY:BACKFILL) piggy-back: as a player state is loaded, its current and recently closed orders are
    /// queued into the cross-player history. No table scan, once per load, never throws.
    /// </summary>
    private static void TryBackfillBazaarHistory(UpdateArgs args, StateObject state)
    {
        try
        {
            args.GetService<Bazaar.History.IBazaarOrderHistoryWriter>().EnqueueBackfill(state, DateTime.UtcNow);
        }
        catch
        {
            // best effort only
        }
    }
}
