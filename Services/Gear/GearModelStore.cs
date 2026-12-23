using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Coflnet.Sky.PlayerState.Services.Gear;

/// <summary>
/// The gear models of the last complete derivation in Redis, shared by all pods: deriving them takes about ten minutes, in
/// which a restarted pod had none and showed miners the rates of the best geared ones. One compressed value (the json of all
/// tasks is tens of MB). Without Redis nothing is saved and the models are derived as before.
/// </summary>
public class GearModelStore(IConnectionMultiplexer redis, ILogger<GearModelStore> logger)
{
    internal const string Key = "gear_models:v1";
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<List<MeasuredTaskGear>> Load()
    {
        byte[]? saved = await redis.GetDatabase().StringGetAsync(Key).WaitAsync(Timeout);
        if (saved == null)
            return [];
        await using var json = new GZipStream(new MemoryStream(saved), CompressionMode.Decompress);
        return await JsonSerializer.DeserializeAsync<List<MeasuredTaskGear>>(json) ?? [];
    }

    public async Task Save(ICollection<MeasuredTaskGear> models)
    {
        try
        {
            using var compressed = new MemoryStream();
            await using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, true))
                await JsonSerializer.SerializeAsync(gzip, models);
            await redis.GetDatabase().StringSetAsync(Key, compressed.ToArray(), MaxAge).WaitAsync(Timeout);
        }
        catch (Exception e) when (e is RedisException or TimeoutException or ObjectDisposedException)
        {
            logger.LogWarning("Gear models could not be saved: {Error}", e.Message);
        }
    }
}
