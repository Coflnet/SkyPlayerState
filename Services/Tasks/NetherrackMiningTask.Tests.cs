using System.Collections.Generic;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class NetherrackMiningTaskTests
{
    private const string Name = "Netherrack Mining";
    private static readonly TaskClassifier Classifier = new(new TaskRegistry());

    [TestCase("Stronghold", "NETHERRACK", 24_000)]
    [TestCase("Crimson Isle", "ENCHANTED_NETHERRACK", 150)]
    [TestCase("Crimson Fields", "ENCHANTED_NETHERRACK", 150)]
    public void RecognizesBulkMiningNearTheStronghold(string zone, string tag, int count)
        => (Classifier.Classify(zone, new() { [tag] = count }, 10)?.TaskName).Should().Be(Name);

    [TestCase("Stronghold", 149, 10)]
    [TestCase("Stronghold", 150, 30)]
    [TestCase("Blazing Volcano", 150, 10)]
    [TestCase("Hub", 150, 10)]
    public void RejectsSmallGainsAndOtherZones(string zone, int count, int minutes)
        => (Classifier.Classify(zone, new() { ["ENCHANTED_NETHERRACK"] = count }, minutes)?.TaskName).Should().NotBe(Name);

    [TestCase(PseudoItems.BAZAAR_PURCHASE, "Bazaar Purchases")]
    [TestCase("MAGMA_FISH", "Crimson Fishing")]
    [TestCase("SHARD_WITHER_SPECTER", "Wither Specter (Hunting)")]
    [TestCase("KADA_LEAD", "Kada Knight")]
    public void YieldsToPurchasesAndSpecificCrimsonIsleActivities(string tag, string expected)
    {
        var items = new Dictionary<string, int> { ["ENCHANTED_NETHERRACK"] = 500, [tag] = 40 };
        var prices = new Dictionary<string, double> { ["ENCHANTED_NETHERRACK"] = 463, [tag] = 1 };

        (Classifier.Classify("Stronghold", items, 10, prices: prices)?.TaskName).Should().Be(expected);
    }

    [Test]
    public void FormulaPricesCompactedMiningOutput()
    {
        var prices = new Dictionary<string, double> { ["ENCHANTED_NETHERRACK"] = 463 };

        TaskEstimator.FormulaRate(new NetherrackMiningTask(), prices).Should().BeInRange(5_000_000, 6_000_000);
    }
}
