using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;
using StackExchange.Redis;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

public class PeriodQueueTests
{
    [Test]
    public void SnapshotRetainsFoldSignalsWithoutInventoryMetadata()
    {
        var player = Guid.NewGuid();
        var state = new StateObject
        {
            Inventory = [new Item { Tag = "SHREDDER", Description = "not-for-queue" }],
            ExtractedInfo = new()
            {
                CurrentProfileId = Guid.NewGuid(), PlayerStats = new() { ["Luck"] = 42 },
                Pets = [new() { Type = "FISH", Level = 92 }, new() { Type = "FISH", Level = 12 }]
            }
        };
        var period = new Period { PlayerUuid = player.ToString("N"), ZoneSeconds = new() { ["Hub"] = 120 },
            Gear = new() { Bait = ["BAIT"] }, StatSamples = new() { ["Luck"] = 4 } };
        var json = JsonConvert.SerializeObject(new PeriodWork(period, FoldInputs.Capture(state), true));
        state.ExtractedInfo.PlayerStats.Clear();
        var work = JsonConvert.DeserializeObject<PeriodWork>(json)!;
        var restored = work.Inputs!.Restore(work.Period.PlayerUuid);
        Assert.That(json, Does.Not.Contain("not-for-queue"));
        Assert.That(restored.ExtractedInfo.PlayerStats["Luck"], Is.EqualTo(42));
        Assert.That(restored.ExtractedInfo.Pets![0].Level, Is.EqualTo(92));
        Assert.That(restored.McInfo.Uuid, Is.EqualTo(player));
        Assert.That(restored.Inventory[0].Tag, Is.EqualTo("SHREDDER"));
        Assert.That(work.Period.ZoneSeconds["Hub"], Is.EqualTo(120));
        Assert.That(work.Period.Gear!.Bait[0], Is.EqualTo("BAIT"));
        Assert.That(work.Period.StatSamples["Luck"], Is.EqualTo(4));
        Assert.That(work.LateReward, Is.True);
    }

    /// <summary>A session from before a task's data reset can wait in the queue, or in the state of an offline player, until after it.</summary>
    [TestCase("Crystal Nucleus", "2026-11-10", false)]
    [TestCase("Crystal Nucleus", "2026-11-12", true)]
    [TestCase("Water Fishing (Hunting)", "2026-12-07", false)] // retired name, reset with its successor
    public async Task SessionFromBeforeTheTasksReset_IsDroppedWithoutFolding(string task, string day, bool folded)
    {
        using var queue = new PeriodQueue(Mock.Of<IConnectionMultiplexer>(), null!, null!, null!, NullLogger<PeriodQueue>.Instance);
        var period = new Period
        {
            DetectedTask = task, PlayerUuid = Guid.NewGuid().ToString("N"), EndTime = DateTime.Parse(day + "T00:00:00Z").ToUniversalTime()
        };
        var work = new PeriodWork(period, FoldInputs.Capture(new StateObject()), true);

        // there is no price service: a session on its way to the fold throws
        if (folded)
            Assert.ThrowsAsync<NullReferenceException>(() => queue.Apply(work));
        else
            Assert.That(await queue.Apply(work), Is.True);
    }

    [Test]
    public async Task ReplicasSerializeAPlayerRetryUnacknowledgedWorkAndFenceDeletion()
    {
        var endpoint = Environment.GetEnvironmentVariable("AGGREGATE_TEST_REDIS");
        if (endpoint == null)
            Assert.Ignore("Requires isolated AGGREGATE_TEST_REDIS");
        using var redis = await ConnectionMultiplexer.ConnectAsync(endpoint!);
        PeriodQueue Replica() => new(redis, null!, null!, null!, NullLogger<PeriodQueue>.Instance);
        using var first = Replica();
        using var next = Replica();
        var player = Guid.NewGuid();
        var other = Guid.NewGuid();
        var period = new Period { PlayerUuid = player.ToString("N"), Profit = 1 };
        await first.Enqueue(period);
        await first.Enqueue(period);
        period.Profit++;
        await next.Enqueue(period);
        var results = new List<long>();
        Task<bool> Record(PeriodWork work) { results.Add(work.Period.Profit); return Task.FromResult(true); }
        await first.ProcessNext("a", async work =>
        {
            await Record(work);
            Assert.That(await next.ProcessNext("b", Record), Is.False);
            await next.Enqueue(new Period { PlayerUuid = other.ToString("N"), Profit = 3 });
            Assert.That(await next.ProcessNext("b", Record), Is.True);
            return true;
        });
        await next.ProcessNext("b", _ => Task.FromResult(false)); // incomplete price set
        Assert.That(await first.ProcessNext("a", Record), Is.False);
        await redis.GetDatabase().SortedSetAddAsync("periods:v1", period.PlayerUuid, 0);
        await first.ProcessNext("a", Record);
        period.Profit++;
        await next.Enqueue(period);
        Assert.ThrowsAsync<InvalidOperationException>(() => next.ProcessNext("b", _ => throw new InvalidOperationException()));
        Assert.That(await first.ProcessNext("a", Record), Is.False);
        Assert.That(await next.ProcessNext("b", Record), Is.True);
        var failed = $"periods:v1:{player:N}:failed";
        Assert.That(await redis.GetDatabase().ListLengthAsync(failed), Is.EqualTo(1));
        Assert.That(results, Is.EqualTo(new[] { 1L, 3L, 2L }));
        Assert.That(await next.ProcessNext("b", Record), Is.False);
        await next.Enqueue(period);
        await next.ProcessNext("b", async work =>
        {
            await first.Enqueue(period, new StateObject());
            Assert.ThrowsAsync<InvalidOperationException>(() => first.CancelPlayer(player));
            return true;
        });
        await first.CancelPlayer(player);
        Assert.That(await redis.GetDatabase().KeyExistsAsync(failed), Is.False);
        await next.Enqueue(period);
        Assert.That(await next.ProcessNext("b", Record), Is.False);
    }
}
