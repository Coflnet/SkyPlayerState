using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Cassandra;
using Cassandra.Data.Linq;
using Cassandra.Mapping;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Cassandra implementation of bit tag mapping storage
/// </summary>
public class BitService : IBitService
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxCacheAge = TimeSpan.FromMinutes(15);
    private readonly ISession session;
    private readonly Table<BitTagMappingDbEntry> _bitTagMappingTable;
    private readonly TimeProvider time;
    private readonly ILogger<BitService>? logger;
    private readonly object readLock = new();
    private Task<BitTagMappingDbEntry[]>? refresh;
    private BitTagMappingDbEntry[]? lastGood;
    private DateTimeOffset refreshAfter, lastGoodUntil;

    public BitService(ISession session, ILogger<BitService>? logger = null, TimeProvider? time = null)
        : this(session, CreateTable(session), logger, time ?? TimeProvider.System)
    {
    }

    internal BitService(ISession session, Table<BitTagMappingDbEntry> table, ILogger<BitService>? logger, TimeProvider time)
    {
        this.time = time;
        this.logger = logger;
        this.session = session;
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
            if (lastGood != null && now < refreshAfter && now < lastGoodUntil)
                return Task.FromResult(lastGood);
            if (refresh is { IsCompleted: false })
                return refresh;
            return refresh = RefreshEntries();
        }
    }

    private async Task<BitTagMappingDbEntry[]> RefreshEntries()
    {
        try
        {
            var entries = await _bitTagMappingTable.ExecuteAsync();
            var mapped = entries
                .Where(e => e.ItemTag != "GOD_POTION") // original god potion can't be purchased anymore
                .GroupBy(e => e.ItemTag) // a tag can appear in multiple shops
                .Select(g => g.OrderByDescending(e => e.LastUpdated).First())
                .ToArray();
            lock (readLock)
            {
                var now = time.GetUtcNow();
                lastGood = mapped;
                refreshAfter = now + CacheDuration;
                lastGoodUntil = now + MaxCacheAge;
            }
            return mapped;
        }
        catch (Exception e) when (e is TimeoutException or ReadTimeoutException or ReadFailureException or OperationTimedOutException
            or UnavailableException or NoHostAvailableException or OverloadedException)
        {
            lock (readLock)
            {
                var now = time.GetUtcNow();
                if (lastGood == null || now >= lastGoodUntil)
                    throw;
                refreshAfter = now + RetryInterval;
                logger?.LogWarning(e, "Could not refresh bit tag mappings, serving the last successful read");
                return lastGood;
            }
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
