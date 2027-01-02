using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Api.Client.Api;
using GearResaleItem = Coflnet.Sky.Api.Client.Model.GearResaleItem;
using GearResaleQuote = Coflnet.Sky.Api.Client.Model.GearResaleQuote;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Services.Gear;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tasks.Gear;
using Moq;
using NUnit.Framework;
using Prometheus;
using static Coflnet.Sky.PlayerState.Recommendations.InvestmentFixtures;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationTelemetry;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The synthetic mining fixture on Coal Mining (ticks = round(18000 / speed)) with a player at 1000 speed (18 ticks), 100 mining
/// and 10 gemstone fortune: budget (1000/100/10) changes nothing, mid (1500/200/20) is 18/12 × 3.2/2.1 ≈ 2.29×, endgame
/// (3000/300/30) 18/6 × 4.3/2.1 ≈ 6.1×, clamped to the 5× ceiling.
/// </summary>
public class GearSetupInvestmentSourceTests
{
    private const double Rate = 1_000_000;
    private static readonly double MidGain = Rate * (18.0 / 12 * 3.2 / 2.1 - 1);

    private static readonly Dictionary<string, long> Prices = new()
    {
        ["SYNTHETIC_HELMET_MID"] = 10_000_000, ["SYNTHETIC_TOOL_MID"] = 20_000_000,
        ["SYNTHETIC_HELMET_ENDGAME"] = 100_000_000, ["SYNTHETIC_TOOL_ENDGAME"] = 100_000_000,
        ["SYNTHETIC_HELMET_BUDGET"] = 1_000_000, ["SYNTHETIC_TOOL_BUDGET"] = 1_000_000
    };

    private static TaskEstimate PersonalEstimate()
    {
        var estimate = Estimate(Rate);
        estimate.Drops = [new TaskDropRate { ItemTag = "COAL", ContributionPerHour = Rate }];
        return estimate;
    }

    private static GearSetupInvestmentSource Source(string? profile = null, GearResalePricing? resale = null)
        => new(GearFixtures.Catalog(profile ?? GearFixtures.Mining), resale);

    private static RecommendationContext At(Dictionary<string, double>? live, FakeTaskSource? tasks = null, Dictionary<string, long>? prices = null)
        => Context(Doing(CoalMining, live), tasks ?? TaskSource(PersonalEstimate()), prices ?? Prices);

    [Test]
    public async Task Setups_AreValuedWithTheModelAtThePlayersStats_BestPaybackFirst()
    {
        var result = await Source().Evaluate(At(Stats(1000)), default);

        result.MissingStats.Should().BeEmpty();
        result.Options.Select(o => o.Id).Should().Equal(
            "upgrade_stat:Coal Mining:mid", "upgrade_stat:Coal Mining:endgame", "upgrade_stat:Coal Mining:breakpoint");
        var mid = result.Options[0];
        mid.DeltaCoinsPerHour.Should().BeApproximately(MidGain, 1e-3);
        mid.Cost.Should().Be(30_000_000);
        mid.Basis.Should().Be("model:mining");
        mid.Confidence.Should().Be("low", "the setup changes pristine and spread, which the tab did not show");
        mid.StatDelta.Should().Contain(Speed, 500);
        mid.Items.Select(i => i.ItemTag).Should().Equal("SYNTHETIC_HELMET_MID", "SYNTHETIC_TOOL_MID");
        mid.DataSeenAt.Should().Be(Now.AddMinutes(-2));
    }

    [Test]
    public async Task AModelBeyondItsCeiling_IsClampedAndLowConfidence()
    {
        var endgame = (await Source().Evaluate(At(Stats(1000)), default)).Options.Single(o => o.Id.EndsWith(":endgame"));

        endgame.DeltaCoinsPerHour.Should().BeApproximately(Rate * (GearSetupEstimator.MaxMultiplier - 1), 1e-3);
        endgame.Confidence.Should().Be("low");
    }

    [Test]
    public async Task TheNextBreakpoint_IsWorthTheTickSaving_WithoutAnItemOrCost()
    {
        var breakpoint = (await Source().Evaluate(At(Stats(1000)), default)).Options.Single(o => o.Id.EndsWith(":breakpoint"));

        breakpoint.Title.Should().Be("+29 Mining Speed for Coal Mining");
        breakpoint.DeltaCoinsPerHour.Should().BeApproximately(Rate * (18.0 / 17 - 1), 1e-3);
        breakpoint.Cost.Should().BeNull();
        breakpoint.Items.Should().BeEmpty();
        breakpoint.Confidence.Should().Be("medium", "no formula source, but a personal rate and itemized drops");
    }

    [Test]
    public async Task ASetupThatAddsSpeedBetweenBreakpoints_IsNoUpgrade()
    {
        // regression guard for the step function: 1000 -> 1020 speed is still 18 ticks, so the budget setup is worth nothing
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        profile["setups"]![0]!["stats"]![Speed] = 1020;

        var result = await Source(profile.ToJsonString()).Evaluate(At(Stats(1000)), default);

        result.Options.Should().NotContain(o => o.Id.EndsWith(":budget"));
        result.Options.Should().Contain(o => o.Id.EndsWith(":mid"));
        result.Options.Should().OnlyContain(o => o.DeltaCoinsPerHour > 0);
    }

    [Test]
    public async Task TheBreakpoint_KeepsItsPlace_WhenEnoughPricedSetupsRankBeforeIt()
    {
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        profile["setups"]![0]!["stats"]![Speed] = 1200; // the budget setup now gains too: three priced setups

        var ids = (await Source(profile.ToJsonString()).Evaluate(At(Stats(1000)), default)).Options.Select(o => o.Id);

        ids.Should().HaveCount(GearSetupInvestmentSource.MaxPerTask + 1);
        ids.Last().Should().EndWith(":breakpoint");
    }

    [Test]
    public async Task ASetupWithAMissingUntradeablePiece_IsSkipped()
    {
        // its stats would otherwise be credited to the pieces that can be bought
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        profile["setups"]![1]!["items"]![1]!["tradeable"] = false;

        var options = (await Source(profile.ToJsonString()).Evaluate(At(Stats(1000)), default)).Options;

        options.Should().NotContain(o => o.Id.EndsWith(":mid"));
    }

    [Test]
    public async Task ADrillWithMatchingBreakingPowerDoesNotCoverTheModeledTool()
    {
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        profile["setups"]![1]!["items"]![1]!["tag"] = "TITANIUM_DRILL_2";
        var tasks = TaskSource(PersonalEstimate());
        tasks.Params.OwnedItemTags = ["GEMSTONE_GAUNTLET"];

        var options = (await Source(profile.ToJsonString()).Evaluate(At(Stats(1000), tasks), default)).Options;
        options.Single(o => o.Id.EndsWith(":mid")).Items.Should().Contain(i => i.ItemTag == "TITANIUM_DRILL_2");
    }

    [TestCase(99, "LEGENDARY", true, false)]
    [TestCase(100, "RARE", true, false)]
    [TestCase(100, "MYTHIC", true, true)]
    [TestCase(100, "MYTHIC", false, false)]
    public async Task AFilteredPetNeedsTheModeledLevelAndRarityOnTheCurrentProfile(int level, string tier, bool afterSwitch, bool qualifies)
    {
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        var pet = profile["setups"]![1]!["items"]![1]!;
        pet["tag"] = "PET_ELEPHANT";
        pet["name"] = "Elephant";
        pet["priceFilters"] = new System.Text.Json.Nodes.JsonObject { ["PetLevel"] = "100", ["Rarity"] = "LEGENDARY" };
        var tasks = TaskSource(PersonalEstimate());
        tasks.Params.OwnedItemTags = ["PET_ELEPHANT"];
        var ctx = At(Stats(1000), tasks);
        ctx.Info.CurrentProfileId = Guid.NewGuid();
        ctx.State.DataReceivedAt[ReceivedAtGuard.ProfileSwitch] = ctx.Now.AddSeconds(-1);
        CurrentStatResolver.Resolve(ctx, CoalMining).Should().BeNull("stats from the previous profile cannot establish a baseline");
        ctx.Info.LiveStatsAt = ctx.Now;
        ctx.State.DataReceivedAt[ReceivedAtGuard.ProfilePets] = afterSwitch ? ctx.Now : ctx.Now.AddSeconds(-2);
        ctx.Info.Pets = [new() { Type = "ELEPHANT", Tier = tier, Level = level, LastUpdated = ctx.Now }];

        var recs = await new StatUpgradeProvider(Source(profile.ToJsonString())).Evaluate(ctx, default);
        var mid = recs.Single(o => o.Id.EndsWith(":mid"));
        var elephant = mid.RequiredItems.SingleOrDefault(i => i.ItemTag == "PET_ELEPHANT");
        if (qualifies)
            elephant.Should().BeNull();
        else
        {
            elephant.Source.Text.Should().Contain("Level 100").And.Contain("LEGENDARY");
            var step = mid.Steps.Single(s => s.Text.Contains("Elephant"));
            step.OnClick.Should().Be("/ahs Elephant");
            step.Purchase.Should().BeNull();
            mid.Value.UpfrontCost.Should().BeNull();
        }
    }

    [TestCase(23, false)]
    [TestCase(24, true)]
    [TestCase(null, true)]
    public async Task SetupChecksThePlayersKnownSkillLevel(int? level, bool available)
    {
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        profile["setups"]![1]!["requiredSkillLevels"] = new System.Text.Json.Nodes.JsonObject { ["mining"] = 24 };
        var tasks = TaskSource(PersonalEstimate());
        if (level is { } known)
            tasks.Params.ProfileSnapshot = new PlayerProfileSnapshot { SkillLevels = new() { ["mining"] = known } };

        var options = (await Source(profile.ToJsonString()).Evaluate(At(Stats(1000), tasks), default)).Options;
        options.Any(o => o.Id.EndsWith(":mid")).Should().Be(available);
    }

    [TestCase(5, false)]
    [TestCase(6, true)]
    [TestCase(null, true)]
    public async Task SetupChecksThePlayersKnownHeartOfTheMountainTier(int? tier, bool available)
    {
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        profile["setups"]![1]!["items"]![1]!["requiredHeartOfTheMountain"] = 6;
        var tasks = TaskSource(PersonalEstimate());
        tasks.Params.ProfileSnapshot = new PlayerProfileSnapshot { HotmTier = tier };

        var options = (await Source(profile.ToJsonString()).Evaluate(At(Stats(1000), tasks), default)).Options;
        options.Any(o => o.Id.EndsWith(":mid")).Should().Be(available);
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task OnlyAnExactMenuReading_HidesASetup(bool exact, bool available)
    {
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        profile["setups"]![1]!["items"]![1]!["requiredHeartOfTheMountain"] = 6;
        var ctx = At(Stats(1000), TaskSource(PersonalEstimate()));
        ctx.Info.CurrentProfileId = Guid.NewGuid();
        ctx.Info.HotmTiers = new() { [ctx.Info.CurrentProfileId] = new HotmTierReading { Tier = 5, Exact = exact } };

        var options = (await Source(profile.ToJsonString()).Evaluate(ctx, default)).Options;
        options.Any(o => o.Id.EndsWith(":mid")).Should().Be(available);
    }

    /// <summary>The old reading carries no profile, so it may come from a further progressed one.</summary>
    [Test]
    public async Task AReadingOfAnotherProfile_DoesNotReplaceTheProfilesOwnTier()
    {
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        profile["setups"]![1]!["items"]![1]!["requiredHeartOfTheMountain"] = 6;
        var tasks = TaskSource(PersonalEstimate());
        tasks.Params.ProfileSnapshot = new PlayerProfileSnapshot { HotmTier = 4 };
        var ctx = At(Stats(1000), tasks);
        ctx.Info.HeartOfTheMountain = new() { Tier = 6 };

        var options = (await Source(profile.ToJsonString()).Evaluate(ctx, default)).Options;
        options.Should().NotContain(o => o.Id.EndsWith(":mid"));
    }

    [Test]
    public async Task ASetupThePlayerOwns_IsNoInvestment()
    {
        var tasks = TaskSource(PersonalEstimate());
        tasks.Params.OwnedItemTags = ["SYNTHETIC_HELMET_MID", "SYNTHETIC_TOOL_MID"];

        var result = await Source().Evaluate(At(Stats(1000), tasks), default);

        result.Options.Should().NotContain(o => o.Id.EndsWith(":mid"));
    }

    [Test]
    public async Task AnUnpricedItem_LeavesTheCostUnknown_AndRanksAfterThePricedOnes()
    {
        var prices = new Dictionary<string, long>(Prices);
        prices.Remove("SYNTHETIC_TOOL_MID");

        var options = (await Source().Evaluate(At(Stats(1000), prices: prices), default)).Options;

        options.Single(o => o.Id.EndsWith(":mid")).Cost.Should().BeNull("one item has no current price");
        options[0].Id.Should().EndWith(":endgame");
    }

    [Test]
    public async Task ResaleUsesOneBatchOfDistinctVariantsAndRanksByNetPayback()
    {
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        var setups = profile["setups"]!;
        setups[0]!["stats"]![Speed] = 1200;
        for (var i = 0; i < 3; i++)
        {
            setups[i]!["items"]![1]!["tag"] = "PET_ELEPHANT";
            setups[i]!["items"]![1]!["priceFilters"] = i == 0
                ? new JsonObject { ["Rarity"] = "EPIC", ["PetLevel"] = "100" }
                : new JsonObject { ["PetLevel"] = "100", ["Rarity"] = i == 1 ? "EPIC" : "LEGENDARY" };
        }
        var tasks = TaskSource(PersonalEstimate());
        tasks.Params.OwnedItemTags = ["SYNTHETIC_HELMET_BUDGET", "SYNTHETIC_HELMET_MID"];
        var api = new Mock<ITasksApiAsync>();
        List<GearResaleItem>? batch = null;
        api.Setup(a => a.ApiTasksGearResalePostAsync(It.IsAny<List<GearResaleItem>>(), 0, It.IsAny<CancellationToken>()))
            .Callback<List<GearResaleItem>, int, CancellationToken>((request, _, _) => batch = request)
            .ReturnsAsync([
                new GearResaleQuote { Buy = 30_000_000, Resale = 10_000_000 },
                new GearResaleQuote { Buy = 50_000_000, Resale = 49_000_000 },
                new GearResaleQuote { Buy = 40_000_000, Resale = 39_000_000 }
            ]);
        var source = Source(profile.ToJsonString(), new GearResalePricing(api.Object));

        var result = await new StatUpgradeProvider(source).Evaluate(At(Stats(1000), tasks), default);

        api.Verify(a => a.ApiTasksGearResalePostAsync(It.IsAny<List<GearResaleItem>>(), 0, It.IsAny<CancellationToken>()), Times.Once);
        batch!.Select(i => i.Tag).Should().Equal("PET_ELEPHANT", "SYNTHETIC_HELMET_ENDGAME", "PET_ELEPHANT");
        batch![0].Filters.Should().BeEquivalentTo(new Dictionary<string, string> { ["PetLevel"] = "100", ["Rarity"] = "EPIC" });
        batch[2].Filters.Should().BeEquivalentTo(new Dictionary<string, string> { ["PetLevel"] = "100", ["Rarity"] = "LEGENDARY" });
        var endgame = result[0];
        endgame.Id.Should().EndWith(":endgame");
        endgame.Value!.UpfrontCost.Should().Be(90_000_000);
        endgame.Value.ResaleValue.Should().Be(88_000_000);
        endgame.Value.PaybackHours.Should().Be(0.5);
        endgame.Value.PaybackHoursFull.Should().Be(22.5);
        endgame.RequiredItems.Select(i => i.EstimatedPrice).Should().Equal(50_000_000L, 40_000_000L);
        endgame.Summary.Should().Contain("Full payback").And.Contain("estimated resale").And.Contain("30 min");
    }

    [Test]
    public async Task FilteredBuyPriceCombinesWithCleanPriceOfUnquotedPiece()
    {
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        var pet = profile["setups"]![1]!["items"]![1]!;
        pet["tag"] = "PET_ELEPHANT";
        pet["priceFilters"] = new JsonObject { ["PetLevel"] = "100" };
        var api = new Mock<ITasksApiAsync>();
        api.Setup(a => a.ApiTasksGearResalePostAsync(It.IsAny<List<GearResaleItem>>(), 0, It.IsAny<CancellationToken>()))
            .ReturnsAsync((List<GearResaleItem> items, int _, CancellationToken _) => items.Select(i =>
                i.Tag == "PET_ELEPHANT" ? new GearResaleQuote { Buy = 8_000_000, Resale = 7_000_000 } : new GearResaleQuote()).ToList());
        var result = await Source(profile.ToJsonString(), new GearResalePricing(api.Object)).Evaluate(At(Stats(1000)), default);
        var mid = result.Options.Single(o => o.Id.EndsWith(":mid"));
        mid.Cost.Should().Be(18_000_000);
        mid.ResaleValue.Should().BeNull();
    }

    [Test]
    public async Task MissingHistoryKeepsCurrentBuyPricesForFullPayback()
    {
        var api = new Mock<ITasksApiAsync>();
        api.Setup(a => a.ApiTasksGearResalePostAsync(It.IsAny<List<GearResaleItem>>(), 0, It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new GearResaleQuote { Buy = 8_000_000, Resale = 6_000_000 },
                new GearResaleQuote { Buy = 15_000_000 },
                new GearResaleQuote(), new GearResaleQuote()
            ]);

        var result = await Source(resale: new GearResalePricing(api.Object)).Evaluate(At(Stats(1000)), default);

        var mid = result.Options.Single(o => o.Id.EndsWith(":mid"));
        mid.Cost.Should().Be(23_000_000);
        mid.ResaleValue.Should().BeNull();
        mid.Items.Select(i => i.EstimatedPrice).Should().Equal(8_000_000L, 15_000_000L);
    }

    [Test]
    public async Task UnknownSpeed_AsksForTheStats_InsteadOfGuessing()
    {
        var result = await Source().Evaluate(At(new() { [Fortune] = 100 }), default);

        result.Options.Should().BeEmpty();
        var missing = result.MissingStats.Should().ContainSingle().Which;
        missing.TaskName.Should().Be(CoalMining);
        missing.Stats.Should().Equal(Speed);
    }

    [Test]
    public async Task ATaskWithoutAPositiveEstimate_GetsNoAdvice()
    {
        var result = await Source().Evaluate(At(Stats(1000), TaskSource(Estimate(rate: 0))), default);

        result.Options.Should().BeEmpty();
        result.MissingStats.Should().BeEmpty();
    }

    [Test]
    public async Task Provider_EmitsInvestments_WithBothPaybacks()
    {
        var items = await new StatUpgradeProvider(Source()).Evaluate(At(Stats(1000)), default);

        var mid = items[0];
        mid.Type.Should().Be(RecommendationTypes.Investment);
        mid.Kind.Should().Be(StatUpgradeProvider.Kind);
        var hours = 30_000_000 / MidGain;
        mid.Value!.PaybackHours.Should().BeApproximately(hours, 1e-6);
        mid.Value.PaybackHoursFull.Should().BeApproximately(hours, 1e-6, "no resale value yet");
        mid.Value.PaybackDays.Should().BeApproximately(hours / ActiveHours.PerWeek(PersonalEstimate())!.Value * 7, 1e-6);
        mid.Value.RateBasis.Should().Be("active_hour");
        mid.Steps.Select(s => s.OnClick).Should().Equal("/ahs Synthetic helmet mid", "/ahs Synthetic tool mid");
        items.Should().NotContain(i => i.Type == RecommendationTypes.Scan);
    }

    [Test]
    public async Task Provider_AsksForAStatsScan_WhenTheStatsAreUnknown()
    {
        var items = await new StatUpgradeProvider(Source()).Evaluate(At(null), default);

        var scan = items.Should().ContainSingle().Which;
        scan.Type.Should().Be(RecommendationTypes.Scan);
        scan.OnClick.Should().Be(StatUpgradeProvider.StatsCommand);
        scan.DataState.Should().Be(DataStates.Missing);
    }

    [Test]
    public async Task Provider_WithoutTasks_IsEmpty()
        => (await new StatUpgradeProvider(Source()).Evaluate(Context(Doing(CoalMining, Stats(1000)), null), default)).Should().BeEmpty();

    [Test]
    public async Task TheBreakpoint_CostsNothing_ButAnUnpricedSetupStaysUnknown()
    {
        var items = await new StatUpgradeProvider(Source()).Evaluate(Context(Doing(CoalMining, Stats(1000)), TaskSource(PersonalEstimate()), Prices), default);

        var breakpoint = items.Single(i => i.Id.EndsWith(":breakpoint"));
        breakpoint.Value!.UpfrontCost.Should().Be(0, "nothing to buy is free, so it sorts first");
        breakpoint.Value.PaybackHours.Should().BeNull();
        items.Where(i => !i.Id.EndsWith(":breakpoint")).Should().OnlyContain(i => i.Value!.UpfrontCost != 0);
    }

    private static async Task<IReadOnlyList<InvestmentOption>> RealBreakpoints(string task, double speed)
    {
        var live = new Dictionary<string, double>
        {
            ["Mining Speed"] = speed, ["Mining Fortune"] = 500, ["Ore Fortune"] = 100, ["Mining Spread"] = 0
        };
        var estimate = Estimate(Rate, task: task);
        estimate.Drops = [new TaskDropRate { ItemTag = "COAL", ContributionPerHour = Rate }];
        var ctx = Context(Doing(task, live), TaskSource(estimate), Prices);
        var result = await new GearSetupInvestmentSource(GearProfileCatalog.Embedded).Evaluate(ctx, default);
        return result.Options.Where(o => o.Id.EndsWith(":breakpoint")).ToList();
    }

    [Test]
    public async Task UnsupportedInstamineTarget_IsNotAnInvestment()
    {
        // at the 4-tick floor the next breakpoint is instamining, far above any speed the Gold setups reach
        (await RealBreakpoints("Gold Mining", 4_200)).Should().BeEmpty();

        var coal = (await RealBreakpoints("Coal Mining", 1_500)).Should().ContainSingle().Which;
        coal.Title.Should().Be("+301 Mining Speed for Coal Mining");
    }

    [TestCase("Mithril Mining", 4_200, "+")]
    [TestCase("Glacite Mining", 6_000, "+102 ")]
    public async Task ReachableBreakpoints_AreKept_AfterStatOverridesAndAboveTheBestSetup(string task, double speed, string title)
    {
        var breakpoint = (await RealBreakpoints(task, speed)).Should().ContainSingle().Which;
        breakpoint.Title.Should().StartWith(title);
    }

    [Test]
    public async Task Provider_MarksUnaffordableUpgrades_InsteadOfHidingThem()
    {
        var state = Doing(CoalMining, Stats(1000));
        state.ExtractedInfo.Purse = 5_000_000;

        var items = await new StatUpgradeProvider(Source()).Evaluate(Context(state, TaskSource(PersonalEstimate()), Prices), default);

        items.Single(i => i.Id.EndsWith(":mid")).Affordable.Should().BeFalse();
        items.Single(i => i.Id.EndsWith(":breakpoint")).Affordable.Should().BeNull("no cost is known");
    }
}

public class FarmingSetupTests
{
    private const string Wheat = "Wheat Farming";
    private const string Farming = "Farming Fortune";
    private const string Talisman = "FARMING_TALISMAN";
    private const double Rate = 1_000_000;

    private static IReadOnlyList<GearSetup> Setups(string task)
    {
        GearProfileCatalog.Embedded.TryGet(task, out var bound).Should().BeTrue();
        return GearBindingResolver.Resolve(bound.Profile, bound.Binding).Setups;
    }

    private static RecommendationContext Player(string task, IEnumerable<GearItem> items, string missing, int universal, int? crop)
    {
        var estimate = Estimate(Rate, task: task);
        estimate.Drops = [new TaskDropRate { ItemTag = "BULK", ContributionPerHour = Rate }];
        var tasks = TaskSource(estimate);
        tasks.Params.OwnedItemTags = items.Select(i => i.ItemTag).Except([missing]).ToHashSet();
        var stats = new Dictionary<string, double> { [Farming] = universal };
        if (crop.HasValue)
            stats[FarmingCrops.ForTask(task)!.FortuneStat] = crop.Value;
        var ctx = Context(Doing(task, stats), tasks);
        ctx.Info.CurrentProfileId = Guid.NewGuid();
        ctx.State.DataReceivedAt[ReceivedAtGuard.ProfilePets] = Now;
        ctx.State.DataReceivedAt[ReceivedAtGuard.LivePet] = Now;
        ctx.Info.Pets = missing == "PET_ELEPHANT" ? [] : [new() { Type = "ELEPHANT", Tier = "MYTHIC", Level = 100, LastUpdated = Now }];
        return ctx;
    }

    private static async Task<InvestmentOption> Purchase(RecommendationContext ctx, string tag)
    {
        var option = (await new GearSetupInvestmentSource().Find(ctx, default)).Should().ContainSingle().Which;
        option.Items.Select(i => i.ItemTag).Should().Equal(tag);
        return option;
    }

    [Test]
    public async Task FarmingMetrics_PublishZeroCountersBeforeObservations()
    {
        var registry = Metrics.NewCustomRegistry();
        CreateFarmingCounters(Metrics.WithCustomRegistry(registry));

        var samples = await FarmingSamples(registry);
        foreach (var reading in new[] { "present", "missing" })
            samples.Should().Contain($"evaluations_total{{crop_reading=\"{reading}\"}} 0.0");
        foreach (var tier in GearTiers.Upgrades)
            foreach (var outcome in new[] { "skipped", "unknown_gain", "known_gain" })
                samples.Should().Contain($"setups_total{{tier=\"{tier}\",outcome=\"{outcome}\"}} 0.0");
    }

    [Test]
    [NonParallelizable]
    public async Task FarmingMetrics_OpenMetricsOmitsExemplarsDuringTrace()
    {
        using var activity = new Activity("farming").SetIdFormat(ActivityIdFormat.W3C).Start();
        const string relic = "HELIANTHUS_RELIC";
        await Purchase(Player(Wheat, Setups(Wheat).Last().Items, relic, 1000, 320), relic);

        var samples = await FarmingSamples(Metrics.DefaultRegistry);
        foreach (var name in new[] { "fortune_bucket", "crop_fortune_bucket", "evaluations_total", "setups_total",
            "gain_coins_per_hour_bucket", "gain_ratio_bucket" })
            samples.Should().Contain(line => line.StartsWith(name));
        samples.Should().OnlyContain(line => !line.Contains(" # ") && !line.Contains("trace_id") && !line.Contains("span_id"));
    }

    private static async Task<string[]> FarmingSamples(CollectorRegistry registry)
    {
        const string prefix = "sky_playerstate_advisor_farming_";
        using var stream = new MemoryStream();
        await registry.CollectAndExportAsTextAsync(stream, ExpositionFormat.OpenMetricsText);
        return Encoding.UTF8.GetString(stream.ToArray()).Split('\n')
            .Where(line => line.StartsWith(prefix)).Select(line => line[prefix.Length..]).ToArray();
    }

    [TestCase(1000, 320, "present", "known_gain")]
    [TestCase(1000, 0, "present", "known_gain")]
    [TestCase(1000, null, "missing", "unknown_gain")]
    [TestCase(1038, 320, "present", "unknown_gain")]
    [NonParallelizable]
    public async Task FarmingMetrics_CountOneReadingAndEachSetup(int universal, int? crop, string availability, string outcome)
    {
        const string relic = "HELIANTHUS_RELIC";
        var ctx = Player(Wheat, Setups(Wheat).Last().Items, relic, universal, crop);
        var evaluations = FarmingEvaluations.WithLabels(availability);
        var measured = CropFortune.WithLabels(Wheat);
        var endgame = FarmingSetups.WithLabels("endgame", outcome);
        var skipped = FarmingSetups.WithLabels("budget", "skipped");
        var counts = (Evaluations: evaluations.Value, Endgame: endgame.Value, Skipped: skipped.Value);
        var fortune = (FarmingFortune.Count, FarmingFortune.Sum);
        var reading = (measured.Count, measured.Sum);
        var coins = (FarmingGain.Count, FarmingGain.Sum);
        var ratio = (FarmingGainRatio.Count, FarmingGainRatio.Sum);

        var option = await Purchase(ctx, relic);

        evaluations.Value.Should().Be(counts.Evaluations + 1);
        FarmingFortune.Count.Should().Be(fortune.Count + 1);
        FarmingFortune.Sum.Should().Be(fortune.Sum + universal);
        measured.Count.Should().Be(reading.Count + (crop.HasValue ? 1 : 0));
        measured.Sum.Should().Be(reading.Sum + (crop ?? 0));
        endgame.Value.Should().Be(counts.Endgame + 1);
        skipped.Value.Should().Be(counts.Skipped + 1);

        var known = outcome == "known_gain" ? 1 : 0;
        var gain = option.DeltaCoinsPerHour ?? 0;
        FarmingGain.Count.Should().Be(coins.Count + known);
        FarmingGain.Sum.Should().BeApproximately(coins.Sum + gain, 0.001);
        FarmingGainRatio.Count.Should().Be(ratio.Count + known);
        FarmingGainRatio.Sum.Should().BeApproximately(ratio.Sum + gain / Rate, 1e-8);
    }

    [TestCase(320, 26761)]
    [TestCase(100, 31667)]
    public async Task WheatSickle_UsesMeasuredCropFortuneWhenAvailable(int crop, int expected)
    {
        const string relic = "HELIANTHUS_RELIC";
        var ctx = Player(Wheat, Setups(Wheat).Single(s => s.Id == "endgame").Items, relic, 1000, crop);
        var option = await Purchase(ctx, relic);
        option.DeltaCoinsPerHour.Should().BeApproximately(expected, 1);
        option.StatDelta.Should().Contain(Farming, 38);
    }

    [Test]
    public async Task WheatSickle_MissingCropFortuneKeepsPurchaseWithUnknownGain()
    {
        const string relic = "HELIANTHUS_RELIC";
        var option = await Purchase(Player(Wheat, Setups(Wheat).Last().Items, relic, 1000, null), relic);

        option.DeltaCoinsPerHour.Should().BeNull();
        option.StatDelta.Should().BeEmpty();
    }

    [TestCase(940, null, null)]
    [TestCase(940, 270, 26761)]
    [TestCase(null, 270, null)]
    public async Task WheatHoeLore_OnlyCountsWhenTheMenuMeasuredTheFortuneTotal(int? farmingBase, int? cropBase, int? expectedGain)
    {
        const string relic = "HELIANTHUS_RELIC";
        var ctx = Player(Wheat, Setups(Wheat).Last().Items, relic, 1000, null);
        ctx.Info.LiveStats = [];
        ctx.Info.BaseStats = new() { ProfileId = ctx.ProfileId, At = Now.AddDays(-1), Stats = new() };
        if (farmingBase.HasValue)
            ctx.Info.BaseStats.Stats[Farming] = farmingBase.Value;
        if (cropBase.HasValue)
            ctx.Info.BaseStats.Stats["Wheat Fortune"] = cropBase.Value;
        var hoe = GearTestItems.Hoe();
        hoe.Description = "§7Wheat Fortune: §6+50\n" + hoe.Description;
        var gear = ctx.Info.CurrentGear = Armor(OldArmor);
        gear.ToolCandidates = OptimalTool.Candidates(GearTestItems.BareInventory(hotbar: [hoe]));
        gear.ToolAt = Now;

        if (!farmingBase.HasValue)
        {
            var result = await new GearSetupInvestmentSource().Evaluate(ctx, default);
            result.Options.Should().BeEmpty();
            var missing = result.MissingStats.Should().ContainSingle().Which;
            missing.TaskName.Should().Be(Wheat);
            missing.Stats.Should().Equal(Farming);
            return;
        }

        var option = await Purchase(ctx, relic);

        if (expectedGain.HasValue)
            option.DeltaCoinsPerHour.Should().BeApproximately(expectedGain.Value, 1);
        else
        {
            option.DeltaCoinsPerHour.Should().BeNull();
            option.StatDelta.Should().BeEmpty();
        }
    }

    [Test]
    public async Task ReachingUniversalTarget_KeepsPurchaseWithoutGainCliff()
    {
        const string relic = "HELIANTHUS_RELIC";
        var items = Setups(Wheat).Last().Items;
        var below = await Purchase(Player(Wheat, items, relic, 1037, 320), relic);
        below.DeltaCoinsPerHour.Should().BeApproximately(Rate / 1457, 1);
        var atTarget = await Purchase(Player(Wheat, items, relic, 1038, 320), relic);
        atTarget.DeltaCoinsPerHour.Should().BeNull();
        atTarget.Cost = 1_000_000;
        PaybackCalculator.Of(atTarget).Should().Be(Payback.None);
    }

    [Test]
    public async Task UnknownGain_RanksAfterKnownAndIsLabelledUnknown()
    {
        var ctx = Player(Wheat, Setups(Wheat).SelectMany(s => s.Items), Talisman, 893, 320);
        var advice = await new StatUpgradeProvider(new GearSetupInvestmentSource()).Evaluate(ctx, default);
        advice.First().Id.Should().EndWith(":endgame");
        var mid = RecommendationPlanBuilder.SortInvestments(advice).Last();
        mid.Id.Should().EndWith(":mid");
        mid.Value.CoinsPerHour.Should().BeNull();
        mid.Summary.Should().Contain("Gain unknown").And.NotContain("+0/h");
    }

    [Test]
    public async Task SquashRing_DoesNotAssumeAnActiveAccessoryTier()
    {
        const string ring = "SQUASH_RING";
        var ctx = Player(Wheat, Setups(Wheat).Single(s => s.Id == "mid").Items, ring, 893, 320);
        var option = await Purchase(ctx, ring);
        option.StatDelta.Should().NotContainKey("Wheat Fortune");
        option.Summary.Should().NotContain("Wheat Fortune");
        option.DeltaCoinsPerHour.Should().BeNull();
    }

    [TestCase("budget", 130)]
    [TestCase("mid", 136)]
    [TestCase("endgame", 143)]
    public async Task SingleMissingItem_PreservesMainPurchasesWithoutIncreasingGain(string tier, int expected)
    {
        var count = 0;
        foreach (var crop in FarmingCrops.All)
        {
            var setup = Setups(crop.Task).Single(s => s.Id == tier);
            // Main uses the binding's combined total against universal fortune alone.
            var universal = tier switch { "budget" => 815, "mid" => 893, _ => 1038 };
            var mainGain = Rate * (setup.Stats[Farming] - 700) / 800;
            foreach (var item in setup.Items.Where(i => i.Tradeable))
            {
                var ctx = Player(crop.Task, setup.Items, item.ItemTag, 700, 116);
                var option = await Purchase(ctx, item.ItemTag);
                option.Id.Should().Be($"upgrade_stat:{crop.Task}:{tier}");
                option.DeltaCoinsPerHour.Should().BeLessThanOrEqualTo(mainGain + 1e-6);
                option.DeltaCoinsPerHour.Should().BeApproximately(Rate * (universal - 700) / 916, 1);
                count++;
            }
        }
        count.Should().Be(expected);
    }

    [Test]
    public async Task BudgetAboveTarget_DoesNotRebuyBagTalisman()
    {
        // Main does not see the bag in OwnedItemTags. Only the Budget tool is owned.
        var ctx = Player(Wheat, Setups(Wheat).First().Items, Talisman, 950, 116);
        ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 1] = Now;
        (await new GearSetupInvestmentSource().Find(ctx, default)).Should().BeEmpty();
    }

    [Test]
    public async Task EmptyPetSlot_StillRecommendsElephant()
    {
        const string elephant = "PET_ELEPHANT";
        await Purchase(Player(Wheat, Setups(Wheat).First().Items, elephant, 700, 116), elephant);
    }

    [Test]
    public async Task EqualFortuneTotals_KeepAdvice()
    {
        var ctx = Player(Wheat, Setups(Wheat).Last().Items, Talisman, 975, 300);
        ctx.Info.BaseStats = new()
        {
            ProfileId = ctx.ProfileId, At = Now.AddDays(-1),
            Stats = new() { [Farming] = 895, ["Wheat Fortune"] = 320 }
        };
        var gear = ctx.Info.CurrentGear = Armor(OldArmor);
        gear.ToolCandidates = OptimalTool.Candidates(GearTestItems.BareInventory(hotbar: [GearTestItems.Hoe()]));
        gear.ToolAt = Now;
        await Purchase(ctx, Talisman);
    }

    [Test]
    public async Task AllTiersMissingTalisman_RecommendItOnce()
        => await Purchase(Player(Wheat, Setups(Wheat).SelectMany(s => s.Items), Talisman, 1100, 116), Talisman);
}
