using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Recommendations;
using Coflnet.Sky.PlayerState.Services;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Informative breakdown lines (pests, mineshaft keys, dragon fight loss, Kuudra run-hour) of server estimates.</summary>
public class BreakdownLinesTests
{
    private static TaskDropRate Drop(string tag, double rate, double each)
        => new() { ItemTag = tag, RatePerHour = rate, PriceEach = each, ContributionPerHour = rate * each };

    private static TaskParams Params(string name, TaskEstimate estimate, MayorSnapshot mayor = null) => new()
    {
        TestTime = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc),
        ExtractedInfo = new ExtractedInfo(),
        Formatter = new SimpleTaskFormatProvider(),
        Cache = new System.Collections.Concurrent.ConcurrentDictionary<Type, TaskParams.CalculationCache>(),
        MaxAvailableCoins = 1_000_000_000,
        LocationProfit = new Dictionary<string, Period[]>(),
        CleanPrices = new Dictionary<string, long>(),
        BazaarPrices = [],
        Names = new Dictionary<string, string>(),
        Mayor = mayor,
        ServerEstimates = new() { [name] = estimate }
    };

    private static TaskEstimate Estimate(double coins, params TaskDropRate[] drops)
        => new() { CoinsPerHour = coins, Source = "global", Contributors = 5, Drops = [.. drops] };

    [Test, NonParallelizable]
    public async Task AutomatonPartsConsumedInCraftingAreNotHuntingSupplies([Values] bool fullValue)
    {
        var original = TaskRateOptions.FullValueRates;
        try
        {
            TaskRateOptions.FullValueRates = fullValue;
            var estimate = Estimate(1_000_000, Drop("CONTROL_SWITCH", -4, 100_000));
            var result = await new AutomatonTask().Execute(Params("Automaton", estimate));
            result.Breakdown.Costs.Single().AccountingOnly.Should().BeTrue();
        }
        finally
        {
            TaskRateOptions.FullValueRates = original;
        }
    }

    [Test]
    public async Task CompactionStaysInTheBreakdownButOnlySuppliesBecomePrepSteps()
    {
        var estimate = Estimate(5_000_000, Drop("UMBER_KEY", -2, 1_000_000), Drop("INK_SACK:4", -103, 2));
        var result = await new GlaciteMineshaftTask().Execute(Params("Glacite Mineshafts", estimate));

        result.Breakdown.Costs.Should().HaveCount(2);
        result.ProfitPerHour.Should().Be(5_000_000);
        var steps = PrepSteps.For(result, RecommendationFixtures.Context(RecommendationFixtures.State()), null, false);
        steps.Should().ContainSingle().Which.Text.Should().Contain("Umber Key");
    }

    [Test]
    public async Task MelonFarming_ShowsPestLootAsMayorDependentLine()
    {
        var estimate = Estimate(1_000_000, Drop("ENCHANTED_MELON", 3000, 300), Drop("VINYL_FIREFLY", 2, 50_000),
            Drop("JELLY", 3, 20_000), Drop("SHARD_FLY", 1, 40_000));
        var mayor = new MayorSnapshot("finnegan", [new MayorPerk("Pest Eradicator", "")]);

        var result = await new MelonFarmingTask().Execute(Params("Melon Farming", estimate, mayor));

        var line = result.Breakdown.Lines.Should().ContainSingle().Which;
        line.Key.Should().Be("pests");
        line.CoinsPerHour.Should().Be(200_000);
        line.Items.Should().BeEquivalentTo("VINYL_FIREFLY", "JELLY", "SHARD_FLY");
        line.MayorDependent.Should().BeTrue();
        line.MayorPerkActive.Should().BeTrue();
        result.Details.Should().Contain("From pests: +200K/h, 20% of the rate (mayor dependent: Pest Eradicator is active now)");
    }

    /// <summary>
    /// Batch-4 audit: 8-29% of each crop task is crops of another type, dropped by pests (a Locust drops Enchanted
    /// (Baked) Potatoes on a mushroom plot). Those belong to the pest line; the task's own crop and raw crops do not.
    /// </summary>
    [Test]
    public async Task MushroomFarming_CountsOtherCropsPestsDropInThePestLine()
    {
        var estimate = Estimate(10_000_000, Drop("ENCHANTED_RED_MUSHROOM", 3000, 560), Drop("ENCHANTED_HUGE_MUSHROOM_1", 50, 88_000),
            Drop("ENCHANTED_BAKED_POTATO", 2, 36_900), Drop("ENCHANTED_POTATO", 100, 230), Drop("LOCUST_LARVA", 1, 50_000),
            Drop("WHEAT", 500, 2));

        var result = await new MushroomFarmingTask().Execute(Params("Mushroom Farming", estimate));

        var line = result.Breakdown.Lines.Should().ContainSingle().Which;
        line.Items.Should().Equal("ENCHANTED_BAKED_POTATO", "LOCUST_LARVA", "ENCHANTED_POTATO");
        line.CoinsPerHour.Should().BeApproximately(2 * 36_900 + 50_000 + 100 * 230, 1e-6);
    }

    /// <summary>Review finding: the same plant drops Sunflower by day and Moonflower by night, so neither is the other's pest loot.</summary>
    [Test]
    public async Task SunflowerFarming_DoesNotCountMoonflowerAsPestLoot()
    {
        var estimate = Estimate(1_000_000, Drop("ENCHANTED_SUNFLOWER", 2000, 300), Drop("ENCHANTED_MOONFLOWER", 1000, 300),
            Drop("COMPACTED_MOONFLOWER", 2, 50_000));

        var result = await new SunflowerFarmingTask().Execute(Params("Sunflower Farming", estimate));

        result.Breakdown.Lines.Should().BeEmpty();
    }

    [Test]
    public void MushroomPeriodWithALocustKill_StaysMushroomFarming()
    {
        var items = new Dictionary<string, int> { ["ENCHANTED_RED_MUSHROOM"] = 3000, ["ENCHANTED_BAKED_POTATO"] = 2, ["LOCUST_LARVA"] = 1 };
        var prices = new Dictionary<string, double> { ["ENCHANTED_RED_MUSHROOM"] = 560, ["ENCHANTED_BAKED_POTATO"] = 36_900, ["LOCUST_LARVA"] = 50_000 };

        new TaskClassifier(new TaskRegistry()).Classify("The Garden", items, 10, prices: prices)!.TaskName.Should().Be("Mushroom Farming");
    }

    [Test]
    public void PestCropDrops_AreCropFormsTheCropTasksDetect()
    {
        var cropForms = new TaskRegistry().MethodTasks.OfType<BaseGardenCropTask>()
            .SelectMany(task => task.GetDetectionSignature().DetectionItems).ToHashSet();

        cropForms.Should().Contain(PestEvidence.CropDrops);
        PestEvidence.Crops.Should().Contain(PestEvidence.CropDrops);
    }

    [Test]
    public async Task CropWithoutPestLoot_HasNoPestLine()
    {
        var result = await new MelonFarmingTask().Execute(Params("Melon Farming", Estimate(1_000_000, Drop("ENCHANTED_MELON", 3000, 300))));
        result.Breakdown.Lines.Should().BeEmpty();
    }

    [Test]
    public async Task Mineshaft_ShowsKeyCostPerHour()
    {
        var estimate = Estimate(4_000_000, Drop("ENCHANTED_UMBER", 280, 10_000), Drop("UMBER_KEY", -0.8, 1_000_000),
            Drop("TUNGSTEN_KEY", -0.8, 5_000_000));

        var result = await new GlaciteMineshaftTask().Execute(Params("Glacite Mineshafts", estimate));

        var line = result.Breakdown.Lines.Should().ContainSingle().Which;
        line.Key.Should().Be("keys");
        line.CoinsPerHour.Should().BeApproximately(-4_800_000, 1e-6);
        result.Details.Should().Contain("Keyed corpses: -4.8M/h in keys (Tungsten Key x0.8/h, Umber Key x0.8/h)");
    }

    [Test]
    public async Task EnderDragon_NotesTheLossPerFight()
    {
        // 6 fights an hour: 12 eyes at 1.2M = -14.4M, loot 3.6M -> -10.8M/h = -1.8M per fight
        var estimate = Estimate(-10_800_000, Drop("SUMMONING_EYE", -12, 1_200_000), Drop("YOUNG_FRAGMENT", 12, 300_000));
        estimate.Lines = new EnderDragonTask().LinesOf(estimate, null); // the estimator sets them

        var result = await new EnderDragonTask().Execute(Params("Ender Dragon", estimate));

        var line = result.Breakdown.Lines.Should().ContainSingle().Which;
        line.Key.Should().Be("fight");
        result.Details.Should().Contain("Loses about 1.8M per fight at current prices (2 own eyes 2.4M against 600K of loot) unless a rare drop");
        result.Details.Should().Contain("real loss may be larger");
    }

    [Test]
    public async Task EnderDragon_WithPositiveRate_HasNoLossNote()
    {
        var result = await new EnderDragonTask().Execute(Params("Ender Dragon", Estimate(1_000_000, Drop("YOUNG_FRAGMENT", 12, 300_000))));
        result.Breakdown.Lines.Should().BeEmpty();
    }

    [Test]
    public async Task KuudraTier_IsLabelledPerRunHour()
    {
        var result = await new KuudraT5Task().Execute(Params("Kuudra T5", Estimate(70_000_000, Drop("CRIMSON_ESSENCE", 10_000, 700))));

        result.Breakdown.Lines.Should().ContainSingle().Which.Key.Should().Be("run_hour");
        result.Details.Should().Contain("per run-hour (time between runs is not counted)");
    }

    [TestCase(-5_000_000)]
    [TestCase(0)]
    public async Task KuudraTier_PreservesNonPositiveServerEstimate(int rate)
    {
        var estimate = Estimate(rate, Drop("CRIMSON_ESSENCE", 10_000, 700));
        estimate.Lines = new KuudraT5Task().LinesOf(estimate, null);

        var result = await new KuudraT5Task().Execute(Params("Kuudra T5", estimate));

        result.ProfitPerHour.Should().Be(rate);
        result.Breakdown.Lines.Should().ContainSingle().Which.Key.Should().Be("run_hour");
    }

    [Test]
    public async Task EnderDragon_WithNegativeEstimate_StillShowsTheServerEstimate()
    {
        var estimate = Estimate(-10_800_000, Drop("SUMMONING_EYE", -12, 1_200_000), Drop("YOUNG_FRAGMENT", 12, 300_000));
        estimate.Lines = new EnderDragonTask().LinesOf(estimate, null);

        var result = await new EnderDragonTask().Execute(Params("Ender Dragon", estimate));

        estimate.Lines.Should().ContainSingle().Which.ExplainsLoss.Should().BeTrue();
        result.Breakdown.Lines.Should().ContainSingle().Which.Key.Should().Be("fight");
    }
}
