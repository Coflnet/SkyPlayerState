using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class RiftFarmingTasksTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly TaskClassifier Classifier = new(Registry);

    [TestCase("Half-Eaten Cave", "EXPORTABLE_CARROTS", 64, "HALF_EATEN_CARROT", "Exportable Carrots")]
    [TestCase("Dreadfarm", "WILTED_BERBERIS_BUNCH", 7, "WILTED_BERBERIS", "Wilted Berberis Farming")]
    public void DetectsTheFinishedProductInTheRift(string location, string product, int count, string crop, string name)
    {
        Dictionary<string, int> items = new() { [product] = count, [crop] = -80 };
        Classifier.Classify(location, items, 5)!.TaskName.Should().Be(name);
        EmptyChumBucketsTaskTests.ClassifyAsSession(Classifier, "The Rift", items, new()).Should().Be(name);
    }

    [TestCase("EXPORTABLE_CARROTS", PseudoItems.BAZAAR_PURCHASE, "Bazaar Purchases")]
    [TestCase("WILTED_BERBERIS_BUNCH", PseudoItems.AUCTION_PURCHASE, "Auction Purchases")]
    public void PurchasedProductInTheRiftStaysWithThePurchase(string product, string purchase, string task)
    {
        Dictionary<string, int> items = new() { [product] = 64, [purchase] = 600_000 };
        Classifier.Classify("The Rift", items, 5)!.TaskName.Should().Be(task);
        EmptyChumBucketsTaskTests.ClassifyAsSession(Classifier, "The Rift", items, new()).Should().Be(task);
    }

    [TestCase("HALF_EATEN_CARROT", "EXPORTABLE_CARROTS")]
    [TestCase("WILTED_BERBERIS", "WILTED_BERBERIS_BUNCH")]
    public void RawProgressAndOutsideTransfersStayWithTheirExistingTasks(string crop, string product)
    {
        Classifier.Classify("The Rift", new() { [crop] = 200 }, 5)!.TaskName.Should().Be("Rift Activity");
        Classifier.Classify("Unknown", new() { [product] = 64 }, 5)!.TaskName.Should().Be("Unknown Location");
        Classifier.Classify("Wizard Tower", new() { [product] = 64 }, 5)!.TaskName.Should().Be("Hub Trading");
    }

    [TestCase(63, "Rift Activity")]
    [TestCase(2, "Wilted Berberis Farming")]
    public void BerberisBatchYieldsToADominantSnakeGrind(int hearts, string task)
    {
        Dictionary<string, int> items = new() { ["WILTED_BERBERIS_BUNCH"] = 15, ["METAL_HEART"] = hearts };
        Classifier.Classify("The Rift", items, 5)!.TaskName.Should().Be(task);
        EmptyChumBucketsTaskTests.ClassifyAsSession(Classifier, "The Rift", items, new()).Should().Be(task);
    }

    [TestCase("Exportable Carrots", "EXPORTABLE_CARROTS", 8_388.302787, 12_743_768)]
    [TestCase("Wilted Berberis Farming", "WILTED_BERBERIS_BUNCH", 150_000, 5_859_335)]
    public void FormulaPricesOnlyTheExportAndDeductsOnePaidEntry(string name, string product, double price, double net)
    {
        var task = (MethodTask)Registry.GetByName(name);
        task.FormulaDropsForTest.Should().ContainSingle(drop => drop.ItemTag == product);
        task.FormulaCostsForTest.Should().ContainSingle(cost => cost.ItemTag == "GRAND_EXP_BOTTLE" && cost.RatePerHour == 32);
        TaskEstimator.FormulaRate(task, new() { [product] = price, ["GRAND_EXP_BOTTLE"] = 4_395.783119 })
            .Should().BeApproximately(net, 1);
        task.EffectiveWarpCommandForTest.Should().Be("/warp rift");
        task.AllRequirements.Should().Contain(requirement => requirement.Kind == RequirementKinds.SkyBlockLevel && requirement.Target == 12);
    }

    [Test]
    public void WiltedBerberisIsHiddenUntilItHasSessions()
    {
        Registry.PublicMethodTasks.Should().NotContain(task => task is WiltedBerberisFarmingTask);
        Registry.PublicMethodTasks.Should().Contain(task => task is RiftExportableCarrotsTask);
    }

    [Test]
    public void ExportableCarrotsNeedsTheHorsezookaAndNamesTheOtherUnlocks()
    {
        var task = new RiftExportableCarrotsTask();
        var howTo = string.Join(" ", task.StepsForTest.Select(step => step.Text));

        task.RequiredItemsForTest.Should().ContainSingle(item => item.ItemTag == "HORSEZOOKA");
        howTo.Should().Contain("Mirrorverse").And.Contain("Village Plaza").And.Contain("Half-Eaten Carrot Collection III");
    }
}
