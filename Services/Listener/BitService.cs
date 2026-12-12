using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Cassandra;
using Cassandra.Data.Linq;
using Cassandra.Mapping;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Cassandra implementation of bit tag mapping storage
/// </summary>
public class BitService : IBitService
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxCacheAge = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RedisTimeout = TimeSpan.FromMilliseconds(500);
    private const string SnapshotKey = "sky-playerstate:bit-mappings:v1";
    private readonly ISession session;
    private readonly Table<BitTagMappingDbEntry> _bitTagMappingTable;
    private readonly TimeProvider time;
    private readonly ILogger<BitService>? logger;
    private readonly IConnectionMultiplexer? redis;
    private readonly object readLock = new();
    private Task<BitTagMappingDbEntry[]>? refresh;
    private MappingSnapshot? lastGood;
    private DateTimeOffset refreshAfter;

    private sealed record MappingSnapshot(DateTimeOffset ReadAt, BitTagMappingDbEntry[] Entries)
    {
        public bool IsUsable(DateTimeOffset now) => Entries != null && ReadAt <= now && now - ReadAt < MaxCacheAge;
    }

    public BitService(ISession session, ILogger<BitService>? logger = null, TimeProvider? time = null, IConnectionMultiplexer? redis = null)
        : this(session, CreateTable(session), logger, time ?? TimeProvider.System, redis)
    {
    }

    internal BitService(ISession session, Table<BitTagMappingDbEntry> table, ILogger<BitService>? logger, TimeProvider time,
        IConnectionMultiplexer? redis = null)
    {
        this.time = time;
        this.logger = logger;
        this.session = session;
        this.redis = redis;
        _bitTagMappingTable = table;
    }

    private static Table<BitTagMappingDbEntry> CreateTable(ISession session)
    {
        var mapping = new MappingConfiguration().Define(
            new Map<BitTagMappingDbEntry>()
                .TableName("bit_tag_mappings")
                .PartitionKey(x => x.ShopType)
                .ClusteringKey(x => x.ItemTag)
                .Column(x => x.ShopType, cm => cm.WithName("shop_name"))
                .Column(x => x.ItemTag, cm => cm.WithName("item_tag"))
                .Column(x => x.BitValue, cm => cm.WithName("bit_value"))
                .Column(x => x.LastUpdated, cm => cm.WithName("last_updated"))
        );
        var table = new Table<BitTagMappingDbEntry>(session, mapping);
        table.CreateIfNotExists();
        return table;
    }

    public async Task StoreBitPrices(string shopName, IReadOnlyDictionary<string, long> prices)
    {
        // shop_name is the partition key. Keep each batch small and in one partition.
        var now = DateTime.UtcNow;
        foreach (var chunk in prices.Chunk(16))
        {
            var batch = session.CreateBatch(BatchType.Unlogged);
            foreach (var (tag, price) in chunk)
                batch.Append(_bitTagMappingTable.Insert(new BitTagMappingDbEntry
                {
                    ShopType = shopName, ItemTag = tag, BitValue = price, LastUpdated = now
                }));
            await batch.ExecuteAsync();
        }
    }

    public async Task<BitTagMapping[]> GetTagToBitMappings(string shopType)
    {
        var entries = await _bitTagMappingTable
            .Where(x => x.ShopType == shopType)
            .ExecuteAsync();
        
        return entries
            .Select(e => new BitTagMapping
            {
                ShopName = e.ShopType,
                ItemTag = e.ItemTag,
                BitValue = e.BitValue
            })
            .ToArray();
    }

    public async Task<BitTagMapping[]> GetAllTagToBitMappings()
    {
        var entries = await GetAllEntries();
        var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-10);
        return entries
            .Where(e => e.LastUpdated > cutoff)
            .Select(e => new BitTagMapping
            {
                ShopName = e.ShopType,
                ItemTag = e.ItemTag,
                BitValue = e.BitValue
            })
            .ToArray();
    }

    private Task<BitTagMappingDbEntry[]> GetAllEntries()
    {
        lock (readLock)
        {
            var now = time.GetUtcNow();
            if (now < refreshAfter && lastGood is { } snapshot && snapshot.IsUsable(now))
                return Task.FromResult(snapshot.Entries);
            if (refresh is { IsCompleted: false })
                return refresh;
            return refresh = RefreshEntries();
        }
    }

    private async Task<BitTagMappingDbEntry[]> RefreshEntries()
    {
        // Bootstrap cold pods and reuse a peer's fresh read before starting another table scan.
        var peer = await ReadSnapshot();
        if (peer != null && (lastGood == null || peer.ReadAt > lastGood.ReadAt && time.GetUtcNow() < peer.ReadAt + CacheDuration))
        {
            Remember(peer);
            return peer.Entries;
        }

        MappingSnapshot snapshot;
        try
        {
            var entries = await _bitTagMappingTable.ExecuteAsync();
            var mapped = entries
                .Where(e => e.ItemTag != "GOD_POTION") // original god potion can't be purchased anymore
                .GroupBy(e => e.ItemTag) // a tag can appear in multiple shops
                .Select(g => g.OrderByDescending(e => e.LastUpdated).First())
                .ToArray();
            snapshot = new MappingSnapshot(time.GetUtcNow(), mapped);
        }
        catch (Exception e) when (e is TimeoutException or ReadTimeoutException or ReadFailureException or OperationTimedOutException
            or UnavailableException or NoHostAvailableException or OverloadedException)
        {
            var shared = await ReadSnapshot();
            lock (readLock)
            {
                var now = time.GetUtcNow();
                if (shared != null && (lastGood == null || shared.ReadAt > lastGood.ReadAt))
                    lastGood = shared;
                if (lastGood == null || !lastGood.IsUsable(now))
                    throw;
                refreshAfter = now + RetryInterval;
                logger?.LogWarning(e, "Could not refresh bit tag mappings, serving the last successful read");
                return lastGood.Entries;
            }
        }
        Remember(snapshot);
        await WriteSnapshot(snapshot);
        return snapshot.Entries;
    }

    private void Remember(MappingSnapshot snapshot)
    {
        lock (readLock)
        {
            lastGood = snapshot;
            refreshAfter = snapshot.ReadAt + CacheDuration;
        }
    }

    private async Task<MappingSnapshot?> ReadSnapshot()
    {
        if (redis == null)
            return null;
        try
        {
            var value = await redis.GetDatabase().StringGetAsync(SnapshotKey).WaitAsync(RedisTimeout);
            var snapshot = value.HasValue ? JsonSerializer.Deserialize<MappingSnapshot>(value.ToString()) : null;
            return snapshot?.IsUsable(time.GetUtcNow()) == true ? snapshot : null;
        }
        catch (Exception e) when (e is RedisException or TimeoutException or ObjectDisposedException or JsonException)
        {
            logger?.LogDebug(e, "Could not read bit tag mapping snapshot from Redis");
            return null;
        }
    }

    private async Task WriteSnapshot(MappingSnapshot snapshot)
    {
        if (redis == null)
            return;
        try
        {
            await redis.GetDatabase().StringSetAsync(SnapshotKey, JsonSerializer.Serialize(snapshot), MaxCacheAge).WaitAsync(RedisTimeout);
        }
        catch (Exception e) when (e is RedisException or TimeoutException or ObjectDisposedException)
        {
            logger?.LogDebug(e, "Could not write bit tag mapping snapshot to Redis");
        }
    }
}

/// <summary>
/// Database entity for bit tag mappings
/// </summary>
public class BitTagMappingDbEntry
{
    public string? ShopType { get; set; }
    public string? ItemTag { get; set; }
    public long BitValue { get; set; }
    public DateTime LastUpdated { get; set; }
}

/// <summary>
/// Represents a tag to bit value mapping entry
/// </summary>
public class BitTagMapping
{
    public string? ShopName { get; set; }
    public string? ItemTag { get; set; }
    public long BitValue { get; set; }
}

/// <summary>
/// Service for storing and retrieving bit tag mappings
/// </summary>
public interface IBitService
{
    Task StoreBitPrices(string shopName, IReadOnlyDictionary<string, long> prices);
    Task<BitTagMapping[]> GetTagToBitMappings(string shopType);
    Task<BitTagMapping[]> GetAllTagToBitMappings();
}
