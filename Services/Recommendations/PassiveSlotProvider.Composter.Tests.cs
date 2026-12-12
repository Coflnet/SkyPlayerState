using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tests;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>The composter slot of <see cref="PassiveSlotProvider"/>, fed with readings of <c>ComposterListener</c>.</summary>
public class PassiveSlotProviderComposterTests
{
    private static readonly PassiveSlotProvider Provider = new();

    /// <summary>
    /// 10 composts of organic matter (39,200 at 3,920 each), 51 of fuel, +500% speed (one compost per 100 s), read
    /// <paramref name="ago"/> before <see cref="Now"/>.
    /// </summary>
    private static Composter Reading(TimeSpan ago, int matter = 39_200, int fuel = 100_000, bool upgrades = true) => new()
    {
        SeenAt = Now - ago, UpgradesSeenAt = upgrades ? Now - ago : default,
        MatterStored = matter, MatterCap = 250_000, MatterPerCompost = 3920,
        FuelStored = fuel, FuelCap = 280_000, FuelPerCompost = 1960,
        SpeedPercentIncrease = upgrades ? 500 : 0, CostReductionPercent = 2
    };

    private static async Task<Recommendation> Run(Composter composter, FakeTaskSource tasks = null, Action<StateObject> adjust = null, RecommendationPreferences prefs = null)
    {
        var state = State();
        state.ExtractedInfo.Composter = composter;
        adjust?.Invoke(state);
        var items = await Provider.Evaluate(Context(state, tasks, prefs), default);
        return items.SingleOrDefault(i => i.Kind == PassiveSlotProvider.Composter && i.Id != "composter:collect");
    }

    private static FakeTaskSource Priced(int perHour)
    {
        var tasks = new FakeTaskSource();
        tasks.Results["Composter"] = new TaskResult { Name = "Composter", ProfitPerHour = perHour };
        return tasks;
    }

    [Test]
    public async Task NeverRead_IsAScan()
    {
        var item = await Run(new Composter());

        item.Type.Should().Be(RecommendationTypes.Scan);
        item.DataState.Should().Be(DataStates.Missing);
    }

    [Test]
    public async Task ReadBeforeTheFirstLogin_IsAStaleScan_WithoutAValue()
    {
        var item = await Run(Reading(TimeSpan.FromHours(2)), Priced(50_000), s => s.AuthenticatedSince = Now.AddHours(-1));

        item.Type.Should().Be(RecommendationTypes.Scan);
        item.DataState.Should().Be(DataStates.Stale);
        item.DataSeenAt.Should().Be(Now.AddHours(-2));
        item.Value.Should().BeNull();
    }

    [Test]
    public async Task Running_IsDueWhenItRunsDry_WithTheValueOfTheTask()
    {
        // matter pays for 10 composts of 100 s from 10 minutes ago: dry in 400 s
        var item = await Run(Reading(TimeSpan.FromMinutes(10)), Priced(50_000));

        item.Id.Should().Be("composter:running");
        item.DueAt.Should().Be(Now.AddSeconds(400));
        item.IsDue(Now).Should().BeFalse();
        item.DataState.Should().Be(DataStates.Fresh);
        item.DataSeenAt.Should().Be(Now.AddMinutes(-10));
        item.Value.CoinsPerHour.Should().Be(50_000);
        item.Value.RunsAloneMinutes.Should().BeApproximately(105, 0.01, "full: min(250,000 / 3,920, 280,000 / 1,960) = 63 composts of 100 s");
    }

    [Test]
    public async Task RunDryTime_FollowsTheSpeedUpgrade()
    {
        var slow = Reading(TimeSpan.Zero);
        slow.SpeedPercentIncrease = 0; // 600 s per compost

        var item = await Run(slow);

        item.DueAt.Should().Be(Now.AddSeconds(10 * 600));
    }

    [Test]
    public async Task RunningOutOfOnlyOneThing_NeedsOnlyThat()
    {
        var item = await Run(Reading(TimeSpan.FromMinutes(30), matter: 200_000, fuel: 1_000));

        item.Id.Should().Be("composter:fill");
        item.IsDue(Now).Should().BeTrue();
        item.Steps.Select(s => s.Text).Should().Contain(t => t.StartsWith("Add fuel")).And.NotContain(t => t.StartsWith("Add organic matter"));
        item.Summary.Should().Contain("Out of fuel");
    }

    [Test]
    public async Task RanDry_IsDueSinceItRanOut_WithTravelAndFillSteps()
    {
        var item = await Run(Reading(TimeSpan.FromMinutes(30), matter: 39_200));

        item.Id.Should().Be("composter:fill");
        item.DueAt.Should().Be(Now.AddMinutes(-30).AddSeconds(1000));
        item.Steps.Select(s => s.Text).Should().Equal("Warp to the Garden", "Open the Composter", "Add organic matter (up to 250k)");
        item.OnClick.Should().Be("/warp garden");
        item.Steps[0].Status.Should().Be(GuideStepStatus.Todo);
    }

    [Test]
    public async Task EmptyComposter_NeverReadUpgrades_IsStillDue()
    {
        var item = await Run(Reading(TimeSpan.FromMinutes(1), matter: 925, fuel: 154_600, upgrades: false));

        item.Id.Should().Be("composter:fill");
        item.DueAt.Should().Be(Now.AddMinutes(-1), "nothing is left, no speed needed");
        item.Steps.Select(s => s.Text).Should().Contain(t => t.StartsWith("Add organic matter")).And.NotContain(t => t.StartsWith("Add fuel"));
    }

    [Test]
    public async Task FilledButUpgradesNeverRead_AsksForTheUpgradesMenu_WithoutGuessingATime()
    {
        var item = await Run(Reading(TimeSpan.FromMinutes(1), upgrades: false), Priced(50_000));

        item.Type.Should().Be(RecommendationTypes.Scan);
        item.DueAt.Should().BeNull();
        item.Value.Should().BeNull();
        item.Steps.Last().Text.Should().Be("Open Composter Upgrades");
    }

    [Test]
    public async Task ReadTimeAheadOfTheClock_OfAnEmptyComposter_IsDueNow_NotRunning()
    {
        var item = await Run(Reading(TimeSpan.FromMinutes(-5), matter: 0));

        item.Id.Should().Be("composter:fill");
        item.DueAt.Should().BeOnOrBefore(Now);
        item.Summary.Should().NotContain("Paid for");
    }

    [Test]
    public async Task UpgradesScan_StateFollowsTheUpgradesReading()
    {
        var never = await Run(Reading(TimeSpan.FromMinutes(1), upgrades: false));
        var composter = Reading(TimeSpan.FromMinutes(1));
        composter.UpgradesSeenAt = Now.AddHours(-3);
        var old = await Run(composter, adjust: s => s.AuthenticatedSince = Now.AddHours(-2));

        never.DataState.Should().Be(DataStates.Missing);
        never.DataSeenAt.Should().BeNull();
        (old.Type, old.DataState, old.DataSeenAt).Should().Be((RecommendationTypes.Scan, DataStates.Stale, (DateTime?)Now.AddHours(-3)));
    }

    [Test]
    public async Task OtherResourceRunningLow_GetsAFillStepToo()
    {
        // fuel is out, organic matter pays for 10 composts of 250k cap (15% < 25%)
        var low = await Run(Reading(TimeSpan.FromMinutes(30), matter: 39_200, fuel: 1_000));
        // matter pays for 51 composts and is above a quarter of its cap
        var fine = await Run(Reading(TimeSpan.FromMinutes(30), matter: 200_000, fuel: 1_000));
        // a few composts of margin only
        var close = await Run(Reading(TimeSpan.FromMinutes(30), matter: 3920 * 2 + 1, fuel: 1_000));

        low.Steps.Select(s => s.Text).Should().Contain(t => t.StartsWith("Add fuel")).And.Contain(t => t.StartsWith("Add organic matter"));
        fine.Steps.Select(s => s.Text).Should().NotContain(t => t.StartsWith("Add organic matter"));
        close.Steps.Select(s => s.Text).Should().Contain(t => t.StartsWith("Add organic matter"));
    }

    [Test]
    public void TopUpShare_IsJudgedOnWhatIsLeftWhenTheComposterRunsDry()
    {
        // fuel pays for 40 composts (28% of its cap) and matter for 30: after those 30, 19,600 fuel (7%) is left
        var composter = Reading(TimeSpan.FromMinutes(1), matter: 3920 * 30, fuel: 1960 * 40);

        var outlook = ComposterOutlook.Of(composter, upgradesKnown: true);

        outlook.FillsMatter(composter).Should().BeTrue();
        outlook.FillsFuel(composter).Should().BeTrue();
    }

    [Test]
    public async Task SpeedLineMissing_StaysAScan_ThroughTheParser()
    {
        var composter = Reading(TimeSpan.FromMinutes(1), upgrades: false);
        var items = ComposterParserTests_Sample();
        items[20] = null;
        Coflnet.Sky.PlayerState.Services.ComposterParser.ApplyUpgrades(composter, items, Now);

        var item = await Run(composter);

        item.Type.Should().Be(RecommendationTypes.Scan);
        item.DueAt.Should().BeNull();
    }

    private static List<Item> ComposterParserTests_Sample() => Coflnet.Sky.PlayerState.Services.ComposterParserTests.Sample("composterUpgrades", 0);

    [Test]
    public async Task WaitingCompost_IsMentionedInTheFillSummary()
    {
        var composter = Reading(TimeSpan.FromMinutes(30));
        composter.LastCompostToClaim = 73;

        var item = await Run(composter);

        item.Summary.Should().Contain("73 compost was waiting");
    }

    private static async Task<IReadOnlyList<Recommendation>> RunAll(Composter composter, Dictionary<string, long> prices = null, Action<StateObject> adjust = null)
    {
        var state = State();
        state.ExtractedInfo.Composter = composter;
        adjust?.Invoke(state);
        var ctx = Context(state);
        if (prices != null)
            foreach (var price in prices)
                ctx.Prices[price.Key] = price.Value;
        return await Provider.Evaluate(ctx, default);
    }

    [Test]
    public async Task WaitingCompost_IsACollectItem_ValuedByTheBazaarPrice()
    {
        var composter = Reading(TimeSpan.FromMinutes(30));
        composter.LastCompostToClaim = 73;

        var items = await RunAll(composter, new() { ["COMPOST"] = 2_000 });

        var collect = items.Single(i => i.Id == "composter:collect");
        collect.Type.Should().Be(RecommendationTypes.Collect);
        collect.Title.Should().Be("Collect 73 compost from your Composter");
        collect.Value.OneOffProfit.Should().Be(146_000);
        collect.Steps.Select(s => s.Text).Should().Contain("Click Collect Compost for the 73 compost");
        collect.DataSeenAt.Should().Be(composter.SeenAt);
        items.Should().Contain(i => i.Id != "composter:collect", "the fill or running item stays");
    }

    [Test]
    public async Task WaitingCompost_AfterLeavingTheComposterMenu_IsNotACollectItem()
    {
        var composter = Reading(TimeSpan.FromMinutes(30));
        composter.LastCompostToClaim = 73;

        var items = await RunAll(composter, adjust: s => s.RecentViews.Enqueue(new ChestView { Name = "Composter", OpenedAt = composter.SeenAt }));
        items.Should().Contain(i => i.Id == "composter:collect", "still in the menu: nothing newer was opened");

        items = await RunAll(composter, adjust: s =>
        {
            s.RecentViews.Enqueue(new ChestView { Name = "Composter", OpenedAt = composter.SeenAt });
            s.RecentViews.Enqueue(new ChestView { Name = "SkyBlock Menu", OpenedAt = composter.SeenAt.AddMinutes(1) });
        });
        items.Should().NotContain(i => i.Id == "composter:collect", "the player left the menu, the click on Collect may have happened");
        items.Should().Contain(i => i.Kind == PassiveSlotProvider.Composter, "the fill or running item stays");
    }

    [Test]
    public async Task WaitingCompost_WithoutAPrice_HasNoValue()
    {
        var composter = Reading(TimeSpan.FromMinutes(30));
        composter.LastCompostToClaim = 5;

        var collect = (await RunAll(composter)).Single(i => i.Id == "composter:collect");

        collect.Value.Should().BeNull("an unknown price is not 0 coins");
    }

    [Test]
    public async Task NoWaitingCompost_HasNoCollectItem()
        => (await RunAll(Reading(TimeSpan.FromMinutes(30)))).Should().NotContain(i => i.Id == "composter:collect");

    [Test]
    public async Task WaitingCompost_StaysACollectItemWhileTheUpgradesAreUnknown()
    {
        var composter = Reading(TimeSpan.FromMinutes(5), upgrades: false);
        composter.LastCompostToClaim = 4;

        var items = await RunAll(composter);

        items.Select(i => i.Id).Should().Contain("composter:collect");
        items.Should().Contain(i => i.Type == RecommendationTypes.Scan);
    }

    [Test]
    public async Task ObservedNextCompost_ReplacesTheFirstCycleGuess()
    {
        // 10 composts at 100 s (speed +500%) read 30 s ago, the menu said the next one is done in 60 s
        var composter = Reading(TimeSpan.FromSeconds(30));
        composter.NextCompostAt = composter.SeenAt.AddSeconds(60);

        var item = await Run(composter);

        item.Id.Should().Be("composter:running");
        item.DueAt.Should().Be(composter.SeenAt.AddSeconds(60 + 10 * 100), "the observed running compost, then the ten paid ones");
    }

    [Test]
    public async Task WithoutAnObservedNextCompost_TheCycleGuessIsUsed()
    {
        var composter = Reading(TimeSpan.FromSeconds(30));

        var item = await Run(composter);

        item.DueAt.Should().Be(composter.SeenAt.AddSeconds(10 * 100));
    }

    [Test]
    public void NextCompost_RunningWithNothingPaidFor_IsDryWhenThatCompostIsDone()
    {
        var composter = Reading(TimeSpan.FromSeconds(30), matter: 100);
        composter.NextCompostAt = composter.SeenAt.AddSeconds(60);

        ComposterOutlook.Of(composter, true).DryAt.Should().Be(composter.SeenAt.AddSeconds(60));
    }

    [Test]
    public void NextCompost_LongerThanACycle_IsIgnoredAsAMisread()
    {
        var composter = Reading(TimeSpan.FromSeconds(30));
        composter.NextCompostAt = composter.SeenAt.AddHours(3);

        ComposterOutlook.Of(composter, true).DryAt.Should().Be(composter.SeenAt.AddSeconds(1000));
    }

    [Test]
    public void NextCompost_OnTheBaseCycleBoundary_IsObserved()
    {
        var composter = Reading(TimeSpan.FromSeconds(30));
        composter.SpeedPercentIncrease = 0; // the sample: speed 0% shows "Next Compost: 00:10:00" right after a compost
        composter.NextCompostAt = composter.SeenAt.AddMinutes(10);

        ComposterOutlook.Of(composter, true).DryAt.Should().Be(composter.SeenAt.AddMinutes(10 + 10 * 10));
    }

    [Test]
    public async Task UnknownValue_IsNull_NotZero()
    {
        var withoutTask = await Run(Reading(TimeSpan.FromMinutes(30)), new FakeTaskSource());
        var unpriced = await Run(Reading(TimeSpan.FromMinutes(30)), Priced(0));
        var focusScope = await Run(Reading(TimeSpan.FromMinutes(30)), tasks: null);

        withoutTask.Value.Should().BeNull();
        unpriced.Value.Should().BeNull();
        focusScope.Value.Should().BeNull();
        focusScope.Id.Should().Be("composter:fill");
    }

    [Test]
    public async Task BazaarTask_FillsOnlyWhatRanOut()
    {
        var tasks = Priced(50_000);
        tasks.Results["Composter"].Breakdown = new MethodBreakdown
        {
            Steps = [new TaskStep { Text = "Buy Wheat", OnClick = "/bz Wheat" }, new TaskStep { Text = "Buy Fuel", OnClick = "/bz Volta" }]
        };

        var item = await Run(Reading(TimeSpan.FromMinutes(30), matter: 200_000, fuel: 1_000), tasks);

        item.Steps.Where(s => s.Text.StartsWith("Fill it with")).Select(s => s.Text).Should().Equal("Fill it with Volta");
    }

    [Test]
    public async Task HiddenKind_ReadsNothing()
    {
        var tasks = Priced(50_000);
        var prefs = new RecommendationPreferences
        {
            Entries = [new RecommendationPreference { Kind = PassiveSlotProvider.Composter, ItemId = "", Disabled = true }]
        };

        var item = await Run(Reading(TimeSpan.FromMinutes(30)), tasks, prefs: prefs);

        item.Should().BeNull();
        tasks.ExecuteCalls.Should().Be(0);
    }

    [Test]
    public async Task OpeningTheComposter_AfterRefilling_MovesTheItemOn()
    {
        var before = await Run(Reading(TimeSpan.FromMinutes(30)));
        var after = await Run(Reading(TimeSpan.Zero, matter: 250_000 / 3920 * 3920));

        before.Id.Should().Be("composter:fill");
        after.Id.Should().Be("composter:running");
        after.DueAt.Should().BeAfter(Now);
    }
}
