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

    private readonly ItemIdCache itemIdCache;
    /// <summary>
    /// Wait before each retry of a failed update, so a sub-second database blip doesn't burn every attempt.
    /// Configurable via UPDATE_RETRY_DELAYS_MS (comma separated milliseconds); one entry per retry.
    /// Kept far below the lag watchdog's 3 minute no-commit restart.
    /// </summary>
    private readonly TimeSpan[] retryDelays;

    private ConcurrentDictionary<UpdateMessage.UpdateKind, List<UpdateListener>> Handlers = new();

    public PlayerStateBackgroundService(
        IServiceScopeFactory scopeFactory, IConfiguration config, ILogger<PlayerStateBackgroundService> logger, IPersistenceService persistenceService, ActivitySource activitySource, ILoggerFactory loggerFactory, ItemIdCache? itemIdCache = null)
    {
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
    internal static TimeSpan[] ParseRetryDelays(string? configured, ILogger logger)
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
        await ConsumeRetryLoop.RunAsync("player-state-updates", () => Kafka.KafkaConsumer.ConsumePartitionedParallelBatch<UpdateMessage>(consumerConfig, new string[] { config["TOPICS:STATE_UPDATE"] }, async (partition, batch) =>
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
            KeepStateCountInCheck();
            backoff.Reset();
        }, stoppingToken, batchSizePerPartition,
            partitionsRevoked: partitions =>
            {
                foreach (var partition in partitions)
                {
                    revokedAt[partition.Partition.Value] = DateTime.UtcNow;
                    consumerLagSeconds.RemoveLabelled(partition.Partition.Value.ToString());
                    partitionLastCompleted.RemoveLabelled(partition.Partition.Value.ToString());
                    slowestChainSeconds.RemoveLabelled(partition.Partition.Value.ToString());
                }
            },
            partitionStallTimeout: TimeSpan.FromMinutes(stallMinutes)), backoff, logger, stoppingToken, isFatal: IsPartitionStall);
        var retrieved = new UpdateMessage();
    }

    /// <summary>
    /// The consumer host throws this on a partition stall so the pod restarts (StopHost). Rebuilding in-process
    /// could leave a hung batch task holding a state lock, so it must not be retried.
    /// </summary>
    internal static bool IsPartitionStall(Exception e)
        => e is TimeoutException && e.Message.Contains("while lagging");

    /// <summary>
    /// Called by the host on shutdown (planned restarts are the common case). The consumer is
    /// stopped first via base.StopAsync so <see cref="States"/> stops mutating, then every
    /// in-memory state is force-saved to cassandra - otherwise state that hasn't reached its 8s
    /// save window (and the in-memory delayed-save queue) would be lost on restart.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // stop consuming first so no new updates land while we flush
        await base.StopAsync(cancellationToken);
        // a stuck consumer uses up the host's 25s limit, so give the flush a few of the 5s left until SIGKILL
        using var lateLimit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var flushToken = cancellationToken.IsCancellationRequested ? lateLimit.Token : cancellationToken;
        var total = States.Count;
        logger.LogInformation("Shutdown: flushing {count} in-memory player states to cassandra", total);
        var sw = Stopwatch.StartNew();
        var flushed = 0;
        // bound concurrency so the flush burst doesn't overwhelm cassandra
        using var throttler = new SemaphoreSlim(20);
        await Task.WhenAll(States.Values.Select(async state =>
        {
            await throttler.WaitAsync();
            try
            {
                // honour the per-player lock so we don't serialize a state mid-update
                await state.Lock.WaitAsync(flushToken);
                try
                {
                    await persistenceService.ForceSave(state);
                    Interlocked.Increment(ref flushed);
                }
                finally
                {
                    state.Lock.Release();
                }
            }
            catch (Exception e)
            {
                logger.LogError(e, "failed to flush state for {playerId} on shutdown", state.PlayerId);
            }
            finally
            {
                throttler.Release();
            }
        }));
        logger.LogInformation("Shutdown: flushed {flushed}/{total} states in {ms}ms", flushed, total, sw.ElapsedMilliseconds);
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

    private async Task TestCassandraConnection()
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
            // A freshly created StateObject has an empty PlayerId (the field defaults to string.Empty),
            // so check for null OR empty here - otherwise the id is never stamped and prior state is
            // never loaded, which surfaces downstream as a "Key may not be empty" save error.
            if (string.IsNullOrEmpty(state.PlayerId))
                state = await InitializeState(state, args);
            args.currentState = state;
            using var span = activitySource.StartActivity("Update", ActivityKind.Consumer);
            span?.SetTag("playerId", msg.PlayerId);
            span?.SetTag("kind", msg.Kind.ToString());
            foreach (var item in Handlers[msg.Kind])
            {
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
        catch (Exception e)
        {
            logger.LogError(e, "failed update state for {player} on {kind} in attempt {attempt}", msg.PlayerId, msg.Kind, attempt + 1);
            error = true;
        }
        finally
        {
            state.Lock.Release();
        }
        if (error && attempt < retryDelays.Length) // after finally to avoid semaphore lock
        {
            await Task.Delay(retryDelays[attempt]);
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
