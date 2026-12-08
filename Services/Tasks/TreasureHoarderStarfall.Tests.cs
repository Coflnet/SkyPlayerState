using System.Collections.Generic;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Starfall also drops from the Star Sentry and mining near a Fallen Star (wiki), so it can't detect Treasure Hoarder hunting.</summary>
public class TreasureHoarderStarfallTests
{
    private static readonly TaskClassifier Classifier = new(new TaskRegistry());

    private static string NameAt(string zone, Dictionary<string, int> items) => Classifier.Classify(zone, items, 10)?.TaskName;

    [Test]
    public void StarfallWithoutTheShard_IsNotTreasureHoarderHunting()
        => NameAt("Upper Mines", new() { ["STARFALL"] = 40, ["ENCHANTED_MITHRIL"] = 30 }).Should().NotBe("Treasure Hoarder (Hunting)");

    [Test]
    public void ShardWithStarfall_IsTreasureHoarderHunting()
        => NameAt("Upper Mines", new() { ["SHARD_TREASURE_HOARDER"] = 4, ["STARFALL"] = 6 }).Should().Be("Treasure Hoarder (Hunting)");

    [Test]
    public void StarfallStillCountsAsLootOfAPeriodWithTheShard()
        => TaskPeriodFolder.FilterOwnedItems(new() { ["SHARD_TREASURE_HOARDER"] = 4, ["STARFALL"] = 6 },
            (MethodTask)new TaskRegistry().GetByName("Treasure Hoarder (Hunting)")).Keys.Should().Contain("STARFALL");
}
