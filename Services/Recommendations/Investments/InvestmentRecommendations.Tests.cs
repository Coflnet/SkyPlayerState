using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tasks.Gear;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.InvestmentFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class InvestmentRecommendationsTests
{
    private static readonly HashSet<string> NoBazaar = [];

    private static List<Recommendation> From(params InvestmentOption[] options)
        => InvestmentRecommendations.From(options, "upgrade_test", Context(Doing(), null), NoBazaar);

    [Test]
    public void Options_AreRankedByPayback_UnknownLast_ThenByGain()
    {
        var items = From(
            Option("a", cost: null, gain: 900),
            Option("b", cost: 1000, gain: 10), // 100 h
            Option("c", cost: 1000, gain: 100), // 10 h
            Option("d", cost: null, gain: 1000));

        items.Select(i => i.Id).Should().Equal("c", "b", "d", "a");
    }

    [Test]
    public void OnlyTheBestFew_AreKept()
        => From(Enumerable.Range(1, 10).Select(i => Option($"o{i}", 1000, i)).ToArray()).Should().HaveCount(InvestmentRecommendations.MaxItems);

    [Test]
    public async Task SnoozedInvestment_IsListedAsSuppressed_AndTheNextOptionAppears()
    {
        const string kind = "upgrade_test";
        var options = Enumerable.Range(1, 7).Select(i => Option($"o{i}", 1000, i)).ToList();
        var provider = new StubProvider(RecommendationFixtures.Kind(kind))
        {
            Body = (ctx, _) => Task.FromResult<IReadOnlyList<Recommendation>>(InvestmentRecommendations.From(options, kind, ctx, NoBazaar))
        };
        var (engine, _, _, _) = RecommendationFixtures.Engine(provider);
        await engine.SetPreference(RecommendationFixtures.Player, RecommendationFixtures.Uuid, kind, "o7", false, Now.AddHours(1));

        var plan = await engine.GetPlan(RecommendationFixtures.Player, default);

        plan.Suppressed.Should().ContainSingle(i => i.ItemId == "o7" && i.Reason == SuppressionReasons.Snoozed);
        plan.Investments.Select(i => i.Id).Should().Equal("o6", "o5", "o4", "o3", "o2", "o1");
    }

    [Test]
    public void Value_CarriesBothPaybacksAndTheCalendarTime()
    {
        var value = From(Option("a", cost: 1000, gain: 100, perWeek: 5))[0].Value!;

        value.PaybackHours.Should().Be(10);
        value.PaybackHoursFull.Should().Be(10);
        value.PaybackDays.Should().Be(14);
        value.UpfrontCost.Should().Be(1000);
        value.ResaleValue.Should().BeNull("resale math lives in SkyApi");
        value.CoinsPerHour.Should().Be(100);
    }

    [Test]
    public void UnpricedFeesWithoutAPurchase_AreNotFree()
    {
        var item = From(Option("reforge", cost: null, gain: 100)).Single();
        item.Value!.UpfrontCost.Should().BeNull();
        item.Summary.Should().Contain("Cost unknown.");
    }

    [Test]
    public void AFreeUpgrade_SaysSo()
        => InvestmentRecommendations.PaybackText(Option("a", 0, 100), PaybackCalculator.Of(0, null, 100, null))
            .Should().Be("You already have what it needs.");

    [Test]
    public void NoGain_IsNoPayback_NeverZero()
        => From(Option("a", cost: 1000, gain: 0))[0].Value!.PaybackHours.Should().BeNull();

    [Test]
    public void BazaarItems_AreBoughtWithBz_OthersOnTheAuctionHouse()
    {
        var option = Option("a", 1000, 100);
        option.Items = [new RequiredItem { ItemTag = "ENCHANTED_COAL", Name = "Enchanted Coal" }, new RequiredItem { ItemTag = "DRILL", Name = "Drill" }];

        var items = InvestmentRecommendations.From([option], "upgrade_test", Context(Doing(), null), new HashSet<string> { "ENCHANTED_COAL" });

        items[0].Steps.Select(s => s.OnClick).Should().Equal("/bz Enchanted Coal", "/ahs Drill");
        items[0].OnClick.Should().Be("/bz Enchanted Coal");
    }

    [TestCase(500L, false)]
    [TestCase(5000L, true)]
    public void Affordable_ComparesThePurseWithTheCost(long purse, bool affordable)
        => InvestmentRecommendations.Affordable(1000, purse).Should().Be(affordable);

    [Test]
    public void Affordable_IsUnknownWithoutCostOrPurse()
    {
        InvestmentRecommendations.Affordable(null, 1000).Should().BeNull();
        InvestmentRecommendations.Affordable(1000, null).Should().BeNull();
    }
}

public class PlayerRevenueSharesTests
{
    [Test]
    public void Drops_SplitIntoBulkRareAndCosts()
    {
        var estimate = new TaskEstimate
        {
            Drops =
            [
                new TaskDropRate { ItemTag = "COAL", ContributionPerHour = 600 },
                new TaskDropRate { ItemTag = "POOL", ContributionPerHour = 200, Kind = TaskDropRate.RareKind },
                new TaskDropRate { ItemTag = "GEM", ContributionPerHour = 100 },
                new TaskDropRate { ItemTag = "BAIT", ContributionPerHour = -100 }
            ]
        };

        var shares = PlayerRevenueShares.From(estimate, ["GEM"]);

        shares.Bulk.Should().BeApproximately(600 / 800.0, 1e-9);
        shares.Rare.Should().BeApproximately(300 / 800.0, 1e-9);
        shares.Throughput.Should().BeApproximately(-100 / 800.0, 1e-9);
        shares.Itemized.Should().BeTrue();
    }

    [Test]
    public void FixedDropTags_AreNotScaledWithTheBulk()
    {
        var estimate = new TaskEstimate
        {
            Drops =
            [
                new TaskDropRate { ItemTag = "ORE", ContributionPerHour = 300 },
                new TaskDropRate { ItemTag = "MOB_LOOT", ContributionPerHour = 700 }
            ]
        };

        var shares = PlayerRevenueShares.From(estimate, null, ["MOB_LOOT"]);

        shares.Bulk.Should().BeApproximately(0.3, 1e-9);
        shares.Fixed.Should().BeApproximately(0.7, 1e-9);
    }

    [Test]
    public void NoDrops_AssumeEverythingScalesWithTheBulk()
        => PlayerRevenueShares.From(new TaskEstimate(), null).Should().Be(RevenueShares.Unknown);
}

public class UpgradeTargetsTests
{
    [Test]
    public async Task TheCurrentAndTheBestActiveTask_WithAPositiveEstimate_AreTargets()
    {
        var tasks = TaskSource(Estimate(), Estimate(task: "Gold Mining"), Estimate(task: "Wheat Farming"));
        tasks.All =
        [
            new TaskResult { Name = "Wheat Farming", ProfitPerHour = 100, Type = TaskType.Active },
            new TaskResult { Name = "Gold Mining", ProfitPerHour = 500, Type = TaskType.Active },
            new TaskResult { Name = "Minions", ProfitPerHour = 900, Type = TaskType.Passive }
        ];

        var targets = await UpgradeTargets.Of(Context(Doing(), tasks));

        targets.Select(t => (t.TaskName, t.IsCurrent)).Should().Equal((CoalMining, true), ("Gold Mining", false));
    }

    [Test]
    public async Task AnOldCurrentTask_IsNoTarget()
    {
        var state = Doing();
        state.ExtractedInfo.CurrentTaskSince = Now - UpgradeTargets.CurrentWindow - TimeSpan.FromHours(1);

        (await UpgradeTargets.Of(Context(state, TaskSource(Estimate())))).Should().BeEmpty();
    }

    [Test]
    public async Task WithoutTheTaskSource_ThereAreNoTargets()
        => (await UpgradeTargets.Of(Context(Doing(), null))).Should().BeEmpty();
}

public class InvestmentSectionTests
{
    private static Recommendation Investment(string kind, string suffix, double? paybackHours, double gain) => new()
    {
        Kind = kind, Id = $"{kind}:{suffix}", Type = RecommendationTypes.Investment, Title = suffix,
        Value = new ValueEstimate { CoinsPerHour = gain, PaybackHours = paybackHours }
    };

    [Test]
    public async Task Investments_OfAllSources_AreOrderedByPayback_AndCachedWithThePlan()
    {
        var stats = new StubProvider(RecommendationFixtures.Kind("upgrade_stat", needsTaskList: true))
            .Returning(Investment("upgrade_stat", "slow", 50, 1000), Investment("upgrade_stat", "unknown", null, 9000));
        var modifiers = new StubProvider(RecommendationFixtures.Kind("upgrade_modifier", needsTaskList: true))
            .Returning(Investment("upgrade_modifier", "fast", 5, 100), Investment("upgrade_modifier", "fast2", 5, 200));
        var (engine, _, _, _) = RecommendationFixtures.Engine(stats, modifiers);

        var plan = await engine.GetPlan(RecommendationFixtures.Player, default);
        var again = await engine.GetPlan(RecommendationFixtures.Player, default);

        plan.Investments.Select(i => i.Id).Should().Equal(
            "upgrade_modifier:fast2", "upgrade_modifier:fast", "upgrade_stat:slow", "upgrade_stat:unknown");
        plan.Checklist.Should().BeEmpty("investments have their own section");
        again.Investments.Select(i => i.Id).Should().Equal(plan.Investments.Select(i => i.Id));
        (stats.Runs, modifiers.Runs).Should().Be((1, 1), "the second read is served from the cached plan");
    }

    [Test]
    public void SortInvestments_FreeWithGain_SortsAsPaybackZero_UnknownCostStaysLast()
    {
        var free = Investment("upgrade_stat", "greenhouse", null, 67);
        free.Value!.UpfrontCost = 0;
        var unknown = Investment("upgrade_stat", "unknown", null, 9000);
        var slow = Investment("upgrade_stat", "slow", 50, 1000);

        var sorted = RecommendationPlanBuilder.SortInvestments([unknown, slow, free]);

        sorted.Select(i => i.Id).Should().Equal("upgrade_stat:greenhouse", "upgrade_stat:slow", "upgrade_stat:unknown");
        free.Value.PaybackHours.Should().BeNull();
    }

    [Test]
    public void SortInvestments_ComparesCalendarTime_NotActiveHoursAgainstWallHours()
    {
        var upgrade = Investment("upgrade_stat", "upgrade", 50, 1000);
        upgrade.Value!.RateBasis = "active_hour";
        upgrade.Value.PaybackDays = 70;
        var minions = Investment("minion_setup", "minions", 60, 1000);
        minions.Value!.RateBasis = "wall_hour";
        var noWeeklyHours = Investment("upgrade_stat", "untracked", 1, 1000);
        noWeeklyHours.Value!.RateBasis = "active_hour";

        var sorted = RecommendationPlanBuilder.SortInvestments([noWeeklyHours, upgrade, minions]);

        sorted.Select(i => i.Id).Should().Equal("minion_setup:minions", "upgrade_stat:upgrade", "upgrade_stat:untracked");
    }

    [Test]
    public async Task AFailingInvestmentSource_DoesNotHideTheOther()
    {
        var stats = new StubProvider(RecommendationFixtures.Kind("upgrade_stat", needsTaskList: true))
        {
            Body = (_, _) => throw new InvalidOperationException("model broke")
        };
        var modifiers = new StubProvider(RecommendationFixtures.Kind("upgrade_modifier", needsTaskList: true))
            .Returning(Investment("upgrade_modifier", "fast", 5, 100));
        var (engine, _, _, _) = RecommendationFixtures.Engine(stats, modifiers);

        var plan = await engine.GetPlan(RecommendationFixtures.Player, default);

        plan.Investments.Select(i => i.Id).Should().Equal("upgrade_modifier:fast");
        plan.ProviderStatus.Single(s => s.Kinds.Contains("upgrade_stat")).State.Should().NotBe(ProviderStates.Ok);
    }
}
