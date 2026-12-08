using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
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

    [Test]
    public async Task KuudraTier_WithNegativeServerEstimate_FallsBackToTheFormula()
    {
        var estimate = Estimate(-5_000_000, Drop("CRIMSON_ESSENCE", 10_000, 700));
        estimate.Lines = new KuudraT5Task().LinesOf(estimate, null);

        var result = await new KuudraT5Task().Execute(Params("Kuudra T5", estimate));

        result.Details.Should().NotContain("per run-hour (time between runs is not counted)");
        (result.Breakdown?.Lines ?? []).Should().NotContain(l => l.Key == "run_hour");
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
