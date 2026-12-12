using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Regression (next-batch-2026-12 item 1, user decision 2026-12-08): Lunar Moth Trapping charged 12 Moondew an hour of play
/// (capped per hour) and rated trap backlogs on the seconds of collecting them: 31M/h headline, 91M/h in the Garden. Every moth
/// uses up one Moondew and the traps fill while the player is away, so the task is passive and rated per moth: each moth is
/// charged one Moondew and counts for 5 minutes of three baited traps.
/// </summary>
public class LunarMothTrappingTests
{
    private const string Task = "Lunar Moth Trapping";
    private const string Player = "aadcde4ae0714253b0a562aa13c9900e";
    private const double MoondewPrice = 491_000;
    private const double SunsetPrice = 551_000;
    private const double ShardPrice = 149_000;
    private const double FlowerPrice = 260;

    private static readonly Dictionary<string, double> Prices = new()
    {
        ["MOONDEW"] = MoondewPrice, ["ENCHANTMENT_ULTIMATE_SUNSET_1"] = SunsetPrice, ["SHARD_LUNAR_MOTH"] = ShardPrice,
        ["ENCHANTED_SUNFLOWER"] = FlowerPrice, ["ENCHANTED_MOONFLOWER"] = FlowerPrice, ["ENCHANTED_WILD_ROSE"] = FlowerPrice
    };

    [SetUp]
    public void PerMothOn() => ScheduledChanges.SetNowForTest(ScheduledChanges.FormulaCostTopUpFrom);

    [TearDown]
    public void Reset() => ScheduledChanges.SetNowForTest(null);

    private class FakeAggregates : TaskAggregateService
    {
        public FakeAggregates() : base(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance) { }
        public override Task<TaskPlayerStatRow> GetPlayerStat(string playerUuid, string task) => System.Threading.Tasks.Task.FromResult<TaskPlayerStatRow>(null);
        public override System.Threading.Tasks.Task UpsertPlayerStat(TaskPlayerStatRow row) => System.Threading.Tasks.Task.CompletedTask;
        public override System.Threading.Tasks.Task AddRealized(string playerUuid, string task, DateTime foldTime, long value) => System.Threading.Tasks.Task.CompletedTask;
    }

    private static (TaskPeriodFolder folder, FakeAggregates aggregates) Make()
    {
        var aggregates = new FakeAggregates();
        var transactions = new Moq.Mock<ITransactionService>();
        transactions.Setup(t => t.GetTransactions(Moq.It.IsAny<Guid>(), Moq.It.IsAny<TimeSpan>(), Moq.It.IsAny<DateTime>()))
            .Returns(System.Threading.Tasks.Task.FromResult<IEnumerable<Transaction>>(new List<Transaction>()));
        var folder = new TaskPeriodFolder(aggregates,
            new StatScoreService(null, NullLogger<StatScoreService>.Instance), new TaskRegistry(),
            new CoinValueRegistry(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<CoinValueRegistry>.Instance),
            transactions.Object, NullLogger<TaskPeriodFolder>.Instance);
        return (folder, aggregates);
    }

    private static Period Collection(TimeSpan duration, Dictionary<string, int> items) => new()
    {
        PlayerUuid = Player, Location = "The Garden", DetectedTask = Task,
        StartTime = new DateTime(2026, 12, 8, 12, 0, 0), EndTime = new DateTime(2026, 12, 8, 12, 0, 0) + duration,
        ItemsCollected = items,
        ZoneSeconds = new() { ["The Garden"] = duration.TotalSeconds },
        ZoneValue = new() { ["The Garden"] = items.Sum(i => i.Value * Prices.GetValueOrDefault(i.Key)) }
    };

    /// <summary>10 flower triplets: 10 moths at the assumed 77 flowers of each kind per moth.</summary>
    private static Dictionary<string, int> TenMoths() => new()
    {
        ["ENCHANTED_SUNFLOWER"] = 770, ["ENCHANTED_MOONFLOWER"] = 770, ["ENCHANTED_WILD_ROSE"] = 770,
        ["ENCHANTMENT_ULTIMATE_SUNSET_1"] = 4, ["SHARD_LUNAR_MOTH"] = 30
    };

    private static double Value(Dictionary<string, double> counts) => counts.Sum(c => c.Value * Prices.GetValueOrDefault(c.Key));

    private static LunarMothTrappingTask Moth() => (LunarMothTrappingTask)new TaskRegistry().GetByName(Task);

    [Test]
    public void TheTask_IsPassive()
    {
        Moth().TaskTypeForTest.Should().Be(TaskType.Passive);
    }

    [Test]
    public void BeforeTheScheduledStart_TheTaskKeepsItsActiveRating()
    {
        ScheduledChanges.SetNowForTest(ScheduledChanges.FormulaCostTopUpFrom.AddDays(-1));

        Moth().TaskTypeForTest.Should().Be(TaskType.Active);
    }

    [TestCase(35, 100, TestName = "BooksTheFlowersExplain_AddNoMoths")]
    [TestCase(45, 114.94, TestName = "BooksBeyondOneDeviation_AddTheirMoths")]
    public void BooksAboveTheFlowerCount_CountOnlyBeyondTheTolerance(int books, double moths)
    {
        // 100 flower moths expect 35 books, give or take sqrt(100 x 0.35 x 0.65) = 4.77
        var items = new Dictionary<string, int>
        {
            ["ENCHANTED_SUNFLOWER"] = 7700, ["ENCHANTED_MOONFLOWER"] = 7700, ["ENCHANTED_WILD_ROSE"] = 7700,
            ["ENCHANTMENT_ULTIMATE_SUNSET_1"] = books
        };

        LunarMothCount.Of(items).Should().BeApproximately(moths, 0.01);
    }

    [Test]
    public void ShardsAlone_CountAtMostThreePerMoth()
    {
        LunarMothCount.Of(new Dictionary<string, int> { ["SHARD_LUNAR_MOTH"] = 60 }).Should().BeApproximately(20, 1e-9);
    }

    [Test]
    public async Task FiveMinutesOfTenFlowerTriplets_FoldWithAMoondewCostOfTenMoths()
    {
        var (folder, aggregates) = Make();
        var period = Collection(TimeSpan.FromMinutes(5), TenMoths());

        await folder.Fold(period, new StateObject(), Prices);

        var (wSeconds, itemCounts) = aggregates.PendingForTest(Task);
        LunarMothCount.Of(itemCounts).Should().BeApproximately(10, 1e-9, "4 books and 30 shards do not raise the flower count");
        wSeconds.Should().BeApproximately(10 * 5 * 60, 1e-6, "each moth counts for 5 minutes of three baited traps");
        Moth().ScaledFormulaCost(itemCounts, wSeconds / 3600, tag => Prices.GetValueOrDefault(tag))
            .Should().BeApproximately(10 * MoondewPrice, 1, "no Moondew was seen spent: one per moth is charged");
        var rate = TaskEstimator.RateFromAggregate(Moth(), new BucketAggregate { WSeconds = wSeconds, ItemCounts = itemCounts }, Prices);
        rate.Should().BeApproximately((Value(itemCounts) - 10 * MoondewPrice) / (wSeconds / 3600), 1);
    }

    [Test]
    public void SpentMoondewIsPartOfTheMothCost_NotChargedTwice()
    {
        var counts = TenMoths().ToDictionary(i => i.Key, i => (double)i.Value);
        counts["MOONDEW"] = -4;

        Moth().ScaledFormulaCost(counts, 5.0 / 60, tag => Prices.GetValueOrDefault(tag)).Should().BeApproximately(6 * MoondewPrice, 1);
    }

    [Test]
    public void CompactedFlowers_CountAs160EnchantedOnes()
    {
        // a sack compacting 160 flowers: -83 enchanted and +1 compacted of a kind is 77 of it
        var items = new Dictionary<string, int>
        {
            ["ENCHANTED_SUNFLOWER"] = -83, ["COMPACTED_SUNFLOWER"] = 1,
            ["ENCHANTED_MOONFLOWER"] = 77, ["ENCHANTED_WILD_ROSE"] = -83, ["COMPACTED_WILD_ROSE"] = 1
        };

        LunarMothCount.Of(items).Should().BeApproximately(1, 1e-9);
    }

    [Test]
    public async Task SixSecondBacklogOfTwelveSunsetBooks_PublishesNoMoreThanThePerMothNet()
    {
        var (folder, aggregates) = Make();
        var period = Collection(TimeSpan.FromSeconds(6), new() { ["ENCHANTMENT_ULTIMATE_SUNSET_1"] = 12, ["SHARD_LUNAR_MOTH"] = 2 });

        await folder.Fold(period, new StateObject(), Prices);

        var (wSeconds, itemCounts) = aggregates.PendingForTest(Task);
        wSeconds.Should().BeGreaterThan(0, "the backlog stands for the trap time of its moths, not 6 seconds that are too short to fold");
        var rate = TaskEstimator.RateFromAggregate(Moth(), new BucketAggregate { WSeconds = wSeconds, ItemCounts = itemCounts }, Prices);
        // the net of one moth at the 35% Sunset chance with a shard lassoed, 12 moths an hour of three traps
        var perMothNet = LunarMothCount.SunsetChance * SunsetPrice + ShardPrice - MoondewPrice;
        rate.Should().BeLessThanOrEqualTo(LunarMothTrappingTask.BaitsPerHour * perMothNet);
        // its 34 moths (12 books at 35%) count for 34 x 5 minutes in the "best zone" data as well
        var (zoneSeconds, _, _) = aggregates.PendingZoneForTest(Task, "The Garden");
        zoneSeconds.Should().BeApproximately(wSeconds, 1e-6);
    }

    [Test]
    public void BackToBackCollections_EachCountForTheirOwnMoths()
    {
        var first = Collection(TimeSpan.FromSeconds(30), TenMoths());
        var second = Collection(TimeSpan.FromSeconds(30), TenMoths());
        second.StartTime = first.EndTime;
        second.EndTime = second.StartTime.AddSeconds(30);

        Moth().WorkHours([first, second]).Should().BeApproximately(2 * 10 / LunarMothTrappingTask.BaitsPerHour, 1e-9);
    }
}
