using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Ghosts and Bayou fishing were two tasks each, split by whether a shard dropped (<see cref="RetiredTasks"/>).</summary>
public class ShardSplitMergeTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly TaskClassifier Classifier = new(Registry);

    [TestCase("Ghost (Hunting)", "Ghost (The Mist)")]
    [TestCase("Bayou Fishing (Hunting)", "Bayou Fishing")]
    public void RetiredSplit_IsReadUnderItsSuccessor(string retired, string successor)
    {
        RetiredTasks.Current(retired).Should().Be(successor);
        Registry.GetByName(retired).Should().BeNull();
        Registry.GetByName(successor).Should().NotBeNull();
    }

    [TestCase("The Mist", "SHARD_GHOST", "SORROW", "Ghost (The Mist)")]
    [TestCase("Backwater Bayou", "SHARD_TITANOBOA", "RAW_FISH", "Bayou Fishing")]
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
    public void MergedTask_ExplainsHowToGetTheShard(string task)
        => string.Join(" ", Registry.GetByName(task).StepsForTest.Select(s => s.Text)).Should().Contain("Charm Chance");

    [Test]
    public async Task PersonalStats_OfAMergedTask_AreTheLongerHistory()
    {
        List<TaskPlayerStatRow> rows =
        [
            new() { TaskName = "Ghost (The Mist)", CumulativeMinutes = 5 }, new() { TaskName = "Ghost (Hunting)", CumulativeMinutes = 60 },
            new() { TaskName = "Bayou Fishing (Hunting)", CumulativeMinutes = 30 }
        ];

        var stats = await TaskEstimator.LoadPlayerStats(Guid.NewGuid(), _ => Task.FromResult(rows), TimeSpan.FromSeconds(5), NullLogger.Instance);

        stats.Keys.Should().BeEquivalentTo("Ghost (The Mist)", "Bayou Fishing");
        stats["Ghost (The Mist)"].CumulativeMinutes.Should().Be(60);
    }

    /// <summary>A hotspot catch still is its own task, with a shard too.</summary>
    [Test]
    public void BayouHotspot_StaysSeparate()
        => Classifier.Classify("Backwater Bayou", new() { ["BLUE_RING"] = 1, ["RAW_FISH"] = 100, ["SHARD_TITANOBOA"] = 1 }, 15)!
            .TaskName.Should().Be("Bayou Hotspot Fishing");
}
