using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

public class KeyGuardianTaskTests
{
    private static readonly TaskClassifier Classifier = new(new TaskRegistry());
    private static readonly Dictionary<string, double> Prices = new()
    {
        ["JUNGLE_KEY"] = 225_000, ["FLAWED_AMETHYST_GEM"] = 360, ["SLUDGE_JUICE"] = 2_000
    };

    private static string Classify(string zone, Dictionary<string, int> loot)
        => Classifier.Classify(zone, loot, 10, prices: Prices)?.TaskName;

    [Test]
    public void KeysWithTheirGuaranteedGems_ClassifyAsKeyGuardianInTheJungle()
    {
        var loot = new Dictionary<string, int> { ["JUNGLE_KEY"] = 6, ["FLAWED_AMETHYST_GEM"] = 192, ["SLUDGE_JUICE"] = 10 };

        Classify("Jungle", loot).Should().Be("Key Guardian");
        Classify("Jungle Temple", loot).Should().NotBe("Key Guardian");
    }

    [TestCase("FLAWED_AMETHYST_GEM", 0)]
    [TestCase("SLUDGE_JUICE", 150)]
    [TestCase("HARD_STONE", 2500)]
    [TestCase("ENCHANTED_HARD_STONE", 10)]
    [TestCase("FLAWED_AMETHYST_GEM", 600)]
    [TestCase("ROUGH_AMETHYST_GEM", 400)]
    [TestCase(PseudoItems.BAZAAR_PURCHASE, 450_000)]
    [TestCase(PseudoItems.AUCTION_PURCHASE, 450_000)]
    public void KeysAloneOrWithMiningVolume_DoNotDetectKeyGuardian(string tag, int count)
    {
        var loot = new Dictionary<string, int> { ["JUNGLE_KEY"] = 2, ["FLAWED_AMETHYST_GEM"] = 64 };
        loot[tag] = count;

        Classify("Jungle", loot).Should().NotBe("Key Guardian");
        new KeyGuardianTask().FindMatchingPeriodsForAggregation(new()
        {
            LocationProfit = new() { ["Jungle"] = [new Period { ItemsCollected = loot }] }
        }).Should().BeEmpty();
    }

    [Test]
    public void KeyGuardianFormula_UsesOneKillPerTwoMinutes()
    {
        var task = new KeyGuardianTask();
        TaskEstimator.FormulaRate(task, Prices).Should().BeApproximately(7_095_600, 1);
        task.AllRequirements.Select(r => r.Label).Should().Contain(["Mining 12", "Heart of the Mountain 4"]);
        task.EffectiveWarpCommandForTest.Should().Be("/warp crystals");
    }
}
