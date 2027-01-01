using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Flexbone is a Tomb Floodway fishing treasure; mixed fish-then-chop periods carried ~2.2/h into Fig and Mangrove Foraging.</summary>
public class SourceRestrictedLootTests
{
    private static readonly TaskRegistry Registry = new();
    private static MethodTask Task(string name) => (MethodTask)Registry.GetByName(name);

    [TestCase("Fig Foraging")]
    [TestCase("Mangrove Foraging")]
    public void Flexbone_IsDroppedFromForaging(string taskName)
    {
        var items = new Dictionary<string, int> { ["ENCHANTED_FIG_LOG"] = 100, ["MANGROVE_LOG"] = 100, ["FLEXBONE"] = 1 };

        TaskPeriodFolder.FilterOwnedItems(items, Task(taskName)).Keys.Should().NotContain("FLEXBONE");
    }

    [Test]
    public void Flexbone_IsKeptInGalateaFishing()
    {
        var items = new Dictionary<string, int> { ["WET_WATER"] = 2, ["FLEXBONE"] = 1 };

        TaskPeriodFolder.FilterOwnedItems(items, Task("Galatea Fishing")).Keys.Should().Contain("FLEXBONE");
    }

    [Test]
    public void StoredFlexboneInForaging_IsOutOfItsRate()
    {
        var prices = new Dictionary<string, double> { ["ENCHANTED_FIG_LOG"] = 1_000, ["FLEXBONE"] = 5_000_000 };
        var agg = new BucketAggregate { WSeconds = 3_600, ItemCounts = new() { ["ENCHANTED_FIG_LOG"] = 100, ["FLEXBONE"] = 2 } };

        TaskEstimator.RateFromAggregate(Task("Fig Foraging"), agg, prices).Should().BeApproximately(100_000, 1e-6);
    }

    [Test]
    public void StoredFlexboneInTheRarePool_IsOutOfForagingRateAndDrops()
    {
        var prices = new Dictionary<string, double> { ["ENCHANTED_FIG_LOG"] = 1_000, ["FLEXBONE"] = 5_000_000 };
        var agg = new BucketAggregate { WSeconds = 3_600, ItemCounts = new() { ["ENCHANTED_FIG_LOG"] = 100 }, RareCoins = 5_000_000 };
        agg.RareItemCoins["FLEXBONE"] = 5_000_000;

        TaskEstimator.RateFromAggregate(Task("Fig Foraging"), agg, prices).Should().BeApproximately(100_000, 1e-6);
        TaskEstimator.BuildRareDrops(Task("Fig Foraging"), agg, prices).Select(d => d.ItemTag).Should().NotContain("FLEXBONE");
    }

    // ── Jungle Key: one per Key Guardian, spent for a Crystal Nucleus run (wiki Key_Guardian) ──

    [TestCase("Thyst Mining", false)]
    [TestCase("Jungle Powder Mining", false)]
    [TestCase("Key Guardian", true)]
    [TestCase("Garden Visitors", true)]
    public void JungleKey_IsOnlyKeptWhereItDrops(string taskName, bool kept)
    {
        var items = new Dictionary<string, int> { ["FLAWED_AMETHYST_GEM"] = 100, ["JUNGLE_KEY"] = 3 };

        TaskPeriodFolder.FilterOwnedItems(items, Task(taskName)).ContainsKey("JUNGLE_KEY").Should().Be(kept);
    }

    // ── Crystal Fragment: Zealots, End Stone Protector, dragon crystals (wiki) - not Obsidian Defenders, Seers, Bruisers ──

    [TestCase("Obsidian Defender (Hunting)")]
    [TestCase("Seer")]
    [TestCase("Bruiser (Hunting)")]
    public void CrystalFragment_IsDroppedFromOtherEndMobs(string taskName)
    {
        var items = new Dictionary<string, int> { ["SHARD_OBSIDIAN_DEFENDER"] = 10, ["CRYSTAL_FRAGMENT"] = 1 };

        TaskPeriodFolder.FilterOwnedItems(items, Task(taskName)).Keys.Should().NotContain("CRYSTAL_FRAGMENT");
    }

    [TestCase("Zealot (Hunting)")]
    [TestCase("Zealots (FD)")]
    [TestCase("Ender Dragon")]
    public void CrystalFragment_IsKeptWhereItDrops(string taskName)
    {
        var items = new Dictionary<string, int> { ["SHARD_ZEALOT"] = 10, ["CRYSTAL_FRAGMENT"] = 1 };

        TaskPeriodFolder.FilterOwnedItems(items, Task(taskName)).Keys.Should().Contain("CRYSTAL_FRAGMENT");
    }
}
