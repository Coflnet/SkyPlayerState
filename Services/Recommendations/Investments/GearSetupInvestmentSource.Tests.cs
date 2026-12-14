using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Cassandra;
using Coflnet.Sky.Api.Client.Api;
using GearResaleItem = Coflnet.Sky.Api.Client.Model.GearResaleItem;
using GearResaleQuote = Coflnet.Sky.Api.Client.Model.GearResaleQuote;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Services.Gear;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tasks.Gear;
using Coflnet.Sky.PlayerState.Tests;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.InvestmentFixtures;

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
    public async Task UnknownMiningStats_KeepSetupOrder()
    {
        var result = await Source().Evaluate(At(new() { [Speed] = 1000 }), default);

        result.Options.Single(o => o.Id.EndsWith(":mid")).Summary.Should()
            .EndWith("Your Mining Fortune, Gemstone Fortune, Mining Spread, Pristine, Magic Find is unknown and left out.");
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

public class GearSetupInvestmentSourceCatalogTests
{
    private const string Wheat = "Wheat Farming";
    private const double Rate = 1_000_000;

    private static RecommendationContext Player(string task, Dictionary<string, double> live, params string[] owned)
    {
        var estimate = Estimate(Rate, task: task);
        estimate.Drops = [new TaskDropRate { ItemTag = "BULK", ContributionPerHour = Rate }];
        var tasks = TaskSource(estimate);
        tasks.Params.OwnedItemTags = owned.ToHashSet();
        var ctx = Context(Doing(task, live), tasks);
        ctx.Info.CurrentProfileId = Guid.NewGuid();
        ctx.State.Inventory = InventoryLayout.PlayerInventory(GearTestItems.BareInventory());
        ctx.State.DataReceivedAt[ReceivedAtGuard.Inventory] = Now;
        ctx.State.DataReceivedAt[ReceivedAtGuard.ProfilePets] = Now;
        ctx.Info.Pets = [new() { Type = "ELEPHANT", Tier = "MYTHIC", Level = 100, LastUpdated = Now }];
        ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 1] = Now;
        return ctx;
    }

    private static AccessoryBagService.BagPageRow Page(Guid profile, int page, int count, DateTime stored, params string[] tags) => new()
    {
        ProfileId = profile, Page = page, PageCount = count, UpdatedAt = stored,
        InventoryFingerprint = CropAccessoryUpgrades.Fingerprint([]),
        Accessories = Newtonsoft.Json.JsonConvert.SerializeObject(tags.Select(tag => new BagAccessory { Tag = tag, Page = page }))
    };

    private static AccessoryBag Bag(Guid profile, params string[] tags)
        => AccessoryBagService.Assemble([Page(profile, 1, 1, Now, tags)]);

    private static GearSetupInvestmentSource WithBag(params string[] tags)
        => new(GearProfileCatalog.Embedded, getBag: (_, profile) => Task.FromResult(Bag(profile!.Value, tags)));

    private static Task<InvestmentOption> Upgrade(string task, string tier, Dictionary<string, double> live, params string[] owned)
        => OptionFor(WithBag(), Player(task, live, owned), tier);

    private static async Task<InvestmentOption> OptionFor(GearSetupInvestmentSource source, RecommendationContext ctx, string tier)
    {
        var result = await source.Evaluate(ctx, default);
        return result.Options.Should().ContainSingle(o => o.Id.EndsWith(":" + tier)).Which;
    }

    [Test]
    public async Task FarmingKeepsOtherResolvedStats()
    {
        var profile = GearFixtures.Mutable(GearFixtures.Fortune);
        profile["bindings"]![1]!["statOverrides"]!["endgame"]!["Magic Find"] = 45;
        const string task = "Carrot Farming";
        var ctx = Context(Doing(task, new() { ["Farming Fortune"] = 100, ["Carrot Fortune"] = 50, ["Magic Find"] = 5 }), TaskSource(Estimate(task: task)));
        var source = new GearSetupInvestmentSource(GearFixtures.Catalog(profile.ToJsonString()));

        var endgame = (await source.Evaluate(ctx, default)).Options.Single(o => o.Id.EndsWith(":endgame"));

        endgame.StatDelta.Should().Contain("Farming Fortune", 100);
        endgame.StatDelta.Should().Contain("Magic Find", 40);
    }

    // Expected totals come from the Birch and Mithril bindings in profiles/foraging.json and profiles/mining-ore.json.
    [Test]
    public async Task BirchEndgame_UsesParkFortune()
    {
        var option = await Upgrade("Birch Foraging", "endgame", new() { ["Foraging Fortune"] = 400 });

        option.StatDelta.Should().Contain("Foraging Fortune", 520 - 400);
    }

    [TestCase("mid", 3319, 865, 0)]
    [TestCase("endgame", 4925, 1165, 15)]
    public async Task Mithril_UsesResolvedMetalStats(string tier, int speed, int fortune, int metal)
    {
        var live = new Dictionary<string, double>
        {
            [Speed] = 3000, [Fortune] = 700, ["Mining Spread"] = 200, ["Dwarven Metal Fortune"] = 5
        };

        var option = await Upgrade("Mithril Mining", tier, live);

        option.StatDelta.Should().BeEquivalentTo(new Dictionary<string, double>
        {
            [Speed] = speed - 3000, [Fortune] = fortune - 700, ["Mining Spread"] = 300 - 200, ["Dwarven Metal Fortune"] = metal - 5
        });
    }

    private static RecommendationContext MissingAccessory(string task, string tier, Dictionary<string, double> live)
    {
        GearProfileCatalog.Embedded.TryGet(task, out var bound).Should().BeTrue();
        var setup = GearBindingResolver.Resolve(bound.Profile, bound.Binding).Setups.Single(s => s.Id == tier);
        var owned = setup.Items.Where(i => i.Slot != "accessory").Select(i => i.ItemTag);
        return Player(task, live, owned.ToArray());
    }

    private static async Task<InvestmentOption> WithoutAccessory(string task, string tier, Dictionary<string, double> live, params string[] inventory)
    {
        var ctx = MissingAccessory(task, tier, live);
        for (var i = 0; i < inventory.Length; i++)
            ctx.State.Inventory[i] = RecommendationFixtures.InventoryItem(inventory[i], 1);
        (await ctx.TaskParams()).OwnedItemTags.UnionWith(GearOwnership.BuildOwnedTags(ctx.State));
        return await OptionFor(EmptyBagAt(ctx), ctx, tier);
    }

    private static GearSetupInvestmentSource EmptyBagAt(RecommendationContext ctx)
    {
        var row = Page(ctx.ProfileId, 1, 1, Now);
        row.InventoryFingerprint = CropAccessoryUpgrades.Fingerprint(ctx.State.Inventory);
        return new(GearProfileCatalog.Embedded, getBag: (_, _) => Task.FromResult(AccessoryBagService.Assemble([row])));
    }

    // Tool fortune depends on levels, which buying a relic cannot raise. https://hypixelskyblock.minecraft.wiki/w/Farming_Tools
    [TestCase(320)]
    [TestCase(100)]
    public async Task WheatUpgrade_PreservesOwnedToolCropFortune(int crop)
    {
        var live = new Dictionary<string, double> { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = crop };

        var option = await WithoutAccessory(Wheat, "endgame", live);

        option.Items.Select(i => i.ItemTag).Should().Equal("HELIANTHUS_RELIC");
        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * 40 / (1100 + crop), 1);
        option.StatDelta.Should().Contain("Farming Fortune", 40);
        option.StatDelta.Should().NotContainKey("Wheat Fortune");
    }

    // https://hypixelskyblock.minecraft.wiki/w/Squash_Ring
    [TestCase(Wheat, "Wheat Fortune")]
    [TestCase("Carrot Farming", "Carrot Fortune")]
    [TestCase("Potato Farming", "Potato Fortune")]
    [TestCase("Pumpkin Farming", "Pumpkin Fortune")]
    [TestCase("Melon Farming", "Melon Slice Fortune")]
    [TestCase("Cocoa Beans Farming", "Cocoa Beans Fortune")]
    public async Task MidUpgrade_AddsOnlyTheMissingRing(string task, string crop)
    {
        var option = await WithoutAccessory(task, "mid", new() { ["Farming Fortune"] = 893, [crop] = 165 });

        option.Items.Select(i => i.ItemTag).Should().Equal("SQUASH_RING");
        option.StatDelta.Should().Contain(crop, 20);
        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * 20 / 1158, 1);
    }

    [Test]
    public async Task ActiveRing_AddsNoCropFortuneToOtherPurchases()
    {
        var ctx = Player(Wheat, new() { ["Farming Fortune"] = 850, ["Wheat Fortune"] = 100 },
            "THEORETICAL_HOE_WHEAT_2", "SQUASH_RING");
        var option = await OptionFor(WithBag("SQUASH_RING"), ctx, "mid");

        option.StatDelta.Should().NotContainKey("Wheat Fortune");
        option.Items.Should().NotContain(i => i.ItemTag == "SQUASH_RING");
    }

    [Test]
    public async Task FermentoOwner_DoesNotBuyALowerRing()
    {
        var option = await Upgrade(Wheat, "mid", new() { ["Farming Fortune"] = 850, ["Wheat Fortune"] = 165 },
            "THEORETICAL_HOE_WHEAT_2", "FERMENTO_ARTIFACT");

        option.Items.Should().NotContain(i => i.ItemTag == "SQUASH_RING");
        option.StatDelta.Should().NotContainKey("Wheat Fortune");
    }

    // https://hypixelskyblock.minecraft.wiki/w/Cropie_Talisman and https://hypixelskyblock.minecraft.wiki/w/Squash_Ring
    [Test]
    public async Task SquashRing_ReplacesCropie()
    {
        var option = await WithoutAccessory(Wheat, "mid", new() { ["Farming Fortune"] = 893, ["Wheat Fortune"] = 165 }, "CROPIE_TALISMAN");

        option.StatDelta.Should().Contain("Wheat Fortune", 10);
    }

    // https://hypixelskyblock.minecraft.wiki/w/Fermento_Artifact and https://hypixelskyblock.minecraft.wiki/w/Helianthus_Relic
    [Test]
    public async Task Relic_ReplacesOnlyTheHighestOwnedCropAccessory()
    {
        var live = new Dictionary<string, double> { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 };

        var option = await WithoutAccessory(Wheat, "endgame", live, "FERMENTO_ARTIFACT", "SQUASH_RING", "CROPIE_TALISMAN");

        option.StatDelta.Should().Contain("Wheat Fortune", -30);
        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * (40 - 30) / 1420, 1);
    }

    [Test]
    public async Task FermentoInBag_ReducesRelicGainAndCoversRing()
    {
        var source = WithBag("FERMENTO_ARTIFACT");
        var endgame = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        var mid = MissingAccessory(Wheat, "mid", new() { ["Farming Fortune"] = 893, ["Wheat Fortune"] = 165 });

        (await OptionFor(source, endgame, "endgame")).DeltaCoinsPerHour.Should().BeApproximately(7042, 1);
        (await source.Evaluate(mid, default)).Options.Should().NotContain(o => o.Id.EndsWith(":mid"));
    }

    [TestCase("CROPIE_TALISMAN", 10)]
    [TestCase("SQUASH_RING", 0)]
    [TestCase("FERMENTO_ARTIFACT", 0)]
    [TestCase("HELIANTHUS_RELIC", 0)]
    public async Task RingUpgrade_AccountsForBagTier(string tag, int delta)
    {
        var ctx = Player(Wheat, new() { ["Farming Fortune"] = 850, ["Wheat Fortune"] = 165 }, "THEORETICAL_HOE_WHEAT_2");
        var option = await OptionFor(WithBag(tag), ctx, "mid");

        option.StatDelta.GetValueOrDefault("Wheat Fortune").Should().Be(delta);
        option.Items.Any(i => i.ItemTag == "SQUASH_RING").Should().Be(delta > 0);
    }

    [Test]
    public async Task RelicInBag_IsNotBoughtAgain()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });

        var result = await WithBag("HELIANTHUS_RELIC").Evaluate(ctx, default);

        result.Options.Should().NotContain(o => o.Id.EndsWith(":endgame"));
    }

    private sealed class BagReplay : IDisposable
    {
        private readonly ICluster cluster = Cluster.Builder().AddContactPoint("127.0.0.1").Build();
        private readonly Dictionary<int, AccessoryBagService.BagPageRow> rows = new();
        public RecommendationContext Context { get; }
        private readonly StatUpgradeProvider provider;

        public BagReplay(bool knowsCrop = true)
        {
            Context = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1250, ["Wheat Fortune"] = 320 });
            if (!knowsCrop)
                Context.Info.LiveStats!.Remove("Wheat Fortune");
            Context.State.DataReceivedAt.Clear();
            Context.State.DataReceivedAt[ReceivedAtGuard.ProfilePets] = Now;
            provider = new(new GearSetupInvestmentSource(GearProfileCatalog.Embedded,
                getBag: (_, _) => Task.FromResult(AccessoryBagService.Assemble(rows.Values.ToList()))));
        }

        public async Task Upload(string title, int ms, string? carried = null, string? stored = null, bool loaded = true)
        {
            var slots = GearTestItems.ChestView(hotbar: [GearTestItems.Hoe()]);
            if (loaded)
                slots[49] = new Item { ItemName = "§cClose" };
            if (stored != null)
                slots[0] = RecommendationFixtures.InventoryItem(stored, 1);
            if (carried != null)
                slots[54] = RecommendationFixtures.InventoryItem(carried, 1);
            if (title == "Stats & Equipment")
            {
                slots[11] = GearTestItems.Armor("HELIANTHUS_HELMET", "HELMET");
                slots[15] = new Item { ItemName = "Farming Stats", Description = "Farming Fortune 1,250\nWheat Fortune 320" };
            }
            using var args = new MockedUpdateArgs
            {
                currentState = Context.State,
                msg = new() { Kind = UpdateMessage.UpdateKind.INVENTORY, ReceivedAt = Now.AddMilliseconds(ms),
                    Chest = new() { Name = title, Items = slots, HeldSlot = 81 } }
            };
            if (AccessoryBagListener.ParsePageName(title) is { } page)
                args.AddService(AccessoryBagListenerTests.RecordBagWrites(cluster, values =>
                    rows[page.page] = AccessoryBagListenerTests.StoredPage(values, Context.ProfileId, page.page, page.pageCount)));
            await new InventoryChangeUpdate().Process(args);
            await new GearSnapshotListener().Process(args);
            await new AccessoryBagListener().Process(args);
        }

        public Task<IReadOnlyList<Recommendation>> Advice() => provider.Evaluate(Context, default);
        public void Dispose() => cluster.Dispose();
    }

    [TestCase("HELIANTHUS_RELIC")]
    [TestCase("FERMENTO_ARTIFACT")]
    [TestCase("SQUASH_RING")]
    [TestCase("CROPIE_TALISMAN")]
    [TestCase("FARMING_TALISMAN")]
    public async Task DeferredPage_UsesItsOwnInventoryBeforeOfferingAPurchase(string carried)
    {
        using var replay = new BagReplay();
        await replay.Upload("Auction House", -5000);
        await replay.Upload("Accessory Bag (2/2)", 0);
        await replay.Upload("Accessory Bag (1/2)", -800, carried);

        var advice = await replay.Advice();
        advice.Should().NotContain(r => r.Type == RecommendationTypes.Investment);
        advice.Should().ContainSingle().Which.Title.Should().Contain("Accessory Bag");
    }

    [Test]
    public async Task BlankPage_DoesNotEraseAnObservedRelic()
    {
        using var replay = new BagReplay();
        await replay.Upload("Accessory Bag", -800, stored: "HELIANTHUS_RELIC");
        await replay.Upload("Accessory Bag", 0, loaded: false);

        (await replay.Advice()).Should().BeEmpty();
        replay.Context.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 1].Should().Be(Now.AddMilliseconds(-800));
    }

    [Test]
    public async Task StatsScan_ValuesRelicWithoutReopeningTheBag()
    {
        using var replay = new BagReplay(knowsCrop: false);
        await replay.Upload("Accessory Bag", -800);
        (await replay.Advice()).Should().ContainSingle().Which.OnClick.Should().Be("/stats");

        await replay.Upload("Stats & Equipment", 0);
        replay.Context.Info.BaseStats!.Stats["Wheat Fortune"].Should().Be(320);
        var upgrade = (await replay.Advice()).Should().ContainSingle().Which;
        upgrade.RequiredItems.Should().ContainSingle().Which.ItemTag.Should().Be("HELIANTHUS_RELIC");
        upgrade.Value!.CoinsPerHour.Should().BeApproximately(23952, 1);
    }

    [Test]
    public async Task UnverifiedTopPurchase_OffersBagScanThenRechecksOwnership()
    {
        using var replay = new BagReplay();
        await replay.Upload("Accessory Bag", -800, loaded: false);
        var scan = (await replay.Advice()).Should().ContainSingle().Which;
        scan.Type.Should().Be(RecommendationTypes.Scan);
        scan.Steps.Should().ContainSingle().Which.Text.Should().Contain("Accessory Bag");
        scan.OnClick.Should().Be("/sbmenu");

        await replay.Upload("Accessory Bag", 0, stored: "HELIANTHUS_RELIC");
        (await replay.Advice()).Should().BeEmpty();
    }

    [TestCase("SQUASH_RING")]
    [TestCase("FARMING_TALISMAN")]
    public async Task MissingBag_ScansForOtherFarmingAccessories(string accessory)
    {
        var ctx = MissingAccessory(Wheat, "mid", new() { ["Farming Fortune"] = 893, ["Wheat Fortune"] = 165 });
        var owned = (await ctx.TaskParams()).OwnedItemTags;
        owned.Add("SQUASH_RING");
        owned.Remove(accessory);
        ctx.State.DataReceivedAt.Remove(ReceivedAtGuard.AccessoryBagPrefix + 1);

        var advice = await new StatUpgradeProvider(WithBag()).Evaluate(ctx, default);

        advice.Should().ContainSingle().Which.Title.Should().Contain("Accessory Bag");
    }

    [TestCase(1, true)]
    [TestCase(10_000_000, false)]
    public async Task BagScan_OnlyWhenUnverifiedSetupWinsOnPayback(int relicPrice, bool scan)
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 800, ["Wheat Fortune"] = 320 });
        ctx.State.DataReceivedAt.Remove(ReceivedAtGuard.AccessoryBagPrefix + 1);
        ctx.Info.BoosterCookieExpires = Now.AddDays(1);
        (await ctx.TaskParams()).OwnedItemTags.Remove("HELIANTHUS_HELMET");
        ctx.Prices["HELIANTHUS_HELMET"] = 1_000_000;
        ctx.Prices["HELIANTHUS_RELIC"] = relicPrice;

        var advice = await new StatUpgradeProvider(WithBag()).Evaluate(ctx, default);

        advice.Any(r => r.Type == RecommendationTypes.Scan && r.OnClick == "/accessorybag").Should().Be(scan);
        advice.Single(r => r.Type == RecommendationTypes.Investment).RequiredItems.Should().ContainSingle()
            .Which.ItemTag.Should().Be("HELIANTHUS_HELMET");
    }

    [Test]
    public async Task LegacyPageWithoutInventoryEvidence_RequiresScan()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        var legacy = new AccessoryBagService.BagPageRow
        {
            ProfileId = ctx.ProfileId, Page = 1, PageCount = 1, UpdatedAt = Now, Accessories = "[]"
        };
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded,
            getBag: (_, _) => Task.FromResult(AccessoryBagService.Assemble([legacy])));

        (await new StatUpgradeProvider(source).Evaluate(ctx, default)).Should().ContainSingle()
            .Which.Type.Should().Be(RecommendationTypes.Scan);
    }

    [Test]
    public async Task UnrelatedInventoryChange_KeepsLoadedPages()
    {
        using var replay = new BagReplay();
        await replay.Upload("Accessory Bag (1/2)", -800);
        await replay.Upload("Accessory Bag (2/2)", -400);
        await replay.Upload("Auction House", 0, carried: "WHEAT");

        (await replay.Advice()).Should().ContainSingle().Which.Type.Should().Be(RecommendationTypes.Investment);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RelicMovedIntoBag_RequiresAnotherBagUpload(bool warmCache)
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        ctx.State.Inventory[0] = RecommendationFixtures.InventoryItem("HELIANTHUS_RELIC", 1);
        var source = EmptyBagAt(ctx);
        if (warmCache)
            (await source.Evaluate(ctx, default)).Options.Should().BeEmpty();

        // The client need not upload the changed bag slot or upload on close.
        ctx.State.Inventory[0] = new Item();
        ctx.State.DataReceivedAt[ReceivedAtGuard.Inventory] = Now.AddMilliseconds(200);

        (await source.Evaluate(ctx, default)).Options.Should().BeEmpty();
    }

    private static async Task RecordInventories(RecommendationContext ctx, DateTime earlier, bool moveRelic)
    {
        ctx.State.DataReceivedAt.Remove(ReceivedAtGuard.Inventory);
        var listener = new InventoryChangeUpdate();
        var relic = moveRelic ? RecommendationFixtures.InventoryItem("HELIANTHUS_RELIC", 1) : null;
        using var args = new UpdateArgs
        {
            currentState = ctx.State,
            msg = new() { Kind = UpdateMessage.UpdateKind.INVENTORY, ReceivedAt = earlier, Chest = new() { Items = GearTestItems.BareInventory(firstMain: relic) } }
        };
        await listener.Process(args);
        args.msg.ReceivedAt = Now;
        args.msg.Chest.Items = GearTestItems.BareInventory();
        await listener.Process(args);
    }

    [Test]
    public async Task OlderBagPage_CannotProveAbsenceWhenAnotherPageIsCurrent()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        var earlier = Now.AddSeconds(-1);
        await RecordInventories(ctx, earlier, moveRelic: true);
        ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 2] = earlier;
        var older = Page(ctx.ProfileId, 2, 2, earlier);
        older.InventoryFingerprint = CropAccessoryUpgrades.Fingerprint([RecommendationFixtures.InventoryItem("HELIANTHUS_RELIC", 1)]);
        var bag = AccessoryBagService.Assemble([Page(ctx.ProfileId, 1, 2, Now), older]);
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (_, _) => Task.FromResult(bag));

        (await source.Evaluate(ctx, default)).Options.Should().BeEmpty();
    }

    [TestCase(1)]
    [TestCase(2)]
    public async Task BagRowNewerThanClaim_CannotProveAbsenceAndIsRetried(int pageCount)
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        var claim = pageCount == 1 ? Now : Now.AddSeconds(-1);
        var rows = new List<AccessoryBagService.BagPageRow> { Page(ctx.ProfileId, 1, pageCount, claim.AddMilliseconds(200)) };
        if (pageCount == 2)
        {
            // The newer page still matches, so checking just the newest timestamp would miss the mismatch.
            await RecordInventories(ctx, claim, moveRelic: false);
            ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 1] = claim;
            ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 2] = Now;
            rows.Add(Page(ctx.ProfileId, 2, 2, Now));
        }
        var reads = 0;
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (_, _) =>
        {
            reads++;
            return Task.FromResult(AccessoryBagService.Assemble(rows));
        });

        var before = await source.Evaluate(ctx, default);
        rows[0] = Page(ctx.ProfileId, 1, pageCount, claim, "HELIANTHUS_RELIC");
        var after = await source.Evaluate(ctx, default);

        before.Options.Should().BeEmpty();
        after.Options.Should().BeEmpty();
        reads.Should().Be(2);
    }

    [TestCase(0)]
    [TestCase(1234)]
    public async Task FirstAuthenticatedBagUpload_AcceptsCassandraMillisecondPrecision(int extraTicks)
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        var stored = Now.AddHours(-1);
        var received = stored.AddTicks(extraTicks);
        ctx.State.AuthenticatedSince = received;
        ctx.State.DataReceivedAt[ReceivedAtGuard.Inventory] = received;
        ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 1] = received;
        var row = Page(ctx.ProfileId, 1, 1, stored, "FERMENTO_ARTIFACT");
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (_, _) => Task.FromResult(AccessoryBagService.Assemble([row])));

        var option = await OptionFor(source, ctx, "endgame");

        option.DeltaCoinsPerHour.Should().BeApproximately(7042, 1);
    }

    [Test]
    public async Task StoredFermento_DoesNotReduceRelicGain()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        var storage = GearOwnership.BuildOwnedTags(ctx.State, [[RecommendationFixtures.InventoryItem("FERMENTO_ARTIFACT", 1)]]);
        (await ctx.TaskParams()).OwnedItemTags.UnionWith(storage);

        var option = await OptionFor(WithBag(), ctx, "endgame");

        option.DeltaCoinsPerHour.Should().BeApproximately(28169, 1);
        option.StatDelta.Should().NotContainKey("Wheat Fortune");
    }

    [TestCase(Wheat, "Wheat Fortune", "HELIANTHUS_RELIC")]
    [TestCase("Sunflower Farming", "Sunflower Fortune", "HELIANTHUS_RELIC")]
    [TestCase(Wheat, "Wheat Fortune", "FARMING_TALISMAN")]
    public async Task UnknownBag_DoesNotCreditPotentialDuplicates(string task, string crop, string accessory)
    {
        var ctx = MissingAccessory(task, "endgame", new() { ["Farming Fortune"] = 1240, [crop] = 320 });
        var owned = (await ctx.TaskParams()).OwnedItemTags;
        owned.Add("HELIANTHUS_RELIC");
        owned.Remove(accessory);
        ctx.State.DataReceivedAt.Remove(ReceivedAtGuard.AccessoryBagPrefix + 1);

        var result = await WithBag().Evaluate(ctx, default);

        result.Options.Should().NotContain(o => o.Id.EndsWith(":endgame"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task MissingCrop_ChecksBagBeforeRequestingStats(bool ownsRelic)
    {
        var ctx = MissingAccessory("Sunflower Farming", "endgame", new() { ["Farming Fortune"] = 1240 });

        var source = WithBag(ownsRelic ? ["HELIANTHUS_RELIC"] : []);
        var result = await source.Evaluate(ctx, default);

        result.Options.Should().BeEmpty();
        result.MissingStats.Should().HaveCount(ownsRelic ? 0 : 1, "only a missing Relic requires a valuation");
    }

    [Test]
    public async Task BagReads_RequireAnEligiblePurchaseAndCacheByProfileAndPageUpdate()
    {
        var reads = new List<(Guid, Guid?)>();
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (player, profile) =>
        {
            reads.Add((player, profile));
            return Task.FromResult(Bag(profile!.Value));
        });
        var live = new Dictionary<string, double> { ["Farming Fortune"] = 893, ["Wheat Fortune"] = 165 };
        await source.Evaluate(Player("Birch Foraging", new() { ["Foraging Fortune"] = 400 }), default);
        await source.Evaluate(Player(Wheat, live), default); // Missing the untradeable tools
        var ctx = MissingAccessory(Wheat, "mid", live);
        ctx.State.DataReceivedAt.Remove(ReceivedAtGuard.AccessoryBagPrefix + 1);
        await source.Evaluate(ctx, default);
        reads.Should().BeEmpty();

        ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 1] = Now;
        await source.Evaluate(ctx, default);
        await source.Evaluate(ctx, default);
        reads.Should().Equal((ctx.PlayerUuid, ctx.ProfileId));

        ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 2] = Now;
        await source.Evaluate(ctx, default);
        ctx.Info.CurrentProfileId = Guid.NewGuid();
        await source.Evaluate(ctx, default);
        reads.Should().HaveCount(3);
        reads.Last().Should().Be((ctx.PlayerUuid, ctx.ProfileId));
    }

    [TestCase("missing")]
    [TestCase("incomplete")]
    [TestCase("wrong profile")]
    [TestCase("unavailable")]
    public async Task UnconfirmedBag_DoesNotAssumeEmpty(string reason)
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (_, _) => reason switch
        {
            "missing" => Task.FromResult(new AccessoryBag()),
            "incomplete" => Task.FromResult(new AccessoryBag { ProfileId = ctx.ProfileId, SeenPages = [1], PageCount = 2, UpdatedAt = Now }),
            "wrong profile" => Task.FromResult(Bag(Guid.Empty, "HELIANTHUS_RELIC")),
            _ => Task.FromException<AccessoryBag>(new TimeoutException())
        });

        var result = await source.Evaluate(ctx, default);
        result.Options.Should().NotContain(o => o.Id.EndsWith(":endgame"));
    }

    [Test]
    public async Task PumpkinRing_DoesNotSubtractCropie()
    {
        var option = await WithoutAccessory("Pumpkin Farming", "mid",
            new() { ["Farming Fortune"] = 893, ["Pumpkin Fortune"] = 165 }, "CROPIE_TALISMAN");

        option.StatDelta.Should().Contain("Pumpkin Fortune", 20);
    }

    [TestCase("Sunflower")]
    [TestCase("Moonflower")]
    [TestCase("Wild Rose")]
    public async Task FlowerRelic_DoesNotSubtractFermento(string flower)
    {
        var crop = flower + " Fortune";
        var ctx = MissingAccessory(flower + " Farming", "endgame", new() { ["Farming Fortune"] = 1000, [crop] = 320 });

        var option = await OptionFor(WithBag("FERMENTO_ARTIFACT"), ctx, "endgame");

        option.StatDelta.Should().NotContainKey(crop);
        option.DeltaCoinsPerHour.Should().BeApproximately(28169, 1);
    }

    private static void AddWheatBaseAndGear(RecommendationContext ctx)
    {
        ctx.Info.BaseStats = new()
        {
            ProfileId = ctx.ProfileId, At = Now.AddDays(-1),
            Stats = new() { ["Farming Fortune"] = 940, ["Wheat Fortune"] = 320 }
        };
        var gear = ctx.Info.CurrentGear = Armor(OldArmor);
        gear.ToolCandidates = OptimalTool.Candidates(GearTestItems.BareInventory(hotbar: [GearTestItems.Hoe()]));
        gear.ToolAt = Now;
    }

    [Test]
    public async Task CropOnlyTab_CannotBeUndercutByOlderGear()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Wheat Fortune"] = 320 });
        AddWheatBaseAndGear(ctx);
        ctx.Info.BaseStats!.Stats["Wheat Fortune"] = 100;

        var option = await OptionFor(WithBag(), ctx, "endgame");

        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * 40 / 1420, 1);
    }

    [TestCase("Wheat Fortune")]
    [TestCase("Farming Fortune")]
    public async Task ToolLoreAlone_DoesNotSupplyFortuneTotal(string missing)
    {
        var live = new Dictionary<string, double> { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 };
        live.Remove(missing);
        var ctx = MissingAccessory(Wheat, "endgame", live);
        AddWheatBaseAndGear(ctx);
        ctx.Info.BaseStats!.Stats.Remove(missing);
        ctx.Info.CurrentGear!.ToolCandidates[0].Stats[missing] = 60;

        var result = await WithBag().Evaluate(ctx, default);

        result.Options.Should().BeEmpty();
        result.MissingStats.Should().ContainSingle().Which.Stats.Should().Equal(missing);
    }

    [TestCase("endgame", "FERMENTO_ARTIFACT", 10)]
    [TestCase("mid", "CROPIE_TALISMAN", 5)]
    public async Task CropBelowActiveBonus_WaitsForRefreshedTotal(string tier, string active, int crop)
    {
        var ctx = MissingAccessory(Wheat, tier, new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = crop });
        var source = WithBag(active);

        var result = await source.Evaluate(ctx, default);

        result.Options.Should().BeEmpty();
        result.MissingStats.Should().ContainSingle().Which.Stats.Should().Equal("Wheat Fortune");
        ctx.Info.LiveStats!["Wheat Fortune"] = 320;
        ctx.Info.LiveStatsAt = Now;
        var option = await OptionFor(source, ctx, tier);
        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * 10 / 1420, 1);
    }

    [Test]
    public async Task UnknownBag_StillChecksObservedArtifactAgainstCropTotal()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 970, ["Wheat Fortune"] = 10 });
        (await ctx.TaskParams()).OwnedItemTags.Remove("HELIANTHUS_HELMET");
        ctx.State.Inventory[0] = RecommendationFixtures.InventoryItem("FERMENTO_ARTIFACT", 1);
        ctx.State.DataReceivedAt.Remove(ReceivedAtGuard.AccessoryBagPrefix + 1);

        var result = await WithBag().Evaluate(ctx, default);

        result.Options.Should().BeEmpty();
        result.MissingStats.Should().ContainSingle().Which.Stats.Should().Equal("Wheat Fortune");
    }

    [Test]
    public async Task FullyOwnedSetups_DoNotPromptForConflictingStats()
    {
        GearProfileCatalog.Embedded.TryGet(Wheat, out var bound).Should().BeTrue();
        var owned = GearBindingResolver.Resolve(bound.Profile, bound.Binding).Setups.SelectMany(s => s.Items).Select(i => i.ItemTag);
        var ctx = Player(Wheat, new() { ["Farming Fortune"] = 1040, ["Wheat Fortune"] = 200 }, owned.ToArray());
        AddWheatBaseAndGear(ctx);

        var advice = await new StatUpgradeProvider(WithBag("HELIANTHUS_RELIC")).Evaluate(ctx, default);

        advice.Should().BeEmpty();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task FreshStats_DoNotPromptAgainWhenTabOmitsCrop(bool menuHasCrop)
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1040 });
        AddWheatBaseAndGear(ctx);
        ctx.Info.BaseStats!.At = ctx.Info.CurrentGear!.ArmorAt = Now;
        if (!menuHasCrop)
            ctx.Info.BaseStats.Stats.Remove("Wheat Fortune");
        var provider = new StatUpgradeProvider(WithBag());

        var advice = await provider.Evaluate(ctx, default);

        advice.Should().BeEmpty();
        ctx.Info.BaseStats.At = Now - CurrentStatResolver.TabMaxAge - TimeSpan.FromMinutes(1);
        (await provider.Evaluate(ctx, default)).Should().ContainSingle(r => r.OnClick == StatUpgradeProvider.StatsCommand);
    }

    [Test]
    public async Task UnprofitableHelmet_DoesNotPromptForMissingCrop()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1040 });
        (await ctx.TaskParams()).OwnedItemTags.Remove("HELIANTHUS_HELMET");

        var advice = await new StatUpgradeProvider(WithBag("HELIANTHUS_RELIC")).Evaluate(ctx, default);

        advice.Should().BeEmpty();
    }

    [Test]
    public async Task CompleteBaseAndGear_FillsInWhenTabFortuneAgrees()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000 });
        AddWheatBaseAndGear(ctx);

        var option = await OptionFor(WithBag(), ctx, "endgame");

        option.DeltaCoinsPerHour.Should().BeApproximately(28169, 1);
        option.DataSeenAt.Should().Be(ctx.Info.BaseStats!.At);
    }

    [Test]
    public async Task OlderCompleteReading_CannotUndercutLiveFortune()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1040 });
        (await ctx.TaskParams()).OwnedItemTags.Remove("HELIANTHUS_HELMET");
        AddWheatBaseAndGear(ctx);

        var result = await WithBag("HELIANTHUS_RELIC").Evaluate(ctx, default);

        result.Options.Should().NotContain(o => o.Id.EndsWith(":endgame"));
    }

    [TestCase(950, 320)]
    [TestCase(1000, 200)]
    public async Task ConflictingCompleteReadings_UseConservativeFortune(int universal, int crop)
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = universal, ["Wheat Fortune"] = crop });
        AddWheatBaseAndGear(ctx);

        var option = await OptionFor(WithBag(), ctx, "endgame");

        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * 40 / 1420, 1);
    }

    [Test]
    public async Task OpposingFortuneChanges_RequireANewReading()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1040, ["Wheat Fortune"] = 200 });
        AddWheatBaseAndGear(ctx);

        var result = await WithBag().Evaluate(ctx, default);

        result.Options.Should().BeEmpty();
        result.MissingStats.Should().ContainSingle();
    }

    [TestCase(1100, 200, 1080, false)]
    [TestCase(1100, 200, 1000, true)]
    [TestCase(1000, 400, 1080, true)]
    public async Task OpposingFortunes_OnlyPromptForPotentialHelmetGain(int tab, int crop, int gear, bool prompt)
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = tab, ["Wheat Fortune"] = crop });
        (await ctx.TaskParams()).OwnedItemTags.Remove("HELIANTHUS_HELMET");
        AddWheatBaseAndGear(ctx);
        ctx.Info.BaseStats!.Stats["Farming Fortune"] = gear - 60; // Hoe lore

        var advice = await new StatUpgradeProvider(WithBag("HELIANTHUS_RELIC")).Evaluate(ctx, default);

        if (prompt)
            advice.Should().ContainSingle(r => r.OnClick == StatUpgradeProvider.StatsCommand);
        else
            advice.Should().BeEmpty();
    }

    [Test]
    public async Task MatchingCompleteReadings_UseTheMostRecentSource()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        AddWheatBaseAndGear(ctx);
        ctx.Info.BaseStats!.At = ctx.Info.CurrentGear!.ArmorAt = Now;

        var option = await OptionFor(WithBag(), ctx, "endgame");

        option.DataSeenAt.Should().Be(Now);
    }

    [Test]
    public void FarmingOverrides_OnlyAddDocumentedCropParts()
    {
        const string fortune = "Farming Fortune";
        var profile = GearProfileCatalog.Embedded.Profiles.Single(p => p.Id == "farming");
        var raw = profile.Setups.ToDictionary(s => s.Id, s => s.Stats[fortune]);
        raw.Should().BeEquivalentTo(new Dictionary<string, double> { ["budget"] = 815, ["mid"] = 893, ["endgame"] = 1038 });
        foreach (var binding in profile.Bindings)
        {
            var ring = binding.ItemOverrides!.GetValueOrDefault("mid:accessory")?.ItemTag == "SQUASH_RING" ? 20 : 0;
            var parts = binding.StatOverrides!.ToDictionary(k => k.Key, k => k.Value[fortune] - raw[k.Key]);
            parts.Should().BeEquivalentTo(new Dictionary<string, double>
            {
                ["budget"] = 60, ["mid"] = 120 + ring, ["endgame"] = 200
            }, binding.Task);
        }
    }

    [Test]
    public async Task MissingRawFortune_SkipsCombinedOverride()
    {
        var catalog = GearFixtures.Catalog(GearFixtures.Fortune);
        catalog.Profiles.Single().Setups.Single(s => s.Id == "endgame").Stats.Remove("Farming Fortune");
        var ctx = Player("Carrot Farming", new() { ["Farming Fortune"] = 100, ["Carrot Fortune"] = 50 });

        var result = await new GearSetupInvestmentSource(catalog).Evaluate(ctx, default);

        result.Options.Should().Contain(o => o.Id.EndsWith(":mid")).And.NotContain(o => o.Id.EndsWith(":endgame"));
    }

    [Test]
    public async Task AccessoryOnly_LeavesUnrelatedFortuneAlone()
    {
        var option = await WithoutAccessory(Wheat, "mid", new() { ["Farming Fortune"] = 700, ["Wheat Fortune"] = 200 });

        option.StatDelta.Should().BeEquivalentTo(new Dictionary<string, double> { ["Wheat Fortune"] = 20 });
        option.DeltaCoinsPerHour.Should().BeApproximately(20_000, 1);
    }

    [Test]
    public async Task TalismanOnly_AddsThreeUniversalFortune()
    {
        var ctx = MissingAccessory(Wheat, "mid", new() { ["Farming Fortune"] = 700, ["Wheat Fortune"] = 200 });
        var owned = (await ctx.TaskParams()).OwnedItemTags;
        owned.Remove("FARMING_TALISMAN");
        owned.Add("SQUASH_RING");

        var option = await OptionFor(WithBag(), ctx, "mid");

        option.StatDelta.Should().BeEquivalentTo(new Dictionary<string, double> { ["Farming Fortune"] = 3 });
        (await WithBag("FARMING_TALISMAN").Evaluate(ctx, default)).Options.Should().NotContain(o => o.Id.EndsWith(":mid"));
    }

    [Test]
    public async Task MissingCrop_SkipsPossibleRelicLoss()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1020 });
        ctx.State.Inventory[0] = RecommendationFixtures.InventoryItem("FERMENTO_ARTIFACT", 1);

        var result = await EmptyBagAt(ctx).Evaluate(ctx, default);

        result.Options.Should().NotContain(o => o.Id.EndsWith(":endgame"));
    }

    [Test]
    public async Task MissingCrop_RequestsStatsInsteadOfRankingInflatedGain()
    {
        var ctx = MissingAccessory(Wheat, "mid", new() { ["Farming Fortune"] = 700 });
        (await ctx.TaskParams()).OwnedItemTags.Remove("SQUASH_HELMET");
        var source = WithBag("SQUASH_RING");

        var result = await source.Evaluate(ctx, default);

        result.Options.Should().BeEmpty();
        result.MissingStats.Should().ContainSingle().Which.Stats.Should().Equal("Wheat Fortune");
        ctx.Info.LiveStats!["Wheat Fortune"] = 300;
        var option = await OptionFor(source, ctx, "mid");
        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * 193 / 1100, 1);
    }

    [TestCase("budget", "THEORETICAL_HOE_WHEAT_1", 820, 855)]
    [TestCase("mid", "THEORETICAL_HOE_WHEAT_2", 900, 933)]
    public async Task LowerSetup_KeepsActiveRelic(string tier, string tool, int current, int target)
    {
        var ctx = Player(Wheat, new() { ["Farming Fortune"] = current, ["Wheat Fortune"] = 165 }, tool);

        var option = await OptionFor(WithBag("HELIANTHUS_RELIC"), ctx, tier);

        option.StatDelta.Should().Contain("Farming Fortune", target - current);
        option.Items.Should().NotContain(i => i.ItemTag == "SQUASH_RING");
    }

    [TestCase("endgame", "HELIANTHUS_RELIC", "HELIANTHUS_HELMET", "FERMENTO_ARTIFACT", -30)]
    [TestCase("mid", "SQUASH_RING", "SQUASH_HELMET", "CROPIE_TALISMAN", 10)]
    public async Task StoredAccessory_ReplacesActiveTier(string tier, string stored, string helmet, string active, int delta)
    {
        var ctx = MissingAccessory(Wheat, tier, new() { ["Farming Fortune"] = 800, ["Wheat Fortune"] = 200 });
        var owned = (await ctx.TaskParams()).OwnedItemTags;
        owned.Remove(helmet);
        owned.UnionWith(GearOwnership.BuildOwnedTags(ctx.State, [[RecommendationFixtures.InventoryItem(stored, 1)]]));

        var option = await OptionFor(WithBag(active), ctx, tier);

        option.Items.Select(i => i.ItemTag).Should().Equal(helmet);
        option.StatDelta.Should().Contain("Wheat Fortune", delta);
    }

    [TestCase("partial bag")]
    [TestCase("missing inventory")]
    [TestCase("stale inventory")]
    public async Task UncertainActiveTier_CreditsNoRingGain(string reason)
    {
        var ctx = Player(Wheat, new() { ["Farming Fortune"] = 850, ["Wheat Fortune"] = 165 }, "THEORETICAL_HOE_WHEAT_2");
        var bag = Bag(ctx.ProfileId);
        ctx.State.AuthenticatedSince = Now.AddHours(-1);
        if (reason == "partial bag")
            bag.PageCount = 2;
        else if (reason == "missing inventory")
            ctx.State.DataReceivedAt.Remove(ReceivedAtGuard.Inventory);
        else
            ctx.State.DataReceivedAt[ReceivedAtGuard.Inventory] = Now.AddDays(-1);
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (_, _) => Task.FromResult(bag));

        var option = await OptionFor(source, ctx, "mid");

        option.StatDelta.Should().NotContainKey("Wheat Fortune");
        option.StatDelta.Should().Contain("Farming Fortune", 893 - 3 - 850);
        option.Items.Should().NotContain(i => i.ItemTag == "SQUASH_RING" || i.ItemTag == "FARMING_TALISMAN");
        option.Confidence.Should().Be("low");
        option.Summary.Should().Contain("active crop accessory tier is unknown");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task OldBagPage_CannotContributeRelicFortune(bool mixedPages)
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 800, ["Wheat Fortune"] = 320 });
        (await ctx.TaskParams()).OwnedItemTags.Remove("HELIANTHUS_HELMET");
        ctx.State.AuthenticatedSince = Now.AddHours(-1);
        if (mixedPages)
            ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 2] = Now;
        List<AccessoryBagService.BagPageRow> rows = mixedPages
            ? [Page(ctx.ProfileId, 1, 2, Now), Page(ctx.ProfileId, 2, 2, Now.AddDays(-7), "HELIANTHUS_RELIC")]
            : [Page(ctx.ProfileId, 1, 1, Now.AddMinutes(-1), "HELIANTHUS_RELIC")];
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (_, _) => Task.FromResult(AccessoryBagService.Assemble(rows)));

        var option = await OptionFor(source, ctx, "endgame");
        option.Confidence.Should().Be("low");
        option.StatDelta.Should().Contain("Farming Fortune", 1038 - 40 - 800);
    }

    [Test]
    public async Task DelayedPage_InvalidatesBagEvenWhenNewestTimeIsUnchanged()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        await RecordInventories(ctx, Now.AddMinutes(-1), moveRelic: false);
        var rows = new List<AccessoryBagService.BagPageRow> { Page(ctx.ProfileId, 1, 2, Now) };
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (_, _) => Task.FromResult(AccessoryBagService.Assemble(rows)));
        (await source.Evaluate(ctx, default)).Options.Should().NotContain(o => o.Id.EndsWith(":endgame"));

        rows.Add(Page(ctx.ProfileId, 2, 2, Now.AddMinutes(-1), "FERMENTO_ARTIFACT"));
        ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 2] = Now.AddMinutes(-1);
        var option = await OptionFor(source, ctx, "endgame");

        option.StatDelta.Should().Contain("Wheat Fortune", -30);
    }

    [TestCase(1)]
    [TestCase(2)]
    public async Task SupersededBagPage_IsRetriedWithoutAnotherClaim(int pageCount)
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        var rows = new List<AccessoryBagService.BagPageRow> { Page(ctx.ProfileId, 1, pageCount, Now.AddSeconds(-2)) };
        if (pageCount == 2)
        {
            ctx.State.DataReceivedAt[ReceivedAtGuard.AccessoryBagPrefix + 2] = Now;
            rows.Add(Page(ctx.ProfileId, 2, pageCount, Now));
        }
        var reads = 0;
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (_, _) =>
        {
            reads++;
            return Task.FromResult(AccessoryBagService.Assemble(rows));
        });

        var before = await source.Evaluate(ctx, default);

        rows[0] = Page(ctx.ProfileId, 1, pageCount, Now, "FERMENTO_ARTIFACT");
        var after = await OptionFor(source, ctx, "endgame");

        reads.Should().Be(2);
        before.Options.Should().NotContain(o => o.Id.EndsWith(":endgame"));
        after.StatDelta.Should().Contain("Wheat Fortune", -30);
    }

    [Test]
    public async Task StalledBag_FallsBackBeforeCallerDeadline()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 800, ["Wheat Fortune"] = 320 });
        (await ctx.TaskParams()).OwnedItemTags.Remove("HELIANTHUS_HELMET");
        var pending = new TaskCompletionSource<AccessoryBag>();
        var reads = 0;
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (_, _) =>
        {
            reads++;
            return pending.Task;
        });
        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        var result = await source.Evaluate(ctx, caller.Token);

        var option = result.Options.Single(o => o.Id.EndsWith(":endgame"));
        option.Items.Select(i => i.ItemTag).Should().Equal("HELIANTHUS_HELMET");
        option.StatDelta.Should().Contain("Farming Fortune", 1038 - 40 - 800);
        option.Confidence.Should().Be("low");
        await source.Evaluate(ctx, caller.Token);
        reads.Should().Be(1);
    }

    [Test]
    public void BagRead_PropagatesCallerCancellation()
    {
        var ctx = MissingAccessory(Wheat, "endgame", new() { ["Farming Fortune"] = 1000, ["Wheat Fortune"] = 320 });
        using var caller = new CancellationTokenSource();
        var source = new GearSetupInvestmentSource(GearProfileCatalog.Embedded, getBag: (_, _) =>
        {
            caller.Cancel();
            return Task.FromCanceled<AccessoryBag>(caller.Token);
        });

        Assert.CatchAsync<OperationCanceledException>(() => source.Evaluate(ctx, caller.Token));
    }

    [Test]
    public void Registration_UsesResaleAndBagConstructor()
    {
        var services = new ServiceCollection().AddRecommendations();
        services.AddSingleton(Mock.Of<ITasksApiAsync>());
        services.AddSingleton<GearResalePricing>();
        var requested = false;
        services.AddSingleton<AccessoryBagService>(_ => { requested = true; return null!; });
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<GearSetupInvestmentSource>();

        requested.Should().BeTrue();
    }
}
