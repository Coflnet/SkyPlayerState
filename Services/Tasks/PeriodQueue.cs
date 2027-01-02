using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using StackExchange.Redis;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

// Persist the period and only the inputs used by StatScoreService and the gear sink.
// Newtonsoft retains the in-memory zone and gear samples ignored by System.Text.Json.
internal record FoldInputs(string[] Tags, Dictionary<string, double> PlayerStats, Dictionary<string, int>? Attributes,
    Guid Profile, HeartOfThe? Mountain, HeartOfThe? Forest, Dictionary<Guid, HotmTierReading> Tiers,
    int Agatha, Dictionary<string, int>? Pets, BaseStatsReading? Base)
{
    internal static FoldInputs Capture(StateObject state)
    {
        var info = state.ExtractedInfo;
        return new(state.Inventory.Where(i => i?.Tag != null).Select(i => i.Tag).Distinct().ToArray(),
            info.PlayerStats, info.AttributeLevel, info.CurrentProfileId, info.HeartOfTheMountain, info.HeartOfTheForest,
            info.HotmTiers, info.AgathaLevel, info.Pets?.Where(p => p?.Type != null)
                .GroupBy(p => p.Type!).ToDictionary(g => g.Key, g => g.Max(p => p.Level)), info.BaseStats);
    }

    internal StateObject Restore(string player) => new()
    {
        McInfo = new() { Uuid = Guid.Parse(player) },
        Inventory = Tags.Select(tag => new Item { Tag = tag }).ToList(),
        ExtractedInfo = new()
        {
            PlayerStats = PlayerStats, AttributeLevel = Attributes, CurrentProfileId = Profile,
            HeartOfTheMountain = Mountain, HeartOfTheForest = Forest, HotmTiers = Tiers, AgathaLevel = Agatha,
            Pets = Pets?.Select(p => new ExtractedInfo.PetState { Type = p.Key, Level = p.Value }).ToList(),
            BaseStats = Base
        }
    };
}

internal record PeriodWork(Period Period, FoldInputs? Inputs, bool LateReward);

/// <summary>One durable FIFO per player across replicas. Each worker has a fixed StatefulSet
/// slot. Only its successor can recover an interrupted write, never a competing timeout.</summary>
public sealed class PeriodQueue(IConnectionMultiplexer redis, MethodAggregateService methods, TaskPeriodFolder folder,
    TaskPriceService prices, ILogger<PeriodQueue> logger) : BackgroundService
{
    private readonly IDatabase db = redis.GetDatabase();
    private const string Ready = "periods:v1";
    private static readonly Prometheus.Gauge Players = Prometheus.Metrics.CreateGauge(
        "sky_playerstate_period_queue_players", "Players with queued or active aggregation work across replicas");
    private static readonly Prometheus.Counter Events = Prometheus.Metrics.CreateCounter(
        "sky_playerstate_period_queue_total", "Period aggregation work by result", "result");

    internal async Task Enqueue(Period period, StateObject? state = null, bool lateReward = false)
    {
        var json = JsonConvert.SerializeObject(new PeriodWork(period, state == null ? null : FoldInputs.Capture(state), lateReward));
        try
        {
            await db.ScriptEvaluateAsync("""
                local key = KEYS[1] .. ':' .. ARGV[1]
                if redis.call('EXISTS', key .. ':deleted') == 1 then return 0 end
                redis.call('ZADD', key, 'NX', redis.call('INCR', KEYS[1] .. ':seq'), ARGV[2])
                if redis.call('HEXISTS', KEYS[1] .. ':owners', ARGV[1]) == 0 then
                    redis.call('ZADD', KEYS[1], 'NX', redis.call('TIME')[1], ARGV[1])
                end
                return 1
                """, [Ready], [period.PlayerUuid, json]);
        }
        catch
        {
            Events.WithLabels("enqueue_error").Inc();
            throw;
        }
    }

    internal async Task CancelPlayer(Guid uuid)
    {
        var busy = await db.ScriptEvaluateAsync("""
            local key = KEYS[1] .. ':' .. ARGV[1]
            redis.call('ZREM', KEYS[1], ARGV[1])
            redis.call('DEL', key, key .. ':failed')
            if redis.call('HEXISTS', KEYS[1] .. ':owners', ARGV[1]) == 1 then
                redis.call('SET', key .. ':deleted', 1)
                return 1
            end
            redis.call('SET', key .. ':deleted', 1, 'EX', 600)
            return 0
            """, [Ready], [uuid.ToString("N")]);
        if ((int)busy != 0)
            throw new InvalidOperationException("Period aggregation still in progress, retry deletion");
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, 4).Select(i => Run($"{Environment.MachineName}:{i}", stoppingToken)));

    private async Task Run(string slot, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!await ProcessNext(slot, Apply))
                    await Task.Delay(500, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Events.WithLabels("error").Inc();
                logger.LogError(ex, "Period aggregation failed in {Slot}", slot);
                await Task.Delay(1000, token);
            }
        }
    }

    // These are additive writes. If a worker died before acknowledgement we cannot
    // distinguish partial success from failure. Preserve that head for investigation.
    internal async Task<bool> ProcessNext(string slot, Func<PeriodWork, Task<bool>> apply)
    {
        var claimed = (RedisResult[])(await db.ScriptEvaluateAsync("""
            local slots = KEYS[1] .. ':slots'
            local active = redis.call('HGET', slots, ARGV[1])
            if active then return {-1, active} end
            local owners = KEYS[1] .. ':owners'
            local count = redis.call('ZCARD', KEYS[1]) + redis.call('HLEN', owners)
            local player = redis.call('ZRANGEBYSCORE', KEYS[1], '-inf', redis.call('TIME')[1], 'LIMIT', 0, 1)[1]
            if not player then return {count} end
            local head = redis.call('ZRANGE', KEYS[1] .. ':' .. player, 0, 0)[1]
            redis.call('ZREM', KEYS[1], player)
            if not head then return {count} end
            redis.call('HSET', slots, ARGV[1], player)
            redis.call('HSET', owners, player, ARGV[1])
            return {count, player, head}
            """, [Ready], [slot]))!;
        if ((int)claimed[0] == -1)
        {
            await Finish(slot, (string)claimed[1]!, "failed");
            logger.LogWarning("Recovered interrupted period aggregation in {Slot}", slot);
            return true;
        }
        Players.Set((int)claimed[0]);
        if (claimed.Length == 1)
            return false;
        var player = (string)claimed[1]!;
        var work = JsonConvert.DeserializeObject<PeriodWork>((string)claimed[2]!)!;
        // A thrown write stays owned until this slot recovers it as failed.
        var done = await apply(work);
        await Finish(slot, player, !done ? "retry" : work.Inputs == null ? "method" : work.LateReward ? "reward" : "fold");
        return true;
    }

    private async Task Finish(string slot, string player, string outcome)
    {
        await db.ScriptEvaluateAsync("""
            local key = KEYS[1] .. ':' .. ARGV[2]
            local owners = KEYS[1] .. ':owners'
            if redis.call('HGET', owners, ARGV[2]) ~= ARGV[1] then return 0 end
            if redis.call('EXISTS', key .. ':deleted') == 1 then
                redis.call('EXPIRE', key .. ':deleted', 600)
            else
                if ARGV[3] == 'failed' then
                    local failed = key .. ':failed'
                    redis.call('LPUSH', failed, redis.call('ZRANGE', key, 0, 0)[1])
                    redis.call('EXPIRE', failed, 604800)
                end
                if ARGV[3] ~= 'retry' then redis.call('ZPOPMIN', key) end
                if redis.call('ZCARD', key) > 0 then
                    local delay = ARGV[3] == 'retry' and 30 or 0
                    redis.call('ZADD', KEYS[1], redis.call('TIME')[1] + delay, ARGV[2])
                end
            end
            redis.call('HDEL', owners, ARGV[2])
            redis.call('HDEL', KEYS[1] .. ':slots', ARGV[1])
            return 1
            """, [Ready], [slot, player, outcome]);
        Events.WithLabels(outcome).Inc();
    }

    internal async Task<bool> Apply(PeriodWork work)
    {
        if (work.Inputs == null)
        {
            await methods.RecordPeriod(work.Period);
            return true;
        }
        // can wait in this queue or in the saved state of an offline player until after the reset, its seconds would count as new data
        if (TaskDataResets.IsBeforeReset(RetiredTasks.Current(work.Period.DetectedTask), work.Period.EndTime))
            return true;
        var set = await prices.GetPriceSet();
        if (!set.IsComplete || !set.HasMarketPrices)
            return false;
        var state = work.Inputs.Restore(work.Period.PlayerUuid);
        if (work.LateReward)
            await folder.FoldLateReward(work.Period, state, set.Prices);
        else
            await folder.Fold(work.Period, state, set.Prices);
        return true;
    }
}
