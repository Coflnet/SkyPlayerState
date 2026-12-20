#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Api.Client.Model;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Moq;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class MinionPlaceProviderTests
{
    private static readonly Guid Profile = Guid.NewGuid();

    private static Task<IReadOnlyList<Recommendation>> Evaluate(int placed, int max, TimeSpan? age = null, Guid? profile = null,
        IMinionPlacementRanking ranking = null, RecommendationPreferences prefs = null)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.MinionCounts[profile ?? Profile] = new Models.MinionCountReading { Placed = placed, Max = max, SeenAt = Now - (age ?? TimeSpan.FromMinutes(5)) };
        return new MinionPlaceProvider(ranking ?? Mock.Of<IMinionPlacementRanking>()).Evaluate(Context(state, prefs: prefs), default);
    }

    [Test]
    public async Task TwoFreeSlots_EmitsTheHousekeepingItem()
    {
        var item = (await Evaluate(24, 26)).Should().ContainSingle().Subject;

        item.Kind.Should().Be("minion_place");
        item.Id.Should().Be("minion_place:free_slots");
        item.Type.Should().Be(RecommendationTypes.Housekeeping);
        item.Title.Should().Be("2 free minion slots");
        item.OnClick.Should().Be("/cofl minion");
        item.Value.Should().BeNull();
        item.Steps.Single().Text.Should().Be("Place a minion on your island");
    }

    [Test]
    public async Task PlanRead_RechecksMinionCostWithoutRebuildingThePlan()
    {
        var ranking = new Mock<IMinionPlacementRanking>(MockBehavior.Strict);
        ranking.Setup(r => r.Best(10_000_000, Now)).ReturnsAsync((Minion("Slime Minion", 24_000, 6_000_000), false));
        ranking.Setup(r => r.Best(4_000_000, Now)).ReturnsAsync((null, false));
        var tasks = new StubProvider(Kind("task", needsTaskList: true));
        var (engine, _, _, _) = Engine(new MinionPlaceProvider(ranking.Object), tasks);
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.MinionCounts[Profile] = new Models.MinionCountReading { Placed = 24, Max = 26, SeenAt = Now };
        state.ExtractedInfo.Purse = 20_000_000;

        var cached = await engine.GetPlan(Player, state, default);
        cached.Checklist.Single().Summary.Should().Contain("Slime Minion");

        state.ExtractedInfo.Purse = 8_000_000;
        var current = await engine.GetPlanWithin(Player, state, TimeSpan.Zero, default);
        var hint = current.Checklist.Should().ContainSingle().Subject;
        hint.Summary.Should().Be("24 of 26 minion slots are in use.");
        hint.Steps.Single().Text.Should().Be("Place a minion on your island");
        hint.OnClick.Should().Be(MinionPlaceProvider.MinionCommand);
        cached.Checklist.Single().Summary.Should().Contain("Slime Minion");
        tasks.Runs.Should().Be(1);
        ranking.Verify(r => r.Best(4_000_000, Now), Times.Once);

        var stored = System.Text.Json.JsonSerializer.Deserialize<Recommendation>(
            System.Text.Json.JsonSerializer.Serialize(cached.Checklist.Single()));
        var fallback = engine.WithCurrentOrders(new RecommendationPlan { Checklist = [stored] }, Context(state));
        fallback.Checklist.Single().Summary.Should().Be(hint.Summary);
        fallback.Checklist.Single().Steps.Single().Text.Should().Be(hint.Steps.Single().Text);

        state.ExtractedInfo.Purse = 20_000_000;
        state.ExtractedInfo.MinionCounts[Profile].Placed = 25;
        (await engine.GetPlanWithin(Player, state, TimeSpan.Zero, default)).Checklist.Single().Title.Should().Be("1 free minion slot");
        state.ExtractedInfo.MinionCounts[Profile].Placed = 26;
        (await engine.GetPlanWithin(Player, state, TimeSpan.Zero, default)).Checklist.Should().BeEmpty();
        tasks.Runs.Should().Be(1);
    }

    [Test]
    public async Task CachedPlanPicksUpNewSlotsAndWarmRankings()
    {
        var ranking = new Mock<IMinionPlacementRanking>(MockBehavior.Strict);
        ranking.SetupSequence(r => r.Best(5_000_000, Now)).ReturnsAsync((null, true))
            .ReturnsAsync((Minion("Slime Minion", 24_000, 100_000), false));
        var tasks = new StubProvider(Kind("task", needsTaskList: true));
        var (engine, _, _, _) = Engine(new MinionPlaceProvider(ranking.Object), tasks);
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.MinionCounts[Profile] = new Models.MinionCountReading { Placed = 26, Max = 26, SeenAt = Now };
        (await engine.GetPlan(Player, state, default)).Checklist.Should().BeEmpty();
        state.ExtractedInfo.MinionCounts[Profile].Placed--;
        var warming = await engine.GetPlanWithin(Player, state, TimeSpan.Zero, default, reportRefresh: true);
        warming.Checklist.Single().Title.Should().Be("1 free minion slot");
        warming.ProviderStatus.Should().ContainSingle(s => s.State == ProviderStates.Pending);
        var ready = await engine.GetPlanWithin(Player, state, TimeSpan.Zero, default, reportRefresh: true);
        ready.Checklist.Single().Summary.Should().Contain("Slime Minion");
        ready.ProviderStatus.Should().NotContain(s => s.State == ProviderStates.Pending);
        tasks.Runs.Should().Be(1);
    }

    [TestCase(0)]
    [TestCase(2_000_000)]
    public async Task EmptyOrPreSwitchPurse_LeavesTheSlotReminderWithoutLoadingRankings(long coins)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.MinionCounts[Profile] = new Models.MinionCountReading { Placed = 24, Max = 26, SeenAt = Now };
        state.ExtractedInfo.Purse = coins;
        state.DataReceivedAt[ReceivedAtGuard.Purse] = Now;
        if (coins > 0)
            state.DataReceivedAt[ReceivedAtGuard.ProfileSwitch] = Now.AddSeconds(1);
        var ranking = new Mock<IMinionPlacementRanking>(MockBehavior.Strict);

        var item = (await new MinionPlaceProvider(ranking.Object).Evaluate(Context(state), default)).Should().ContainSingle().Subject;

        item.Steps.Single().Text.Should().Be("Place a minion on your island");
    }

    [Test]
    public async Task RankedPick_ShowsEstimatedProfitAndPreservesTheClick()
    {
        var ranking = new Mock<IMinionPlacementRanking>(MockBehavior.Strict);
        ranking.Setup(r => r.Best(5_000_000, Now)).ReturnsAsync((Minion("Slime Minion", 24_000, 100_000, unpriced: ["1x Wooden Sword"]), false));

        var item = (await Evaluate(24, 26, ranking: ranking.Object)).Should().ContainSingle().Subject;

        item.Title.Should().Be("2 free minion slots");
        item.Summary.Should().Contain("Slime Minion tier 7").And.Contain("coins/h").And.Contain("every 12 h")
            .And.Contain("at least").And.Contain("some ingredients are unpriced");
        item.OnClick.Should().Be("/cofl minion");
        item.Steps.Single().Text.Should().Be("Place a Slime Minion tier 7 on your island");
    }

    [TestCase(1_043_210, 1_000_000)]
    [TestCase(12_999_999, 12_000_000)]
    [TestCase(95, 95)]
    public void RankingRequestsReachableTiersNearTheActualBudget(long budget, long expected)
        => ApiMinionPlacementRanking.BudgetBucket(budget).Should().Be(expected);

    [Test]
    public void Ranking_SkipsOverBudgetAndUnreachableOptions_AndRejectsOldPrices()
    {
        var expected = Minion("Slime Minion", 24_000, 100_000);
        var response = new MinionRankingResponse([
            Minion("Snow Minion", 60_000, 0, unpriced: ["Red Gift"]),
            Minion("Redstone Minion", 50_000, 300_000),
            Minion("Revenant Minion", 40_000, 100_000),
            Minion("Wheat Minion", 30_000, 100_000, missing: ["75 pelts"]),
            expected,
            Minion("Coal Minion", 10_000, 50_000)
        ], Now);

        ApiMinionPlacementRanking.Select(response, 100_000, Now).Should().BeSameAs(expected);
        ApiMinionPlacementRanking.Select(response, 40_000, Now).Should().BeNull();
        ApiMinionPlacementRanking.Select(response, 100_000, Now + MinionSetupCache.MaxAge).Should().BeNull();
    }

    private static MinionRanking Minion(string name, double coinsPerDay, double cost, List<string> missing = null, List<string> unpriced = null)
        => new(name, 7, coinsPerDay, 0, cost, null, 30, 12, false, false, missing ?? [], unpriced ?? [], []);

    [Test]
    public async Task AllSlotsUsed_EmitsNothing() => (await Evaluate(26, 26, ranking: new Mock<IMinionPlacementRanking>(MockBehavior.Strict).Object)).Should().BeEmpty();

    [Test]
    public async Task StaleReading_EmitsNothing() => (await Evaluate(24, 26, TimeSpan.FromDays(8))).Should().BeEmpty();

    [Test]
    public async Task ReadingOfAnotherProfile_EmitsNothing() => (await Evaluate(24, 26, profile: Guid.NewGuid())).Should().BeEmpty();

    [Test]
    public async Task DisabledKind_EmitsNothingWithoutLoadingPrices()
    {
        var ranking = new Mock<IMinionPlacementRanking>(MockBehavior.Strict);
        var prefs = new RecommendationPreferences { Entries = [new() { Kind = MinionPlaceProvider.Kind, Disabled = true }] };

        (await Evaluate(24, 26, ranking: ranking.Object, prefs: prefs)).Should().BeEmpty();
    }

    [Test]
    public async Task NoReading_EmitsNothing()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;

        (await new MinionPlaceProvider(new Mock<IMinionPlacementRanking>(MockBehavior.Strict).Object).Evaluate(Context(state), default)).Should().BeEmpty();
    }
}
