#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Moq;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class MinionSetupProviderTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private CountingMinionStore store;
    private CountingEvaluator evaluator;
    private ManualTimeProvider clock;
    private MinionSetupCache setupCache;
    private MinionSetupProvider provider;
    private DateTime seenAt;

    [SetUp]
    public void Setup()
    {
        store = new();
        evaluator = new();
        clock = new(Now);
        setupCache = new MinionSetupCache(evaluator, clock);
        provider = new MinionSetupProvider(new PlacedMinionCache(store, clock), setupCache);
        seenAt = Now - TimeSpan.FromMinutes(1);
    }

    private PlacedMinion Minion(int x, int tier = 5, string tag = "COAL", DateTime? seen = null) => new()
    {
        GeneratorTag = tag + "_GENERATOR_" + tier, Type = tag, Tier = tier, Position = new MinionPosition(x, 70, 0), SeenAt = seen ?? seenAt,
        Fuel = "COAL", Upgrades = ["MINION_EXPANDER"]
    };

    private void Rows(params PlacedMinion[] minions) => store.Rows[Profile] = minions.ToList();

    private static string Id(int x) => $"{x},70,0";

    private static MinionSetupChange Change(string kind, string tag, double cost, double delta, string replaces = null, bool recurring = false)
        => new(kind, tag, tag.Replace('_', ' '), replaces, cost, delta, recurring ? null : cost / delta, recurring);

    private static MinionSetupEstimate Estimate(int x, params MinionSetupChange[] changes)
        => new(Id(x), true, 1000, changes, []);

    private void Answer(params MinionSetupEstimate[] estimates)
    {
        foreach (var estimate in estimates)
            evaluator.Answers[estimate.Id] = estimate;
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task PlanReportsPendingSetupAdviceUntilTheEstimateArrives(bool cachedPlan)
    {
        var tasksReady = new TaskCompletionSource<IReadOnlyList<Recommendation>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = new StubProvider(Kind("task", needsTaskList: true)) { Body = (_, _) => tasksReady.Task };
        var (engine, contexts, _, _) = Engine(provider, task);
        var info = contexts.States[Player].ExtractedInfo;
        info.CurrentProfileId = Profile;
        info.MinionsSeenAt[Profile] = seenAt;
        Rows(Minion(1));
        evaluator.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Answer(Estimate(1, Change("tier", "COAL_GENERATOR_6", 100, 2000)));
        if (cachedPlan)
        {
            tasksReady.SetResult([]);
            await engine.GetPlan(Player, default);
        }

        try
        {
            var pending = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default, reportRefresh: true);
            pending.Investments.Should().BeEmpty();
            pending.ProviderStatus.Single(s => s.Kinds.Contains(MinionSetupProvider.Kind)).State.Should().Be(ProviderStates.Pending);
            var chat = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default);
            chat.ProviderStatus.Single(s => s.Kinds.Contains(MinionSetupProvider.Kind)).State.Should().Be(ProviderStates.Ok);
        }
        finally
        {
            var refresh = setupCache.Refreshing(Profile);
            evaluator.Gate.SetResult();
            tasksReady.TrySetResult([]);
            if (refresh != null)
                await refresh;
        }

        var ready = await engine.GetPlanWithin(Player, null, TimeSpan.FromSeconds(2), default, reportRefresh: true);
        ready.Investments.Should().ContainSingle(i => i.Kind == MinionSetupProvider.Kind);
        ready.ProviderStatus.Single(s => s.Kinds.Contains(MinionSetupProvider.Kind)).State.Should().Be(ProviderStates.Ok);
        task.Runs.Should().Be(1);
    }

    [Test]
    public async Task FailedRefreshRetainsOnlyAdviceFromTheSameObservation()
    {
        Rows(Minion(1));
        Answer(Estimate(1, Change("tier", "COAL_GENERATOR_6", 100, 2000)));
        await Evaluate();
        var rows = new Mock<IPlacedMinionCache>();
        rows.Setup(r => r.Get(Profile, seenAt)).ReturnsAsync(new CachedMinions([Minion(1)]));
        var (engine, contexts, _, _) = Engine(new MinionSetupProvider(rows.Object, setupCache));
        var info = contexts.States[Player].ExtractedInfo;
        info.CurrentProfileId = Profile;
        info.MinionsSeenAt[Profile] = seenAt;
        (await engine.GetPlan(Player, default)).Investments.Should().ContainSingle();
        rows.Setup(r => r.Get(Profile, It.IsAny<DateTime>())).ThrowsAsync(new InvalidOperationException());
        var failed = await engine.GetPlan(Player, default);
        failed.Investments.Should().ContainSingle();
        failed.ProviderStatus.Single(s => s.Kinds.Contains(MinionSetupProvider.Kind)).State.Should().Be(ProviderStates.Failed);
        info.MinionsSeenAt[Profile] = Now;
        (await engine.GetPlan(Player, default)).Investments.Should().BeEmpty();
    }

    private RecommendationContext Ctx(RecommendationPreferences prefs = null, DateTime? stamp = null, bool seen = true)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        if (seen)
            state.ExtractedInfo.MinionsSeenAt[Profile] = stamp ?? seenAt;
        return Context(state, null, prefs);
    }

    /// <summary>The first evaluation starts the refresh and answers without advice; the second one sees its result.</summary>
    private async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx = null)
    {
        ctx ??= Ctx();
        var first = await provider.Evaluate(ctx, default);
        if (setupCache.Refreshing(Profile) is { } refresh)
            await refresh;
        return first.Count > 0 ? first : await provider.Evaluate(ctx, default);
    }

    private static RecommendationPreferences Prefs(params RecommendationPreference[] entries) => new() { Entries = entries.ToList() };

    [Test]
    public async Task TierPurchaseUsesThePlacedMinionsUpgradeButton()
    {
        Rows(Minion(1));
        Answer(Estimate(1, Change("tier", "COAL_GENERATOR_6", 1000, 800) with { Name = "tier 6" }));
        var advice = (await Evaluate()).Single();
        advice.Title.Should().StartWith("Upgrade ").And.EndWith("to tier 6");
        advice.Steps.Last().Text.Should().Contain("Quick-Upgrade Minion");
    }

    [TestCase("SUNFLOWER", "SkyMart")]
    [TestCase("COPPER", "Bulvar")]
    public async Task ShopTierStepsNameTheVendor(string type, string vendor)
    {
        Rows(Minion(1, 11, type));
        Answer(Estimate(1, Change("tier", $"{type}_GENERATOR_12", 2000000, 10000) with { Name = "tier 12" }));
        (await Evaluate()).Single().Steps.Last().Text.Should().Contain(vendor);
    }

    // gating and calls

    [Test]
    public async Task HiddenKind_ReadsNothingAndCallsNothing()
    {
        Rows(Minion(1));
        var disabled = Prefs(new RecommendationPreference { Kind = "minion_setup", ItemId = "", Disabled = true });
        var snoozed = Prefs(new RecommendationPreference { Kind = "minion_setup", ItemId = "", SnoozedUntil = Now.AddHours(1) });

        (await Evaluate(Ctx(disabled))).Should().BeEmpty();
        (await Evaluate(Ctx(snoozed))).Should().BeEmpty();

        store.Reads.Should().Be(0);
        evaluator.Calls.Should().Be(0);
    }

    [Test]
    public async Task WithoutARecentMinionMenu_NothingIsReadOrCalled()
    {
        Rows(Minion(1));

        (await Evaluate(Ctx(seen: false))).Should().BeEmpty();
        (await Evaluate(Ctx(stamp: Now - MinionRowFilter.RowMaxAge - TimeSpan.FromHours(1)))).Should().BeEmpty();

        store.Reads.Should().Be(0);
        evaluator.Calls.Should().Be(0);
    }

    [Test]
    public async Task ARepeatedEvaluation_CallsTheEvaluationOnce()
    {
        Rows(Minion(1));
        Answer(Estimate(1, Change("upgrade", "COMPACTOR", 1000, 2000)));

        for (var i = 0; i < 50; i++)
            await Evaluate();

        evaluator.Calls.Should().Be(1);
    }

    [Test]
    public async Task TheQueryCarriesTheSetupOfEveryUsableMinion_AndSkipsForgottenOnes()
    {
        Rows(Minion(1), Minion(2), Minion(3, seen: Now - TimeSpan.FromDays(9)));
        var forget = Prefs(new RecommendationPreference { Kind = "minion_collect", ItemId = MinionRowFilter.ForgetId(new MinionPosition(2, 70, 0)), Disabled = true });
        IReadOnlyList<MinionSetupQuery> sent = null;
        var spy = new SpyEvaluator(q => sent = q);
        setupCache = new MinionSetupCache(spy, clock);
        provider = new MinionSetupProvider(new PlacedMinionCache(store, clock), setupCache);

        await Evaluate(Ctx(forget));

        sent.Should().ContainSingle();
        sent[0].Should().BeEquivalentTo(new MinionSetupQuery(Id(1), "COAL_GENERATOR_5", 5, "COAL", ["MINION_EXPANDER"], null));
    }

    private sealed class SpyEvaluator(Action<IReadOnlyList<MinionSetupQuery>> spy) : IMinionSetupEvaluator
    {
        public Task<IReadOnlyList<MinionSetupEstimate>> Evaluate(IReadOnlyList<MinionSetupQuery> setups, double awayHours, System.Threading.CancellationToken ct)
        {
            spy(setups);
            return Task.FromResult<IReadOnlyList<MinionSetupEstimate>>([]);
        }
    }

    [Test]
    public async Task NotWired_YieldsNothing()
    {
        Rows(Minion(1));
        evaluator.Unavailable = true;

        (await Evaluate()).Should().BeEmpty();
    }

    // advice

    [Test]
    public async Task TheSameChangeOnSeveralMinions_IsOneInvestmentWithSummedCostAndGain()
    {
        Rows(Minion(1), Minion(2), Minion(3));
        Answer(Estimate(1, Change("upgrade", "COMPACTOR", 1000, 2000)), Estimate(2, Change("upgrade", "COMPACTOR", 1000, 1000)),
            Estimate(3, Change("upgrade", "COMPACTOR", 1000, 3000)));

        var ctx = Ctx();
        ctx.State.ExtractedInfo.Purse = 2500;
        var item = (await Evaluate(ctx)).Should().ContainSingle().Subject;

        item.Affordable.Should().BeFalse("the purse must cover all three upgrades");
        item.Kind.Should().Be("minion_setup");
        item.Type.Should().Be(RecommendationTypes.Investment);
        item.Id.Should().Be("minion_setup:upgrade:COMPACTOR");
        item.Value.CoinsPerHour.Should().Be(6000);
        item.Value.UpfrontCost.Should().Be(3000);
        item.Value.PaybackHours.Should().Be(0.5);
        item.Title.Should().Contain("3 minions");
        item.Steps.Should().HaveCount(4, "travel plus one step per minion");
        item.OnClick.Should().Be("/is");
    }

    [Test]
    public async Task OnlyTheBestChangeOfAMinion_IsAdvised()
    {
        Rows(Minion(1));
        Answer(Estimate(1, Change("upgrade", "COMPACTOR", 1000, 2000), Change("shipping", "BUDGET_HOPPER", 500, 5000)));

        var items = await Evaluate();

        items.Should().ContainSingle().Which.Id.Should().Be("minion_setup:shipping:BUDGET_HOPPER");
        var prefs = Prefs(new RecommendationPreference { Kind = MinionSetupProvider.Kind, ItemId = items[0].Id, SnoozedUntil = Now.AddHours(1) });
        (await Evaluate(Ctx(prefs))).Select(i => i.Id).Should().Equal(items[0].Id, "minion_setup:upgrade:COMPACTOR");
    }

    [Test]
    public async Task SnoozedUpgrade_LeavesRoomForTheCachedReplacement()
    {
        Rows(Minion(1));
        Answer(new MinionSetupEstimate(Id(1), true, 1000, [Change("upgrade", "COMPACTOR", 1000, 5000)],
            [new MinionReplacementChange("Gold Minion", 5, 4000, 100_000, false, 25)]));
        var prefs = Prefs(new RecommendationPreference { Kind = MinionSetupProvider.Kind, ItemId = "minion_setup:upgrade:COMPACTOR", SnoozedUntil = Now.AddHours(1) });
        (await Evaluate(Ctx(prefs))).Select(i => i.Id).Should().Equal("minion_setup:upgrade:COMPACTOR", "minion_setup:replace:1,70,0");
    }

    [Test]
    public async Task AGainBelowTheThreshold_IsNotAdvised()
    {
        Rows(Minion(1));
        Answer(Estimate(1, Change("upgrade", "COMPACTOR", 10, MinionSetupProvider.MinDeltaCoinsPerHour - 1)));

        (await Evaluate()).Should().BeEmpty();
    }

    [Test]
    public async Task AChangeThatPaysBackTooSlowly_IsNotAdvised()
    {
        Rows(Minion(1));
        var delta = MinionSetupProvider.MinDeltaCoinsPerHour;
        Answer(Estimate(1, Change("upgrade", "COMPACTOR", delta * (MinionSetupProvider.MaxPaybackHours + 1), delta)));

        (await Evaluate()).Should().BeEmpty();
    }

    [Test]
    public async Task ARecurringFuel_HasNoOneOffCostAndNoPaybackNeverZero()
    {
        Rows(Minion(1));
        Answer(Estimate(1, Change("fuel", "HAMSTER_WHEEL", 40_000, 3000, replaces: "COAL", recurring: true)));

        var item = (await Evaluate()).Should().ContainSingle().Subject;

        item.Value.UpfrontCost.Should().Be(0);
        item.Value.PaybackHours.Should().BeNull();
        item.Value.CoinsPerHour.Should().Be(3000);
    }

    [Test]
    public async Task ARecurringFuel_SortsAsAFreeInvestment_NotAsUnknownCost()
    {
        // regression: a null upfront cost made the plan's investment order put a fuel change behind every paid upgrade
        Rows(Minion(1), Minion(2));
        Answer(Estimate(1, Change("fuel", "HAMSTER_WHEEL", 40_000, 3000, replaces: "COAL", recurring: true)),
            Estimate(2, Change("upgrade", "COMPACTOR", 10_000, 1000)));

        var sorted = RecommendationPlanBuilder.SortInvestments(await Evaluate());

        sorted.Select(i => i.Id).Should().Equal("minion_setup:fuel:HAMSTER_WHEEL", "minion_setup:upgrade:COMPACTOR");
    }

    [Test]
    public async Task AReplacement_IsPerMinion_AndAFloorCostIsMarked()
    {
        Rows(Minion(1), Minion(2));
        Answer(new MinionSetupEstimate(Id(1), true, 1000, [], [new MinionReplacementChange("Gold Minion", 5, 4000, 100_000, true, 25)]),
            new MinionSetupEstimate(Id(2), true, 1000, [], [new MinionReplacementChange("Gold Minion", 5, 4000, 100_000, false, 25)]));

        var ctx = Ctx();
        ctx.State.ExtractedInfo.Purse = 100_000;
        var items = await Evaluate(ctx);

        items.Single(i => i.Id.EndsWith("1,70,0")).Affordable.Should().BeNull("unpriced ingredients may increase the cost");
        items.Single(i => i.Id.EndsWith("2,70,0")).Affordable.Should().BeTrue();
        items.Select(i => i.Id).Should().BeEquivalentTo("minion_setup:replace:1,70,0", "minion_setup:replace:2,70,0");
        items.Single(i => i.Id.EndsWith("1,70,0")).Value.Confidence.Should().Be("low");
        items.Single(i => i.Id.EndsWith("1,70,0")).Value.PaybackHours.Should().BeNull();
        items.Single(i => i.Id.EndsWith("1,70,0")).Summary.Should().Contain("at least");
        items.Single(i => i.Id.EndsWith("2,70,0")).Value.Confidence.Should().Be("medium");
    }

    [Test]
    public async Task AReplacementWithNoPricedIngredients_DoesNotDisplaceAPricedTierChange()
    {
        Rows(Minion(1));
        Answer(Estimate(1, Change("tier", "COAL_GENERATOR_6", 1000, 800)) with
        {
            Replacements = [new MinionReplacementChange("Gold Minion", 5, 4000, 0, true, 0)]
        });

        (await Evaluate()).Should().ContainSingle().Which.Id.Should().Be("minion_setup:tier:COAL_GENERATOR_6");
    }

    [Test]
    public async Task UnknownMinions_GetNoAdvice_AndAreNeverZeroed()
    {
        Rows(Minion(1));
        Answer(new MinionSetupEstimate(Id(1), false, null, [], []));

        (await Evaluate()).Should().BeEmpty();
    }

    [Test]
    public async Task ItemsAreRankedByNetGainAndCapped_AndARecurringFuelDoesNotSortFirst()
    {
        var minions = Enumerable.Range(1, 8).Select(x => Minion(x)).ToArray();
        Rows(minions);
        Answer(Enumerable.Range(1, 7).Select(x => Estimate(x, Change("upgrade", "ITEM_" + x, 1000 * x, 1000 + 100 * x))).ToArray());
        Answer(Estimate(8, Change("fuel", "HAMSTER_WHEEL", 40_000, 600, replaces: "COAL", recurring: true)));

        var items = await Evaluate();

        items.Should().HaveCount(MinionSetupProvider.MaxItems);
        items.Select(i => i.Value.CoinsPerHour).Should().BeInDescendingOrder();
        items[0].Id.Should().Be("minion_setup:upgrade:ITEM_7");
        items.Should().NotContain(i => i.Id.Contains("HAMSTER_WHEEL"));

        var prefs = Prefs(new RecommendationPreference { Kind = MinionSetupProvider.Kind, ItemId = items[0].Id, SnoozedUntil = Now.AddDays(1) });
        var withHidden = await Evaluate(Ctx(prefs));
        withHidden.Should().HaveCount(MinionSetupProvider.MaxItems + 1);
        withHidden.Last().Id.Should().Be("minion_setup:upgrade:ITEM_2");
    }

    [Test]
    public async Task OneItemPerKindAndTag_EvenWhenTheReplacedItemsDiffer_AndDifferentItemsNeverShareAnId()
    {
        Rows(Minion(1), Minion(2), Minion(3));
        Answer(Estimate(1, Change("upgrade", "DIAMOND_SPREADING", 1000, 2000, replaces: "MINION_EXPANDER")),
            Estimate(2, Change("upgrade", "DIAMOND_SPREADING", 1000, 2000, replaces: "FLYCATCHER_UPGRADE")),
            Estimate(3, Change("upgrade", "COMPACTOR", 1000, 2000)));

        var items = await Evaluate();

        items.Select(i => i.Id).Should().OnlyHaveUniqueItems().And.BeEquivalentTo("minion_setup:upgrade:DIAMOND_SPREADING", "minion_setup:upgrade:COMPACTOR");
        var spreading = items.Single(i => i.Id.EndsWith("DIAMOND_SPREADING"));
        spreading.Steps.Select(s => s.Text).Should().Contain(t => t.Contains("Minion Expander")).And.Contain(t => t.Contains("Flycatcher Upgrade"));
    }

    [Test]
    public async Task EvaluatingWithoutAnEstimateYet_AnswersWithoutWaitingForTheRemoteCall()
    {
        Rows(Minion(1));
        evaluator.Gate = new TaskCompletionSource();

        var items = await provider.Evaluate(Ctx(), default);

        items.Should().BeEmpty();
        evaluator.Gate.SetResult();
    }

    [Test]
    public async Task TheSetupsSentAreCappedToTheRequestLimit_HighestTiersFirst()
    {
        Rows(Enumerable.Range(0, 70).Select(x => Minion(x, tier: 1 + x % 12)).ToArray());
        IReadOnlyList<MinionSetupQuery> sent = null;
        setupCache = new MinionSetupCache(new SpyEvaluator(q => sent = q), clock);
        provider = new MinionSetupProvider(new PlacedMinionCache(store, clock), setupCache);

        await Evaluate();

        sent.Should().HaveCount(MinionSetupProvider.MaxSetups);
        sent.Count(q => q.Tier == 12).Should().Be(5);
    }
}
