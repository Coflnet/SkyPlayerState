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
/// Regression tests for retiring "Crimson Fishing (Hunting)" (2026-12-07). Lava sea creatures drop shards all the time,
/// so the split by shards (Crimson Fishing excluded shard periods, the Hunting variant required them) booked nearly every
/// Lord Jawbus and Thunder session as Hunting: Crimson Fishing showed 0.73M/h without fragments or Flash books.
/// </summary>
public class CrimsonFishingMergeTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly TaskClassifier Classifier = new(Registry);

    private static string NameAt(string zone, Dictionary<string, int> items, Dictionary<string, double> prices = null)
        => Classifier.Classify(zone, items, 10, prices: prices)?.TaskName;

    [Test]
    public void JawbusAndThunderLootWithShards_IsCrimsonFishing()
    {
        var items = new Dictionary<string, int> { ["MAGMA_LORD_FRAGMENT"] = 1, ["SHARD_THUNDER"] = 3, ["MAGMA_FISH"] = 40 };
        var prices = new Dictionary<string, double> { ["MAGMA_LORD_FRAGMENT"] = 3_200_000, ["SHARD_THUNDER"] = 6_000, ["MAGMA_FISH"] = 20 };

        NameAt("Stronghold", items).Should().Be("Crimson Fishing");
        NameAt("Stronghold", items, prices).Should().Be("Crimson Fishing");
    }

    [TestCase("SHARD_THUNDER")]
    [TestCase("SHARD_LORD_JAWBUS")]
    [TestCase("SHARD_LAVA_LEECH")]
    [TestCase("SHARD_TAURUS")]
    [TestCase("SHARD_FIRE_EEL")]
    [TestCase("SHARD_MAGMA_SLUG")]
    [TestCase("SHARD_LAVA_FLAME")]
    public void LavaSeaCreatureShard_AloneOrWithSpentBait_IsCrimsonFishing(string shard)
    {
        // no other lava evidence: each tag must detect the task on its own (a misspelled tag would leave it unclassified)
        NameAt("Crimson Isle", new() { [shard] = 2 }).Should().Be("Crimson Fishing");
        NameAt("Stronghold", new() { [shard] = 1, ["WHALE_BAIT"] = -1 }).Should().Be("Crimson Fishing");
    }

    [Test]
    public void LavaShardsWithOnlySpentBait_AreCrimsonFishing()
    {
        // production: 87 of these periods were unclassified, the Hunting variant needed a lava drop besides the shard
        NameAt("Crimson Fields", new() { ["SHARD_LORD_JAWBUS"] = 2, ["WHALE_BAIT"] = -1 }).Should().Be("Crimson Fishing");
        NameAt("Stronghold", new() { ["SHARD_THUNDER"] = 3 }).Should().Be("Crimson Fishing");
    }

    [Test]
    public void CrimsonFishingHunting_NoLongerExists()
    {
        Registry.GetByName("Crimson Fishing (Hunting)").Should().BeNull();
        TaskCatalog.Create().Values.Select(t => t.Name).Should().NotContain("Crimson Fishing (Hunting)");
        Registry.MethodTasks.Select(t => t.GetDetectionSignature())
            .Where(sig => sig.MethodName.StartsWith("Crimson Fishing", StringComparison.Ordinal))
            .Should().ContainSingle().Which.ExcludeShardItems.Should().BeFalse();
    }

    [Test]
    public void LavaShard_KeepsAKadaLeadPeriodWithCrimsonFishing()
    {
        // Kada Leads are fished up in lava too; the lava veto of Kada Knight now also knows the sea creature shards
        NameAt("Crimson Isle", new() { ["KADA_LEAD"] = 1 }).Should().Be("Kada Knight");
        NameAt("Crimson Isle", new() { ["KADA_LEAD"] = 1, ["SHARD_THUNDER"] = 1 }).Should().Be("Crimson Fishing");
    }

    [TestCase("Stronghold", "SHARD_BEZAL", "Bezal (Hunting)")]
    [TestCase("Burning Desert", "SHARD_FLAMING_SPIDER", "Flaming Spider (Hunting)")]
    [TestCase("Stronghold", "SHARD_WITHER_SPECTER", "Wither Specter (Hunting)")]
    public void OtherCrimsonShards_StayWithTheirHuntingTask(string zone, string shard, string task)
        => NameAt(zone, new() { [shard] = 5 }).Should().Be(task);

    [Test]
    public void MysticMarshLavaCatchesWithMycelium_AreCrimsonFishing_MiningStaysMycelium()
    {
        // production 2026-12: lava fishing at the Mystic Marsh catches a few dozen Mycelium beside trophy fish and spent bait
        var fishing = new Dictionary<string, int>
        {
            ["MYCEL"] = 17, ["NETHERRACK"] = 44, ["LAVA_HORSE_SILVER"] = 3, ["BLOBFISH_BRONZE"] = 2, ["HOT_BAIT"] = -6
        };
        var prices = new Dictionary<string, double> { ["MYCEL"] = 10, ["NETHERRACK"] = 3 };

        NameAt("Mystic Marsh", fishing, prices).Should().Be("Crimson Fishing");
        NameAt("Mystic Marsh", new() { ["MYCEL"] = 4_000 }, prices).Should().Be("Mycelium");
    }

    [Test]
    public void RetiredTasks_MapTheHuntingVariantToCrimsonFishing()
    {
        RetiredTasks.Current("Crimson Fishing (Hunting)").Should().Be("Crimson Fishing");
        RetiredTasks.Current("crimson fishing (hunting)").Should().Be("Crimson Fishing");
        RetiredTasks.Current("Galatea Fishing (Hunting)").Should().Be("Galatea Fishing (Hunting)");
        RetiredTasks.Current(null).Should().BeNull();
    }

    [Test]
    public void StoredHuntingRows_AreReadAsCrimsonFishing()
    {
        var day = DateTime.UtcNow.Date;
        var merged = new Dictionary<(string, byte), BucketAggregate>();

        TaskAggregateService.MergeDayRow(merged, Row("Crimson Fishing", day, 3600, "MAGMA_FISH", 900), 1);
        TaskAggregateService.MergeDayRow(merged, Row("Crimson Fishing (Hunting)", day, 1800, "MAGMA_LORD_FRAGMENT", 2), 1);

        merged.Keys.Should().Equal(("Crimson Fishing", (byte)2));
        var aggregate = merged[("Crimson Fishing", 2)];
        aggregate.TaskName.Should().Be("Crimson Fishing");
        aggregate.WSeconds.Should().Be(5400);
        aggregate.ItemCounts.Should().ContainKeys("MAGMA_FISH", "MAGMA_LORD_FRAGMENT");
    }

    [Test]
    public void StoredHuntingZoneRows_AreReadAsCrimsonFishing()
    {
        var day = DateTime.UtcNow.Date;
        var merged = new Dictionary<string, Dictionary<string, ZoneAggregate>>();

        TaskAggregateService.MergeZoneRow(merged, ZoneRow("Crimson Fishing", day, 3600, 4_000_000, "a"), 1);
        TaskAggregateService.MergeZoneRow(merged, ZoneRow("Crimson Fishing (Hunting)", day, 1800, 6_000_000, "b"), 1);

        merged.Keys.Should().Equal("Crimson Fishing");
        var zone = merged["Crimson Fishing"].Should().ContainSingle().Which.Value;
        zone.Zone.Should().Be("Stronghold");
        zone.WSeconds.Should().Be(5400);
        zone.Value.Should().Be(10_000_000);
        zone.Contributors.Should().BeEquivalentTo(["a", "b"]);
    }

    [Test]
    public void SessionSavedAsHuntingBeforeDeploy_ContinuesAsCrimsonFishing()
    {
        var service = new TaskSessionService(Classifier);
        var info = new ExtractedInfo();
        var t0 = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var fishing = new Dictionary<string, int> { ["MAGMA_FISH"] = 40, ["SHARD_THUNDER"] = 1 };
        service.Accumulate(info, Player, Fragment(fishing, t0, t0.AddMinutes(4)), null, null, t0.AddMinutes(4));
        // the state blob still holds the session under the old name
        info.CurrentSession.DetectedTask = "Crimson Fishing (Hunting)";

        var flushed = service.Accumulate(info, Player, Fragment(fishing, t0.AddMinutes(4), t0.AddMinutes(8)), null, null, t0.AddMinutes(8));

        flushed.Should().BeNull("the running session is the same activity, not a different task");
        info.CurrentSession.DetectedTask.Should().Be("Crimson Fishing");
        info.CurrentSession.Items["MAGMA_FISH"].Should().Be(80);
    }

    [Test]
    public async Task SessionStillNamedHuntingAtDeploy_FoldsIntoCrimsonFishing()
    {
        var aggregates = new FakeAggregates();
        var folder = MakeFolder(aggregates);
        var start = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var period = new Period
        {
            PlayerUuid = Player, Location = "Stronghold", DetectedTask = "Crimson Fishing (Hunting)",
            StartTime = start, EndTime = start.AddMinutes(10), Profit = 3_300_000,
            ItemsCollected = new() { ["MAGMA_LORD_FRAGMENT"] = 1, ["SHARD_THUNDER"] = 2, ["MAGMA_FISH"] = 120 }
        };
        var prices = new Dictionary<string, double> { ["MAGMA_LORD_FRAGMENT"] = 3_200_000, ["SHARD_THUNDER"] = 6_000, ["MAGMA_FISH"] = 20 };

        await folder.Fold(period, new StateObject(), prices);

        aggregates.StatTasks.Should().OnlyContain(task => task == "Crimson Fishing");
        aggregates.PendingForTest("Crimson Fishing (Hunting)").wSeconds.Should().Be(0);
        var (seconds, items) = aggregates.PendingForTest("Crimson Fishing");
        seconds.Should().BeGreaterThan(0);
        items.Should().ContainKeys("MAGMA_FISH", "SHARD_THUNDER");
    }

    private const string Player = "aadcde4ae0714253b0a562aa13c9900e";

    private static Period Fragment(Dictionary<string, int> items, DateTime start, DateTime end) => new()
    {
        PlayerUuid = Player, Location = "Stronghold", Server = "test", StartTime = start, EndTime = end, ItemsCollected = new(items)
    };

    private static TaskZoneAggregateRow ZoneRow(string task, DateTime day, double seconds, double value, string player) => new()
    {
        TaskName = task, DayBucket = day, Zone = "Stronghold", InstanceId = "test", WSeconds = seconds, Value = value,
        Periods = 1, Players = [player]
    };

    private static TaskBucketAggregateRow Row(string task, DateTime day, double seconds, string tag, double count) => new()
    {
        TaskName = task, DayBucket = day, Bucket = 2, InstanceId = "test", WSeconds = seconds, WPeriods = 1,
        ItemCounts = new() { [tag] = count }
    };

    private class FakeAggregates : TaskAggregateService
    {
        public readonly List<string> StatTasks = [];

        public FakeAggregates() : base(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance)
        {
        }

        public override System.Threading.Tasks.Task AddRealized(string playerUuid, string task, DateTime foldTime, long value)
            => System.Threading.Tasks.Task.CompletedTask;
        public override Task<TaskPlayerStatRow> GetPlayerStat(string playerUuid, string task)
        {
            StatTasks.Add(task);
            return Task.FromResult<TaskPlayerStatRow>(null);
        }

        public override Task UpsertPlayerStat(TaskPlayerStatRow row)
        {
            StatTasks.Add(row.TaskName);
            return Task.CompletedTask;
        }
    }

    private static TaskPeriodFolder MakeFolder(TaskAggregateService aggregates)
    {
        var transactions = new Moq.Mock<ITransactionService>();
        transactions.Setup(t => t.GetTransactions(Moq.It.IsAny<Guid>(), Moq.It.IsAny<TimeSpan>(), Moq.It.IsAny<DateTime>()))
            .Returns(Task.FromResult<IEnumerable<Transaction>>(new List<Transaction>()));
        return new TaskPeriodFolder(aggregates,
            new StatScoreService(null, NullLogger<StatScoreService>.Instance), Registry,
            new CoinValueRegistry(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<CoinValueRegistry>.Instance),
            transactions.Object, NullLogger<TaskPeriodFolder>.Instance);
    }
}
