using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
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

    /// <summary>A hotspot catch still is its own task, with a shard too.</summary>
    [Test]
    public void BayouHotspot_StaysSeparate()
        => Classifier.Classify("Backwater Bayou", new() { ["BLUE_RING"] = 1, ["RAW_FISH"] = 100, ["SHARD_TITANOBOA"] = 1 }, 15)!
            .TaskName.Should().Be("Bayou Hotspot Fishing");
}
