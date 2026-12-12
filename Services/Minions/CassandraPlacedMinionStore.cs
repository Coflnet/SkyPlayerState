using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cassandra;
using Cassandra.Data.Linq;
using Cassandra.Mapping;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Table <c>placed_minions</c> (partition profile_id, clustering minion_key), created lazily on first use and
/// retried after a failure, so a slow or failing Scylla never keeps the app from starting.
/// No enum or byte columns (driver limitation); the position is the minion_key itself.
/// Every write is one single-partition batch whose timestamp is <see cref="PlacedMinion.SeenAt"/>, so an older view
/// cannot overwrite a newer one, also across pods.
/// </summary>
public class CassandraPlacedMinionStore : IPlacedMinionStore
{
    public const string TableName = "placed_minions";
    /// <summary>
    /// 180 days: players regularly go that long between collecting their minions, also across mayor terms, and the
    /// advisor must still know them then. Rows are not removed on pickup, consumers must check <see cref="PlacedMinion.SeenAt"/>.
    /// </summary>
    public const int TtlSeconds = 180 * 24 * 3600;
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(TtlSeconds);
    public const ConsistencyLevel Consistency = ConsistencyLevel.LocalQuorum;
    /// <summary>Short: a failed setup would hide minions until the retry.</summary>
    public static TimeSpan InitRetryDelay { get; set; } = TimeSpan.FromSeconds(20);
    private readonly ISession session;
    private readonly ILogger<CassandraPlacedMinionStore> logger;
    private readonly Table<MinionRow> table;
    private readonly SemaphoreSlim initLock = new(1, 1);
    private bool initialized;
    private DateTime retryInitAfter;
    private Exception? initFailure;
    /// <summary>Creates the table; replaceable because the driver needs a live cluster for it.</summary>
    internal Func<Task> CreateTableIfMissing;
    /// <summary>Whether the table has the column; replaceable because a driver row set cannot be built without a cluster.</summary>
    internal Func<string, Task<bool>> ColumnExists;

    public CassandraPlacedMinionStore(ISession session, ILogger<CassandraPlacedMinionStore> logger)
    {
        this.session = session;
        this.logger = logger;
        table = CreateTable(session);
        CreateTableIfMissing = () => table.CreateIfNotExistsAsync();
        ColumnExists = HasColumn;
    }

    internal static Table<MinionRow> CreateTable(ISession session)
    {
        var mapping = new MappingConfiguration().Define(new Map<MinionRow>()
            .TableName(TableName)
            .PartitionKey(r => r.ProfileId)
            .ClusteringKey(r => r.MinionKey)
            .Column(r => r.ProfileId, c => c.WithName("profile_id"))
            .Column(r => r.MinionKey, c => c.WithName("minion_key"))
            .Column(r => r.GeneratorTag, c => c.WithName("generator_tag"))
            .Column(r => r.Tier, c => c.WithName("tier"))
            .Column(r => r.SecondsBetweenActions, c => c.WithName("seconds_between_actions"))
            .Column(r => r.ResourcesGenerated, c => c.WithName("resources_generated"))
            .Column(r => r.MaxStorage, c => c.WithName("max_storage"))
            .Column(r => r.Fuel, c => c.WithName("fuel"))
            .Column(r => r.Shipping, c => c.WithName("shipping"))
            .Column(r => r.Upgrades, c => c.WithName("upgrades"))
            .Column(r => r.Storage, c => c.WithName("storage"))
            .Column(r => r.UnlockedSlots, c => c.WithName("unlocked_slots"))
            .Column(r => r.SeenAt, c => c.WithName("seen_at")));
        return new Table<MinionRow>(session, mapping);
    }

    public async Task<IReadOnlyList<PlacedMinion>> Get(Guid profileId)
    {
        await Init();
        var rows = await table.Where(r => r.ProfileId == profileId).SetConsistencyLevel(Consistency).ExecuteAsync();
        return rows.Select(ToMinion).ToList();
    }

    public async Task Record(Guid profileId, PlacedMinion minion)
    {
        await Init();
        var started = Stopwatch.GetTimestamp();
        try
        {
            await CreateBatch(profileId, minion).ExecuteAsync();
        }
        catch (WriteTimeoutException)
        {
            // Either statement may have landed. Retry both at the original timestamp and within the original retention period.
            await Task.Delay(100);
            var remainingTtl = Math.Max(1, (int)(Ttl - Stopwatch.GetElapsedTime(started)).TotalSeconds);
            await CreateBatch(profileId, minion, remainingTtl).ExecuteAsync();
        }
    }

    internal Batch CreateBatch(Guid profileId, PlacedMinion minion, int ttl = TtlSeconds)
    {
        var batch = session.CreateBatch(BatchType.Unlogged);
        batch.SetConsistencyLevel(Consistency);
        // the timestamp is set per command: BatchV2 (protocol 2+) ignores Batch.SetTimestamp
        batch.Append(InsertCommand(profileId, minion, ttl));
        if (minion.Position != null)
            batch.Append(DeleteSignaturesCommand(profileId, minion.GeneratorTag, WriteTime(minion)));
        return batch;
    }

    /// <summary>Null columns are written as null: a removed fuel or hopper must clear the old value.</summary>
    internal CqlCommand InsertCommand(Guid profileId, PlacedMinion minion, int ttl = TtlSeconds)
        => table.Insert(ToRow(profileId, PlacedMinionKeys.For(minion), minion)).SetTTL(ttl).SetTimestamp(WriteTime(minion));

    private static DateTimeOffset WriteTime(PlacedMinion minion) => new(DateTime.SpecifyKind(minion.SeenAt, DateTimeKind.Utc));

    internal CqlCommand DeleteSignaturesCommand(Guid profileId, string generatorTag, DateTimeOffset writeTime)
    {
        var start = PlacedMinionKeys.SignatureOf(generatorTag);
        var end = PlacedMinionKeys.SignatureRangeEnd(generatorTag);
        return table.Where(r => r.ProfileId == profileId && r.MinionKey.CompareTo(start) >= 0 && r.MinionKey.CompareTo(end) < 0).Delete().SetTimestamp(writeTime);
    }

    public async Task DeleteProfiles(IEnumerable<Guid> profileIds)
    {
        var ids = profileIds.Distinct().ToList();
        if (ids.Count == 0)
            return;
        await Init();
        foreach (var profileId in ids)
            await table.Where(r => r.ProfileId == profileId).Delete().SetConsistencyLevel(Consistency).ExecuteAsync();
    }

    internal static MinionRow ToRow(Guid profileId, string key, PlacedMinion m) => new()
    {
        ProfileId = profileId, MinionKey = key, GeneratorTag = m.GeneratorTag, Tier = m.Tier,
        SecondsBetweenActions = m.SecondsBetweenActions, ResourcesGenerated = m.ResourcesGenerated, MaxStorage = m.MaxStorage, Fuel = m.Fuel, Shipping = m.Shipping,
        Upgrades = JsonConvert.SerializeObject(m.Upgrades), Storage = JsonConvert.SerializeObject(m.Storage),
        UnlockedSlots = m.UnlockedSlots, SeenAt = m.SeenAt
    };

    internal static PlacedMinion ToMinion(MinionRow r) => new()
    {
        GeneratorTag = r.GeneratorTag, Type = PlacedMinionParser.TypeOf(r.GeneratorTag), Tier = r.Tier,
        SecondsBetweenActions = r.SecondsBetweenActions, ResourcesGenerated = r.ResourcesGenerated, MaxStorage = r.MaxStorage, Fuel = r.Fuel, Shipping = r.Shipping,
        Upgrades = JsonConvert.DeserializeObject<List<string>>(r.Upgrades ?? "[]") ?? [],
        Storage = JsonConvert.DeserializeObject<List<MinionStack>>(r.Storage ?? "[]") ?? [],
        UnlockedSlots = r.UnlockedSlots, Position = PlacedMinionKeys.PositionOf(r.MinionKey),
        SeenAt = DateTime.SpecifyKind(r.SeenAt, DateTimeKind.Utc)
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
                throw new InvalidOperationException("placed minion schema unavailable: " + initFailure.Message, initFailure);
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
            await CreateTableIfMissing();
            // tables created before the column existed lack it; a failed add keeps the store uninitialized and is retried
            await AddColumnIfMissing("resources_generated", "bigint");
            initialized = true;
            initFailure = null;
        }
        catch (Exception e)
        {
            initFailure = e;
            retryInitAfter = DateTime.UtcNow + InitRetryDelay;
            logger.LogWarning(e, "Placed minion schema setup failed, retrying in {Delay}", InitRetryDelay);
            throw;
        }
    }

    /// <summary>
    /// Raw CQL because the driver's LINQ API cannot express ALTER TABLE. Pods start at the same time, so a concurrent add
    /// of the same column by another pod is not an error.
    /// </summary>
    private async Task AddColumnIfMissing(string column, string type)
    {
        if (await ColumnExists(column))
            return;
        try
        {
            await session.ExecuteAsync(new SimpleStatement($"ALTER TABLE {TableName} ADD {column} {type};"));
        }
        catch (InvalidQueryException)
        {
            if (!await ColumnExists(column))
                throw;
        }
    }

    private async Task<bool> HasColumn(string column)
    {
        var rows = await session.ExecuteAsync(new SimpleStatement(
            "SELECT column_name FROM system_schema.columns WHERE keyspace_name = ? AND table_name = ? AND column_name = ?;",
            session.Keyspace, TableName, column));
        return rows.FirstOrDefault() != null;
    }

    public class MinionRow
    {
        public Guid ProfileId { get; set; }
        public string MinionKey { get; set; } = "";
        public string GeneratorTag { get; set; } = "";
        public int Tier { get; set; }
        public double? SecondsBetweenActions { get; set; }
        public long? ResourcesGenerated { get; set; }
        public int? MaxStorage { get; set; }
        public string? Fuel { get; set; }
        public string? Shipping { get; set; }
        public string? Upgrades { get; set; }
        public string? Storage { get; set; }
        public int UnlockedSlots { get; set; }
        public DateTime SeenAt { get; set; }
    }
}
