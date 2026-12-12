using System;
using System.Collections.Concurrent;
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
/// Regression (next-batch-2026-12 item 4, user decision 2026-12-08): "Critter Safari Party (Loot Share)" took every run with a
/// loot share marker, own catches included (73% of Safari hours, 14.5M/h from the union of all four biomes). A loot share run
/// is now split by the biome each shard comes from: each biome task gets its shards with the run's full time, the values add
/// up to the run's, and a solo run stays with its biome.
/// </summary>
public class CritterSafariLootShareTests
{
    private const string Player = "aadcde4ae0714253b0a562aa13c9900e";
    private const string Forest = "Critter Safari: Forest";
    private const string Haunted = "Critter Safari: Haunted";

    private static readonly Dictionary<string, double> Prices = new()
    {
        ["SHARD_HIDEONFLOOR"] = 134_600, ["SHARD_FLUFFLING"] = 46_200, ["SHARD_HIDEONWALL"] = 139_100, ["SHARD_BLOODBAT"] = 5_000,
        ["ESSENCE_SAFARI"] = 1_000
    };

    private class FakeAggregates : TaskAggregateService
    {
        public List<(string task, long value)> Realized = new();
        public FakeAggregates() : base(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance) { }
        public override Task<TaskPlayerStatRow> GetPlayerStat(string playerUuid, string task) => System.Threading.Tasks.Task.FromResult<TaskPlayerStatRow>(null);
        public override System.Threading.Tasks.Task UpsertPlayerStat(TaskPlayerStatRow row) => System.Threading.Tasks.Task.CompletedTask;
        public override System.Threading.Tasks.Task AddRealized(string playerUuid, string task, DateTime foldTime, long value)
        {
            Realized.Add((task, value));
            return System.Threading.Tasks.Task.CompletedTask;
        }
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

    private static Period Run(Dictionary<string, int> items)
    {
        var value = items.Sum(i => i.Value * Prices.GetValueOrDefault(i.Key));
        return new Period
        {
            PlayerUuid = Player, Location = "Critter Safari", Profit = (long)value,
            StartTime = new DateTime(2026, 12, 8, 12, 0, 0), EndTime = new DateTime(2026, 12, 8, 12, 30, 0),
            ItemsCollected = items,
            DetectedTask = new TaskClassifier(new TaskRegistry()).Classify("Critter Safari", items, 30, prices: Prices)?.TaskName,
            ZoneSeconds = new() { ["Critter Safari"] = 1800 },
            ZoneValue = new() { ["Critter Safari"] = value }
        };
    }

    private static Dictionary<string, int> LootShareRun() => new()
    {
        ["SHARD_HIDEONFLOOR"] = 4, ["SHARD_FLUFFLING"] = 2, ["SHARD_HIDEONWALL"] = 3, ["SHARD_BLOODBAT"] = 5,
        ["ESSENCE_SAFARI"] = 40, [PseudoItems.SAFARI_LOOT_SHARE] = 10
    };

    [Test]
    public async Task LootShareRun_AddsEachBiomesShardsToItsBiomeTask_WithTheRunsTime()
    {
        var (folder, aggregates) = Make();
        var run = Run(LootShareRun());
        run.DetectedTask.Should().Be(Forest, "the most valuable biome wins the classification");

        await folder.Fold(run, new StateObject(), Prices);

        var forest = aggregates.PendingForTest(Forest);
        var haunted = aggregates.PendingForTest(Haunted);
        forest.wSeconds.Should().BeApproximately(1800, 1e-6, "every biome is covered by a party member for the whole run");
        haunted.wSeconds.Should().BeApproximately(1800, 1e-6);
        haunted.itemCounts.Should().BeEquivalentTo(new Dictionary<string, double> { ["SHARD_HIDEONWALL"] = 3, ["SHARD_BLOODBAT"] = 5 });
        forest.itemCounts.Should().BeEquivalentTo(new Dictionary<string, double>
        {
            ["SHARD_HIDEONFLOOR"] = 4, ["SHARD_FLUFFLING"] = 2, ["ESSENCE_SAFARI"] = 40, [PseudoItems.SAFARI_LOOT_SHARE] = 10
        }, "the run's other loot (and the zero value marker) stays with its classified biome");
        aggregates.PendingForTest("Critter Safari").wSeconds.Should().Be(0);
    }

    [Test]
    public async Task PeriodStillUnderTheRetiredLootShareName_WritesNoAggregate()
    {
        var (folder, aggregates) = Make();
        var run = Run(LootShareRun());
        run.DetectedTask = "Critter Safari Party (Loot Share)";

        await folder.Fold(run, new StateObject(), Prices);

        aggregates.PendingForTest("Critter Safari Party (Loot Share)").wSeconds.Should().Be(0);
        aggregates.PendingForTest(Forest).wSeconds.Should().Be(0);
        aggregates.Realized.Should().BeEmpty();
    }

    [Test]
    public async Task LootShareRun_SplitsItsValue_NotDoubled()
    {
        var (folder, aggregates) = Make();
        var run = Run(LootShareRun());

        await folder.Fold(run, new StateObject(), Prices);

        aggregates.Realized.Select(r => r.task).Should().BeEquivalentTo([Forest, Haunted]);
        aggregates.Realized.Sum(r => r.value).Should().BeCloseTo(run.Profit, 2);
        var zoneValue = aggregates.PendingZoneForTest(Forest, "Critter Safari").value + aggregates.PendingZoneForTest(Haunted, "Critter Safari").value;
        zoneValue.Should().BeApproximately(run.ZoneValue["Critter Safari"], 1);
        aggregates.PendingZoneForTest(Forest, "Critter Safari").wSeconds.Should().BeApproximately(1800, 1e-6);
    }

    [Test]
    public async Task SoloForestRun_StaysCritterSafariForest()
    {
        var (folder, aggregates) = Make();
        var run = Run(new() { ["SHARD_HIDEONFLOOR"] = 4, ["SHARD_FLUFFLING"] = 2, ["ESSENCE_SAFARI"] = 40 });
        run.DetectedTask.Should().Be(Forest);

        await folder.Fold(run, new StateObject(), Prices);

        aggregates.PendingForTest(Forest).itemCounts.Should().HaveCount(3);
        aggregates.PendingForTest(Forest).wSeconds.Should().BeApproximately(1800, 1e-6);
        aggregates.PendingForTest(Haunted).wSeconds.Should().Be(0);
    }

    [Test]
    public void RunWithoutTheMarker_IsNotSplit()
    {
        // without the marker a run can not be told apart from walking between biomes: it stays whole with its biome
        var items = LootShareRun();
        items.Remove(PseudoItems.SAFARI_LOOT_SHARE);
        var run = Run(items);

        CritterSafariLootShare.Parts(run, tag => Prices.GetValueOrDefault(tag)).Should().ContainSingle().Which.Should().BeSameAs(run);
    }

    [Test]
    public void RunOfUnpricedShards_KeepsItsValueWithTheHomeBiome()
    {
        var run = Run(LootShareRun());

        var parts = CritterSafariLootShare.Parts(run, _ => 0);

        parts.Should().HaveCount(2);
        parts.Sum(part => part.Profit).Should().Be(run.Profit);
        parts.Single(part => part.DetectedTask == Forest).Profit.Should().Be(run.Profit);
    }

    [TestCase(true, TestName = "LootShareSession_StaysOneRun_WhenTheLeadingBiomeChanges")]
    [TestCase(false, TestName = "SoloSession_IsFlushed_WhenTheLeadingBiomeChanges")]
    public void SessionOfARun_WhoseLeadingBiomeChanges(bool lootShare)
    {
        var service = new TaskSessionService(new TaskClassifier(new TaskRegistry()));
        var info = new ExtractedInfo();
        var t0 = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
        var forest = new Dictionary<string, int> { ["SHARD_HIDEONFLOOR"] = 4, ["SHARD_FLUFFLING"] = 2 };
        if (lootShare)
            forest[PseudoItems.SAFARI_LOOT_SHARE] = 6;

        service.Accumulate(info, Player, Fragment(forest, t0, 4), null, Prices, t0.AddMinutes(4)).Should().BeNull();
        info.CurrentSession.DetectedTask.Should().Be(Forest);
        // the Haunted shards now outweigh the Forest ones
        var flush = service.Accumulate(info, Player, Fragment(new() { ["SHARD_HIDEONWALL"] = 5 }, t0.AddMinutes(4), 4), null, Prices, t0.AddMinutes(8));

        if (!lootShare)
        {
            flush.Should().NotBeNull("a solo player who walks to another biome starts a new run");
            return;
        }
        flush.Should().BeNull("the party covers every biome for the whole run, it is split when folded");
        info.CurrentSession.Items.Should().ContainKeys("SHARD_HIDEONFLOOR", "SHARD_HIDEONWALL");
        info.CurrentSession.StartTime.Should().Be(t0);
    }

    private static Period Fragment(Dictionary<string, int> items, DateTime start, int minutes) => new()
    {
        PlayerUuid = Player, Location = "Critter Safari", Server = "test",
        StartTime = start, EndTime = start.AddMinutes(minutes), ItemsCollected = items
    };

    [Test]
    public async Task PersonalView_CountsOnlyTheBiomesOwnPartOfALootShareRun()
    {
        var run = Run(LootShareRun());
        var parameters = new TaskParams
        {
            TestTime = run.EndTime.AddMinutes(5),
            ExtractedInfo = new ExtractedInfo(),
            Formatter = new SimpleTaskFormatProvider(),
            Cache = new ConcurrentDictionary<Type, TaskParams.CalculationCache>(),
            LocationProfit = new() { ["Critter Safari"] = [run] },
            CleanPrices = Prices.ToDictionary(p => p.Key, p => (long)p.Value),
            BazaarPrices = [],
            Names = []
        };

        var result = await new TaskRegistry().GetByName(Haunted).Execute(parameters);

        result.Breakdown.Drops.Select(d => d.ItemTag).Should().BeEquivalentTo(["SHARD_HIDEONWALL", "SHARD_BLOODBAT"]);
        result.ProfitPerHour.Should().BeCloseTo((3 * 139_100 + 5 * 5_000) * 2, 3, "its shards over the run's 30 minutes");
    }
}
