using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Ghosts, Bayou and water fishing were two tasks each, split by whether a shard dropped (<see cref="RetiredTasks"/>).</summary>
public class ShardSplitMergeTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly TaskClassifier Classifier = new(Registry);

    [TestCase("Ghost (Hunting)", "Ghost (The Mist)")]
    [TestCase("Bayou Fishing (Hunting)", "Bayou Fishing")]
    [TestCase("Water Fishing (Hunting)", "Water Fishing")]
    public void RetiredSplit_IsReadUnderItsSuccessor(string retired, string successor)
    {
        RetiredTasks.Current(retired).Should().Be(successor);
        Registry.GetByName(retired).Should().BeNull();
        Registry.GetByName(successor).Should().NotBeNull();
    }

    [TestCase("The Mist", "SHARD_GHOST", "SORROW", "Ghost (The Mist)")]
    [TestCase("Backwater Bayou", "SHARD_TITANOBOA", "RAW_FISH", "Bayou Fishing")]
    [TestCase("Fishing Outpost", "SHARD_WATER_HYDRA", "RAW_FISH", "Water Fishing")]
    [TestCase("Spider's Den", "SHARD_SEA_WITCH", "RAW_FISH", "Water Fishing")]
    public void WhichDropIsWorthMore_DoesNotPickTheTask(string zone, string shard, string loot, string task)
    {
        var items = new Dictionary<string, int> { [shard] = 5, [loot] = 5 };
        foreach (var dearer in new[] { shard, loot })
        {
            var prices = new Dictionary<string, double> { [shard] = 1_000, [loot] = 1_000 };
            prices[dearer] = 1_000_000;
            Classifier.Classify(zone, items, 15, prices: prices)!.TaskName.Should().Be(task);
        }
    }

    [Test]
    public void GhostShards_AreIncomeOfTheGhostTask()
        => ((MethodTask)Registry.GetByName("Ghost (The Mist)")).FormulaDropsForTest.Select(d => d.ItemTag)
            .Should().Contain(["SHARD_GHOST", "SORROW", "VOLTA", "PLASMA"]);

    /// <summary>Mithril Grubbers in the Abandoned Quarry drop Plasma too: no Ghost farming outside The Mist.</summary>
    [Test]
    public void PlasmaOutsideTheMist_IsNoGhostFarming()
        => Classifier.Classify("Abandoned Quarry", new() { ["MITHRIL_ORE"] = 8, ["RAW_FISH"] = 1, ["PLASMA"] = 1 }, 15,
                prices: new() { ["PLASMA"] = 1_000_000 })?.TaskName.Should().NotBe("Ghost (The Mist)");

    [TestCase("Ghost (The Mist)")]
    [TestCase("Bayou Fishing")]
    [TestCase("Water Fishing")]
    public void MergedTask_ExplainsHowToGetTheShard(string task)
        => string.Join(" ", Registry.GetByName(task).StepsForTest.Select(s => s.Text)).Should().Contain("Charm Chance");

    [Test]
    public async Task PersonalStats_OfAMergedTask_AreTheHistoryThatStillCountsMost()
    {
        List<TaskPlayerStatRow> rows =
        [
            Row("Ghost (The Mist)", 5, 0), Row("Ghost (Hunting)", 60, 1),
            Row("Bayou Fishing", 90, 0), Row("Bayou Fishing (Hunting)", 100, 13),
            Row("Water Fishing", 5, 0), Row("Water Fishing (Hunting)", 80, 0)
        ];

        var stats = await TaskEstimator.LoadPlayerStats(Guid.NewGuid(), _ => Task.FromResult(rows), TimeSpan.FromSeconds(5), NullLogger.Instance);

        stats.Keys.Should().BeEquivalentTo("Ghost (The Mist)", "Bayou Fishing", "Water Fishing");
        stats["Ghost (The Mist)"].CumulativeMinutes.Should().Be(60);
        stats["Bayou Fishing"].CumulativeMinutes.Should().Be(90, "100 minutes from 13 days ago count as 28");
        stats["Water Fishing"].CumulativeMinutes.Should().Be(80);
    }

    /// <summary>
    /// Hunting stats made the old Ghost task's stat buckets, combat stats make the successor's, so its rows only count for
    /// the overall rate. The Bayou and water tasks all use the fishing stats, so those rows keep their bucket.
    /// </summary>
    [TestCase("Ghost (Hunting)", "Ghost (The Mist)", StatScoreService.UnknownBucket)]
    [TestCase("Bayou Fishing (Hunting)", "Bayou Fishing", (byte)0)]
    [TestCase("Water Fishing (Hunting)", "Water Fishing", (byte)0)]
    public void StoredRows_KeepTheirBucketOnlyWhenItMeansTheSame(string retired, string successor, byte expected)
    {
        var merged = new Dictionary<(string, byte), BucketAggregate>();
        TaskAggregateService.MergeDayRow(merged,
            new() { TaskName = retired, DayBucket = DateTime.UtcNow.Date, Bucket = 0, InstanceId = "test", WSeconds = 3600 }, 1);

        merged.Keys.Should().Equal((successor, expected));
        TaskEstimator.MergeBuckets(merged, successor).WSeconds.Should().Be(3600);
    }

    private static TaskPlayerStatRow Row(string task, double minutes, int daysAgo)
        => new() { TaskName = task, CumulativeMinutes = minutes, LastFold = DateTime.UtcNow.AddDays(-daysAgo) };

    /// <summary>Water with its own shard task is no Water Fishing, and its shards stay there.</summary>
    [TestCase("Jungle", "SHARD_ABYSSAL_MINER", "Crystal Hollows Fishing (Hunting)")]
    [TestCase("Mystic Marsh", "SHARD_LORD_JAWBUS", "Crimson Fishing")]
    [TestCase("Murkwater Loch", "SHARD_SALMON", "Galatea Fishing (Hunting)")]
    public void OtherWaters_KeepTheirShardPeriods(string zone, string shard, string task)
        => Classifier.Classify(zone, new() { ["RAW_FISH"] = 100, [shard] = 3 }, 15)!.TaskName.Should().Be(task);

    /// <summary>A hotspot catch still is its own task, with a shard too.</summary>
    [Test]
    public void BayouHotspot_StaysSeparate()
        => Classifier.Classify("Backwater Bayou", new() { ["BLUE_RING"] = 1, ["RAW_FISH"] = 100, ["SHARD_TITANOBOA"] = 1 }, 15)!
            .TaskName.Should().Be("Bayou Hotspot Fishing");
}
