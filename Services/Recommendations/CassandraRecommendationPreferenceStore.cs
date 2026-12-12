using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cassandra;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Preference table, created lazily on first use (like <see cref="Services.Gear.CassandraGearObservationStore"/>):
/// <code>
/// recommendation_prefs (player_uuid uuid, kind text, item_id text, disabled boolean, snoozed_until timestamp,
///     updated_at timestamp, PRIMARY KEY (player_uuid, kind, item_id))
/// </code>
/// Snooze-only rows expire a day after the snooze ends; disabled rows stay. No enum or byte columns.
/// </summary>
public class CassandraRecommendationPreferenceStore : IRecommendationPreferenceStore, IWarmable
{
    private const string Table = "recommendation_prefs";
    private static readonly TimeSpan SnoozeRowGrace = TimeSpan.FromDays(1);
    private readonly ISession session;
    private readonly TimeProvider time;
    private readonly ILogger<CassandraRecommendationPreferenceStore> logger;
    private readonly SemaphoreSlim initLock = new(1, 1);
    private bool initialized;
    private DateTime retryInitAfter;
    private Exception initFailure;
    private PreparedStatement select, insert, deleteItem, deleteKind, deletePlayer;
    /// <summary>Short: preferences are read on every plan, and a failed setup would hide them until the retry.</summary>
    public static TimeSpan InitRetryDelay { get; set; } = TimeSpan.FromSeconds(20);
    /// <summary>Every statement of this store, reads included, so a write is visible to the next read in the datacenter.</summary>
    public const ConsistencyLevel Consistency = ConsistencyLevel.LocalQuorum;

    public CassandraRecommendationPreferenceStore(ISession session, TimeProvider time, ILogger<CassandraRecommendationPreferenceStore> logger)
    {
        this.session = session;
        this.time = time;
        this.logger = logger;
    }

    /// <summary>Runs the schema setup ahead of the first request; a failure is logged and retried lazily by the first use.</summary>
    public async Task Warm()
    {
        try
        {
            await Init();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not warm the recommendation preference store, the first request retries the setup");
        }
    }

    public async Task<RecommendationPreferences> Get(Guid playerUuid)
    {
        await Init();
        using var activity = RecommendationTelemetry.Source.StartActivity("preferences.read");
        var rows = await session.ExecuteAsync(Bound(select, playerUuid));
        return new RecommendationPreferences { Entries = rows.Select(MapRow).ToList() };
    }

    public async Task Set(Guid playerUuid, string kind, string itemId, bool disabled, DateTime? snoozedUntil)
    {
        await Init();
        var now = time.GetUtcNow();
        // null is bound on purpose: an unset snoozed_until would keep the snooze of an earlier write
        var until = snoozedUntil.HasValue ? new DateTimeOffset(snoozedUntil.Value, TimeSpan.Zero) : (DateTimeOffset?)null;
        await session.ExecuteAsync(Bound(insert, playerUuid, kind, itemId ?? "", disabled, until, now, RowTtl(disabled, snoozedUntil, now)));
    }

    public async Task Clear(Guid playerUuid, string kind, string itemId)
    {
        await Init();
        var statement = itemId == null ? Bound(deleteKind, playerUuid, kind) : Bound(deleteItem, playerUuid, kind, itemId);
        await session.ExecuteAsync(statement);
    }

    public async Task DeletePlayer(Guid playerUuid)
    {
        await Init();
        await session.ExecuteAsync(Bound(deletePlayer, playerUuid));
    }

    private static IStatement Bound(PreparedStatement statement, params object[] values)
        => statement.Bind(values).SetConsistencyLevel(Consistency);

    /// <summary>Seconds until a snooze-only row may vanish; 0 (no TTL) for disabled rows.</summary>
    internal static int RowTtl(bool disabled, DateTime? snoozedUntil, DateTimeOffset now)
    {
        if (disabled || snoozedUntil == null)
            return 0;
        var remaining = new DateTimeOffset(snoozedUntil.Value, TimeSpan.Zero) - now + SnoozeRowGrace;
        return (int)Math.Max(1, remaining.TotalSeconds);
    }

    private static RecommendationPreference MapRow(Row row) => new()
    {
        Kind = row.GetValue<string>("kind"),
        ItemId = row.GetValue<string>("item_id") ?? "",
        Disabled = row.GetValue<bool?>("disabled") ?? false,
        SnoozedUntil = row.GetValue<DateTimeOffset?>("snoozed_until")?.UtcDateTime,
        UpdatedAt = row.GetValue<DateTimeOffset?>("updated_at")?.UtcDateTime ?? default
    };

    private async Task Init()
    {
        if (initialized)
            return;
        await initLock.WaitAsync();
        try
        {
            if (initialized)
                return;
            if (initFailure != null && DateTime.UtcNow < retryInitAfter)
                throw new InvalidOperationException("recommendation preference schema unavailable: " + initFailure.Message, initFailure);
            using var activity = RecommendationTelemetry.Source.StartActivity("preferences.setup");
            await TryCreateSchema();
        }
        finally
        {
            initLock.Release();
        }
    }

    private async Task TryCreateSchema()
    {
        try
        {
            await PrepareCreatingTableOnDemand();
            initialized = true;
            initFailure = null;
        }
        catch (Exception e)
        {
            initFailure = e;
            retryInitAfter = DateTime.UtcNow + InitRetryDelay;
            logger.LogWarning(e, "Recommendation preference schema setup failed, retrying in {Delay}", InitRetryDelay);
            throw;
        }
    }

    /// <summary>
    /// The table exists everywhere but in a fresh environment, so the statements are prepared first (no schema query);
    /// only when that fails because the table is missing it is created and the statements are prepared again.
    /// </summary>
    private async Task PrepareCreatingTableOnDemand()
    {
        try
        {
            await Prepare();
            return;
        }
        catch (InvalidQueryException)
        {
            // table (or keyspace) missing: create it below, any other failure is thrown by the second prepare
        }
        await CreateTable();
        await Prepare();
    }

    private async Task CreateTable()
    {
        await session.ExecuteAsync(new SimpleStatement($@"CREATE TABLE IF NOT EXISTS {Table} (
            player_uuid uuid, kind text, item_id text, disabled boolean, snoozed_until timestamp, updated_at timestamp,
            PRIMARY KEY (player_uuid, kind, item_id))"));
        logger.LogInformation("Created table {Table}", Table);
    }

    private async Task Prepare()
    {
        using var activity = RecommendationTelemetry.Source.StartActivity("preferences.prepare");
        var selectTask = session.PrepareAsync($"SELECT kind, item_id, disabled, snoozed_until, updated_at FROM {Table} WHERE player_uuid = ?");
        var insertTask = session.PrepareAsync($"INSERT INTO {Table} (player_uuid, kind, item_id, disabled, snoozed_until, updated_at) VALUES (?,?,?,?,?,?) USING TTL ?");
        var deleteItemTask = session.PrepareAsync($"DELETE FROM {Table} WHERE player_uuid = ? AND kind = ? AND item_id = ?");
        var deleteKindTask = session.PrepareAsync($"DELETE FROM {Table} WHERE player_uuid = ? AND kind = ?");
        var deletePlayerTask = session.PrepareAsync($"DELETE FROM {Table} WHERE player_uuid = ?");
        await Task.WhenAll(selectTask, insertTask, deleteItemTask, deleteKindTask, deletePlayerTask);
        select = await selectTask;
        insert = await insertTask;
        deleteItem = await deleteItemTask;
        deleteKind = await deleteKindTask;
        deletePlayer = await deletePlayerTask;
    }
}
