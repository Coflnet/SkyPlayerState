using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Event drops (Spooky Festival candy, Fishing Festival sharks) inflated the year-round rate of every task players ran
/// during the event (production 2026-12-08: Barn Animals 9.67M/h with 99% Spooky drops).
/// </summary>
public class EventOnlyLootTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly TaskClassifier Classifier = new(Registry);
    private static MethodTask Task(string name) => (MethodTask)Registry.GetByName(name);
    private static string NameAt(string zone, Dictionary<string, int> items) => Classifier.Classify(zone, items, 10)?.TaskName;

    private static readonly Dictionary<string, double> Prices = new()
    {
        ["PURPLE_CANDY"] = 100_000, ["GREEN_CANDY"] = 20_000, ["ECTOPLASM"] = 500_000, ["PUMPKIN_GUTS"] = 100_000,
        ["GREAT_WHITE_SHARK_TOOTH"] = 3_000_000, ["SHARK_FIN"] = 50_000, ["RAW_FISH"] = 5, ["INK_SACK"] = 3, ["ENCHANTED_ENDSTONE"] = 100
    };

    [Test]
    public void BarnPeriodWithCandy_IsTheSpookyTask()
        => NameAt("The Barn", new() { ["PURPLE_CANDY"] = 20, ["GREEN_CANDY"] = 100, ["PUMPKIN_GUTS"] = 50, ["LEATHER"] = 40 })
            .Should().Be("Spooky Festival Candy Farming");

    [Test]
    public void BarnPeriodWithOnlyCandyAndLeather_IsNotBarnAnimals()
        => NameAt("The Barn", new() { ["GREEN_CANDY"] = 100, ["LEATHER"] = 400, ["RAW_BEEF"] = 300 })
            .Should().NotBe("Barn Animals");

    [Test]
    public void NormalBarnPeriod_IsStillBarnAnimals()
        => NameAt("The Barn", new() { ["LEATHER"] = 400, ["RAW_BEEF"] = 300 }).Should().Be("Barn Animals");

    [TestCase("Flare (Hunting)")]
    [TestCase("End Stone Mining")]
    [TestCase("Barn Animals")]
    public void PermanentTasks_DropSpookyLoot(string taskName)
    {
        var items = new Dictionary<string, int> { ["ENCHANTED_ENDSTONE"] = 100, ["PURPLE_CANDY"] = 9, ["ECTOPLASM"] = 4, ["PUMPKIN_GUTS"] = 3 };

        TaskPeriodFolder.FilterOwnedItems(items, Task(taskName)).Keys.Should().NotContain(EventOnlyLoot.SpookyFestival);
    }

    [TestCase("Spooky Festival Candy Farming")]
    [TestCase("Spooky Fishing")]
    public void SpookyTasks_KeepTheirLoot(string taskName)
    {
        var items = new Dictionary<string, int> { ["PURPLE_CANDY"] = 9, ["ECTOPLASM"] = 4, ["PUMPKIN_GUTS"] = 3, ["GREEN_CANDY"] = 2 };

        TaskPeriodFolder.FilterOwnedItems(items, Task(taskName)).Keys.Should().BeEquivalentTo(items.Keys);
    }

    [Test]
    public void StoredSpookyDropsInAPermanentTask_AreOutOfItsRate()
    {
        var counts = new Dictionary<string, double> { ["ENCHANTED_ENDSTONE"] = 1_000, ["PURPLE_CANDY"] = 30, ["ECTOPLASM"] = 20 };
        var agg = new BucketAggregate { WSeconds = 3_600, ItemCounts = new(counts) };
        var withoutEvent = new BucketAggregate { WSeconds = 3_600, ItemCounts = new() { ["ENCHANTED_ENDSTONE"] = 1_000 } };
        var task = Task("End Stone Mining");

        TaskEstimator.RateFromAggregate(task, agg, Prices).Should().BeApproximately(TaskEstimator.RateFromAggregate(task, withoutEvent, Prices), 1e-6);
        TaskEstimator.BuildDrops(task, counts, 3_600, Prices).Select(d => d.ItemTag).Should().NotContain(EventOnlyLoot.SpookyFestival);
    }

    [Test]
    public void SpookyTask_StillCountsItsLootInTheRate()
    {
        var agg = new BucketAggregate { WSeconds = 3_600, ItemCounts = new() { ["PURPLE_CANDY"] = 10 } };

        TaskEstimator.RateFromAggregate(Task("Spooky Festival Candy Farming"), agg, Prices).Should().BeApproximately(1_000_000, 1e-6);
    }

    // ── Fishing Festival ──

    [Test]
    public void FestivalPeriod_IsFestivalFishing_NormalWaterPeriodIsWaterFishing()
    {
        NameAt("Hub", new() { ["RAW_FISH"] = 100, ["GREAT_WHITE_SHARK_TOOTH"] = 1, ["SHARK_FIN"] = 3 }).Should().Be("Festival Fishing");
        NameAt("Hub", new() { ["RAW_FISH"] = 100, ["WATER_LILY"] = 20 }).Should().Be("Water Fishing");
    }

    [Test]
    public void FestivalPeriodWithShards_DoesNotBecomeWaterFishingHunting()
        => NameAt("Hub", new() { ["RAW_FISH"] = 100, ["SHARD_FISHY"] = 2, ["NURSE_SHARK_TOOTH"] = 4 }).Should().Be("Festival Fishing");

    [Test]
    public void FestivalFishing_IsGatedOnTheFishingFestival()
        => Task("Festival Fishing").RequiredEvent.Should().BeSameAs(SkyblockEvents.FishingFestival);

    [TestCase("Water Fishing")]
    [TestCase("Bayou Fishing")]
    [TestCase("Galatea Fishing")]
    public void SharkLoot_IsOutOfPermanentFishingRates(string taskName)
    {
        var items = new Dictionary<string, int> { ["RAW_FISH"] = 100, ["GREAT_WHITE_SHARK_TOOTH"] = 1, ["SHARK_FIN"] = 3, ["TIGER_SHARK_TOOTH"] = 2 };

        TaskPeriodFolder.FilterOwnedItems(items, Task(taskName)).Keys.Should().NotContain(EventOnlyLoot.FishingFestival);
    }

    [Test]
    public void FestivalFishing_KeepsTheSharkLoot()
        => TaskPeriodFolder.FilterOwnedItems(new() { ["GREAT_WHITE_SHARK_TOOTH"] = 1, ["SHARK_FIN"] = 3 }, Task("Festival Fishing"))
            .Keys.Should().BeEquivalentTo(["GREAT_WHITE_SHARK_TOOTH", "SHARK_FIN"]);

    [Test]
    public void SharkValue_IsOutOfWaterFishingRate()
    {
        var counts = new Dictionary<string, double> { ["RAW_FISH"] = 1_000, ["GREAT_WHITE_SHARK_TOOTH"] = 2 };
        var agg = new BucketAggregate { WSeconds = 3_600, ItemCounts = new(counts) };

        TaskEstimator.RateFromAggregate(Task("Water Fishing"), agg, Prices).Should().BeApproximately(5_000, 1e-6);
    }

    private static BucketAggregate WithToothInRarePool(bool promoted)
    {
        var agg = new BucketAggregate { WSeconds = 3_600, ItemCounts = new() { ["RAW_FISH"] = 1_000 } };
        agg.RareContributors.UnionWith(["a", "b", "c", "d", "e"]);
        if (promoted)
            agg.PromotedUndeclaredItemCoins["GREAT_WHITE_SHARK_TOOTH"] = 9_000_000;
        else
        {
            agg.RareCoins = 9_000_000;
            agg.RareItemCoins["GREAT_WHITE_SHARK_TOOTH"] = 9_000_000;
        }
        return agg;
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void SharkToothInTheRarePool_IsOutOfWaterFishingRateAndDrops(bool fullValueRates, bool promoted)
    {
        TaskRateOptions.FullValueRates = fullValueRates;
        try
        {
            var agg = WithToothInRarePool(promoted);

            TaskEstimator.RateFromAggregate(Task("Water Fishing"), agg, Prices).Should().BeApproximately(5_000, 1e-6);
            TaskEstimator.BuildRareDrops(Task("Water Fishing"), agg, Prices).Select(d => d.ItemTag).Should().NotContain("GREAT_WHITE_SHARK_TOOTH");
        }
        finally
        {
            TaskRateOptions.FullValueRates = false;
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SharkToothInTheRarePool_StaysInFestivalFishing(bool fullValueRates)
    {
        TaskRateOptions.FullValueRates = fullValueRates;
        try
        {
            var agg = WithToothInRarePool(false);

            TaskEstimator.RateFromAggregate(Task("Festival Fishing"), agg, Prices).Should().BeGreaterThan(8_000_000);
            TaskEstimator.BuildRareDrops(Task("Festival Fishing"), agg, Prices).Select(d => d.ItemTag).Should().Contain("GREAT_WHITE_SHARK_TOOTH");
        }
        finally
        {
            TaskRateOptions.FullValueRates = false;
        }
    }

    [Test]
    public void BazaarAlleyPeriodWithSharkFins_IsNotFestivalFishing()
        => NameAt("Bazaar Alley", new() { ["SHARK_FIN"] = 40, ["ENCHANTED_SHARK_FIN"] = 2 }).Should().NotBe("Festival Fishing");

    [TestCase("Jungle")]
    [TestCase("Mithril Deposits")]
    public void CrystalHollowsSharkPeriod_IsFestivalFishing(string zone)
        => NameAt(zone, new() { ["RAW_FISH"] = 100, ["SHARK_FIN"] = 40, ["GREAT_WHITE_SHARK_TOOTH"] = 1 }).Should().Be("Festival Fishing");

    [Test]
    public void GoblinHoldoutSharkPeriod_IsNotFestivalFishing()
        => NameAt("Goblin Holdout", new() { ["RAW_FISH"] = 100, ["SHARK_FIN"] = 40 }).Should().NotBe("Festival Fishing");

    [Test]
    public void ParkSquidMath_CountsCompactedInkAsTheSacksItIsMadeOf()
        => NameAt("The Park", new() { ["ENCHANTED_INK_SACK"] = 5, ["INK_SACK"] = 20, ["RAW_FISH"] = 60 }).Should().Be("Park Squid Fishing");

    // ── Park squid ──

    [TestCase("Birch Park")]
    [TestCase("Spruce Woods")]
    [TestCase("Dark Thicket")]
    [TestCase("The Park")]
    public void ParkSquidPeriod_IsParkSquidFishing(string zone)
        => NameAt(zone, new() { ["INK_SACK"] = 300, ["RAW_FISH"] = 20 }).Should().Be("Park Squid Fishing");

    [Test]
    public void MostlyRawFishParkPeriod_StaysWaterFishing()
        => NameAt("Birch Park", new() { ["INK_SACK"] = 30, ["RAW_FISH"] = 300 }).Should().Be("Water Fishing");

    [Test]
    public void HubInkPeriod_StaysWaterFishing()
        => NameAt("Village", new() { ["INK_SACK"] = 300, ["RAW_FISH"] = 20 }).Should().Be("Water Fishing");

    // ── Mining Fiesta ──

    [TestCase("Glacite Mineshafts")]
    [TestCase("Ruby Mining")]
    [TestCase("Peridot Mining")]
    public void FiestaLoot_IsOutOfMiningRates(string taskName)
    {
        var items = new Dictionary<string, int> { ["HARD_STONE"] = 1_000, ["GLOSSY_GEMSTONE"] = 3, ["REFINED_MINERAL"] = 2 };

        TaskPeriodFolder.FilterOwnedItems(items, Task(taskName)).Keys.Should().NotContain(EventOnlyLoot.MiningFiesta);
    }

    [Test]
    public void GlossyGemstone_IsNotInAMiningTasksRate()
    {
        var prices = new Dictionary<string, double>(Prices) { ["FLAWED_RUBY_GEM"] = 1_000, ["GLOSSY_GEMSTONE"] = 2_000_000 };
        var agg = new BucketAggregate { WSeconds = 3_600, ItemCounts = new() { ["FLAWED_RUBY_GEM"] = 1_000, ["GLOSSY_GEMSTONE"] = 5 } };

        TaskEstimator.RateFromAggregate(Task("Ruby Mining"), agg, prices).Should().BeApproximately(1_000_000, 1e-6);
    }

    [Test]
    public void MineshaftFormula_HasNoRefinedMineral()
        => Task("Glacite Mineshafts").FormulaDropsForTest.Select(d => d.ItemTag).Should().NotContain("REFINED_MINERAL");

    [Test]
    public void BarnPeriodWithGlossyGemstone_IsNotForeignToTheBarn()
        => NameAt("The Barn", new() { ["LEATHER"] = 400, ["RAW_BEEF"] = 300, ["GLOSSY_GEMSTONE"] = 1 }).Should().Be("Barn Animals");
}
