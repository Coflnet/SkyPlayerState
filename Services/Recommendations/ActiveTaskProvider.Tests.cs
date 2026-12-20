using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class ActiveTaskProviderTests
{
    private static TaskResult Result(string name, int perHour, TaskType type = TaskType.Active, bool accessible = true,
        bool? requirementsMet = null, long? missingItemsCost = null) => new()
    {
        Name = name, ProfitPerHour = perHour, Type = type, IsAccessible = accessible, MostlyPassive = type == TaskType.Passive,
        Breakdown = new MethodBreakdown
        {
            RequirementsMet = requirementsMet, MissingItemsCost = missingItemsCost,
            Steps = [new TaskStep { Number = 1, Text = "Go there", OnClick = "/warp mines" }]
        }
    };

    private static FakeTaskSource Source(params TaskResult[] results) => new() { All = results.ToList() };

    [Test]
    public async Task PicksTheBestActiveTask_WhoseRequirementsAreNotKnownUnmet()
    {
        var tasks = Source(
            Result("Kat", 9_000_000, TaskType.Passive),
            Result("Locked", 8_000_000, accessible: false),
            Result("Unmet", 7_000_000, requirementsMet: false),
            Result("Daily", 6_000_000, TaskType.Limited),
            Result("Mithril", 2_000_000, requirementsMet: true),
            Result("Unknown Reqs", 3_000_000, requirementsMet: null),
            Result("Nothing", 0));

        var items = await new ActiveTaskProvider().Evaluate(Context(State(), tasks), default);

        items.Select(i => i.Id).Should().Equal("active_task:Unknown Reqs", "active_task:Mithril");
        items[0].Type.Should().Be(RecommendationTypes.ActiveTask);
        items[0].Value.CoinsPerHour.Should().Be(3_000_000);
        items[0].Value.RateBasis.Should().Be("active_hour");
        items[0].Steps.Single().Status.Should().Be(GuideStepStatus.Todo);
    }

    [Test]
    public async Task UnverifiedRequirementsAndGearRankAfterReadyTasksBeforeAndAfterTheCutoff()
    {
        var unverified = Enumerable.Range(1, 6).Select(i => Result($"Locked? {i}", i * 1_000_000)).ToList();
        foreach (var task in unverified)
            task.Breakdown.Requirements = [TaskRequirement.Skill("combat", 22)];
        var unknownGear = Result("Mine", 9_000_000);
        unknownGear.Breakdown.RequiredItems = [new() { Name = "Drill", Owned = null }];
        var ready = Result("Fish", 100_000);
        ready.Breakdown.Requirements = [TaskRequirement.Skill("fishing", 35, hard: false)];
        var tasks = Source([.. unverified, unknownGear, ready]);

        var items = await new ActiveTaskProvider().Evaluate(Context(State(), tasks), default);
        items.First().Title.Should().Be("Fish");
        var sorted = RecommendationPlanBuilder.OrderActiveTasks(items.Reverse(), Now);
        sorted.Select(i => i.Title).Take(3).Should().Equal("Fish", "Mine", "Locked? 6");
    }

    [Test]
    public async Task IslandTracker_NeverBecomesActiveTaskOrAlternative()
    {
        var tracker = Result("Hub Island", 9_000_000);
        tracker.Breakdown.Category = "Island";
        var tasks = Source(tracker, Result("Mithril", 2_000_000));

        var items = await new ActiveTaskProvider().Evaluate(Context(State(), tasks), default);

        items.Select(i => i.TaskName).Should().Equal("Mithril");
    }

    [Test]
    public async Task UnaffordableTask_IsMarked_NotHidden()
    {
        var state = State();
        state.ExtractedInfo.Purse = 1_000_000;
        var tasks = Source(Result("Expensive", 5_000_000, missingItemsCost: 50_000_000), Result("Cheap", 1_000_000, missingItemsCost: 0));

        var items = await new ActiveTaskProvider().Evaluate(Context(state, tasks), default);

        items.Single(i => i.TaskName == "Expensive").Affordable.Should().BeFalse();
        items.Single(i => i.TaskName == "Cheap").Affordable.Should().BeTrue();
    }

    [Test]
    public async Task CandidateLimit_LeavesRoomForTasksWithoutAKnownPurseShortfall()
    {
        var state = State();
        state.ExtractedInfo.Purse = 1_000_000;
        var expensive = Enumerable.Range(1, 6).Select(i => Result($"Expensive {i}", i * 1_000_000, missingItemsCost: 50_000_000));
        var tasks = Source(expensive.Append(Result("Affordable", 100_000, missingItemsCost: 100))
            .Append(Result("Unknown cost", 200_000)).ToArray());

        var items = await new ActiveTaskProvider().Evaluate(Context(state, tasks), default);

        items.Select(i => i.Title).Should().Equal("Unknown cost", "Affordable", "Expensive 6", "Expensive 5", "Expensive 4", "Expensive 3");
    }

    [Test]
    public async Task PartialGearCost_DoesNotPromiseTheFullSetupIsAffordable()
    {
        var state = State();
        state.ExtractedInfo.Purse = 10_000;
        var task = Result("Mine", 500_000, missingItemsCost: 500);
        task.Breakdown.RequiredItems = [new() { Owned = false, EstimatedPrice = 500, Name = "Drill" }, new() { Owned = null, Name = "Pet" }];
        var item = (await new ActiveTaskProvider().Evaluate(Context(state, Source(task)), default)).Single();
        item.Affordable.Should().BeNull();
        item.Value.UpfrontCost.Should().BeNull();

        state.ExtractedInfo.Purse = 100;
        var shortfall = (await new ActiveTaskProvider().Evaluate(Context(state, Source(task)), default)).Single();
        shortfall.Affordable.Should().BeFalse("the drill alone exceeds the purse");
    }

    [Test]
    public async Task OptionalMarketPurchase_DoesNotDemoteTheTask()
    {
        var state = State();
        state.ExtractedInfo.Purse = 100;
        var task = Result("Hunt", 500_000, missingItemsCost: 500);
        task.Breakdown.RequiredItems = [new() { Owned = false, EstimatedPrice = 500, Name = "Trap", Source = new() { Text = "Trade 50 pests" } }];
        var items = await new ActiveTaskProvider().Evaluate(Context(state, Source(task, Result("Fish", 100_000))), default);
        items[0].Title.Should().Be("Hunt");
        items[0].Affordable.Should().BeNull();
    }

    [Test]
    public async Task UnknownPurse_LeavesAffordabilityUnknown()
    {
        var state = State();
        state.ExtractedInfo.Purse = 0; // never seen: TaskParams would assume 1b, the context does not
        var items = await new ActiveTaskProvider().Evaluate(Context(state, Source(Result("Expensive", 5_000_000, missingItemsCost: 50_000_000))), default);

        items.Single().Affordable.Should().BeNull();
    }

    [Test]
    public async Task InFocusScope_ReturnsNothing_WithoutRunningTasks()
    {
        var items = await new ActiveTaskProvider().Evaluate(Context(State(), tasks: null), default);

        items.Should().BeEmpty();
    }

    [Test]
    public async Task CurrentTask_SetsLiveStatus_UnlessSeenBeforeTheFirstLogin()
    {
        var state = State();
        state.ExtractedInfo.CurrentTask = "Mithril";
        state.ExtractedInfo.CurrentTaskSince = Now.AddMinutes(-5);
        var tasks = Source(Result("Mithril", 2_000_000));

        var doing = (await new ActiveTaskProvider().Evaluate(Context(state, tasks), default)).Single();
        doing.LiveStatus.Should().StartWith("In progress, ").And.Contain("2M/h");
        doing.Steps.Single().Status.Should().Be(GuideStepStatus.Doing);

        state.AuthenticatedSince = Now.AddMinutes(-1);
        var stale = (await new ActiveTaskProvider().Evaluate(Context(state, Source(Result("Mithril", 2_000_000))), default)).Single();
        stale.LiveStatus.Should().BeNull("activity before the first login may come from an anonymous session");
    }

    [Test]
    public async Task SnoozedBestTask_IsSuppressed_AndTheNextBecomesTheActiveTask()
    {
        var (engine, contexts, _, _) = Engine(new ActiveTaskProvider());
        contexts.Tasks = Source(Result("Best", 5_000_000), Result("Second", 4_000_000), Result("Third", 3_000_000));
        await engine.SetPreference(Player, Uuid, ActiveTaskProvider.Kind, "active_task:Best", false, Now.AddHours(1));

        var plan = await engine.GetPlan(Player, default);

        plan.ActiveTask.Id.Should().Be("active_task:Second");
        plan.ActiveTaskAlternatives.Select(i => i.Id).Should().Equal("active_task:Third");
        plan.Suppressed.Should().ContainSingle(s => s.ItemId == "active_task:Best" && s.Reason == SuppressionReasons.Snoozed);
        contexts.Tasks.ExecuteAllCalls.Should().Be(1);
    }

    [Test]
    public void Affordable_ComparesKnownValuesOnly()
    {
        ActiveTaskProvider.Affordable(10, 5).Should().BeFalse();
        ActiveTaskProvider.Affordable(5, 5).Should().BeTrue();
        ActiveTaskProvider.Affordable(null, 5).Should().BeNull();
        ActiveTaskProvider.Affordable(5, null).Should().BeNull();
    }

    [Test]
    public void ActiveTaskKind_IsOpenEnded()
    {
        var kind = new ActiveTaskProvider().Kinds.Single();

        (kind.DefaultActiveMinutesMin, kind.DefaultActiveMinutesMax, kind.DefaultActiveMinutesExpected).Should().Be((null, null, 60));
    }

    private static TaskResult MinesTask()
    {
        var task = Result("Mithril", 2_000_000);
        task.Breakdown.Steps =
        [
            new TaskStep { Number = 1, Text = "Type /warp mines", OnClick = "/warp mines" },
            new TaskStep { Number = 2, Text = "Mine mithril", OnClick = null },
        ];
        task.Breakdown.Warp = "/warp mines";
        task.Breakdown.Island = "Dwarven Mines";
        return task;
    }

    [Test]
    public async Task TaskWithAWarp_GetsATravelStep_DoneOnceThePlayerIsThere()
    {
        var state = State();
        state.ExtractedInfo.CurrentLocation = "Dwarven Village";
        state.ExtractedInfo.CurrentLocationSeenAt = Now.AddMinutes(-1);

        var item = (await new ActiveTaskProvider().Evaluate(Context(state, Source(MinesTask())), default)).Single();

        item.Steps.Select(s => (s.Text, s.Status)).Should().Equal(
            ("Warp to Dwarven Mines", GuideStepStatus.Done), ("Mine mithril", GuideStepStatus.Todo));
        item.Steps.Should().OnlyContain(s => s.OnClick != "/warp mines" || s.Status == GuideStepStatus.Done, "the task's own warp step is replaced");
    }

    [Test]
    public async Task TaskWithAWarp_StaleLocation_TravelIsTodoAndIsTheClick()
    {
        var state = State();
        state.ExtractedInfo.CurrentLocation = "Dwarven Village";
        state.ExtractedInfo.CurrentLocationSeenAt = Now.AddMinutes(-20);

        var item = (await new ActiveTaskProvider().Evaluate(Context(state, Source(MinesTask())), default)).Single();

        item.Steps[0].Status.Should().Be(GuideStepStatus.Todo);
        item.Steps[0].OnClick.Should().Be("/warp mines");
        item.OnClick.Should().Be("/warp mines");
    }

    [Test]
    public async Task PrepSteps_ComeBeforeTravel_AndTheStaticGetLinesAreDropped()
    {
        var task = MinesTask();
        task.Breakdown.Steps.Insert(0, new TaskStep { Number = 0, Text = "Get Pickaxe first.", FromRequiredItem = true });
        task.Breakdown.RequiredItems = [new RequiredItem { ItemTag = "DIVAN_DRILL", Name = "Divan's Drill", Owned = false }];
        task.Breakdown.Costs = [new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 12 }];
        var tasks = Source(task);
        tasks.Params.BazaarPrices = [new Coflnet.Sky.Bazaar.Client.Model.ItemPrice { ProductId = "MOONDEW" }];
        var state = State();
        state.ExtractedInfo.CurrentLocation = "Dwarven Village";
        state.ExtractedInfo.CurrentLocationSeenAt = Now.AddMinutes(-1);
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);

        var item = (await new ActiveTaskProvider().Evaluate(Context(state, tasks), default)).Single();

        item.Steps.Select(s => s.Text).Should().Equal(
            "Get Divan's Drill", "Buy 3× Moondew (enough for 15 minutes)", "Warp to Dwarven Mines", "Mine mithril");
        item.OnClick.Should().Be("/ahs Divan's Drill", "the first step still to do is the click");
    }

    [Test]
    public async Task OutstandingSuppliesCountBeforeTheShortlistCutoff()
    {
        var state = State();
        state.ExtractedInfo.Purse = 1_000;
        var tasks = Source(Enumerable.Range(1, 6).Select(i => Result($"Fish {i}", i * 1_000_000)).ToArray());
        foreach (var task in tasks.All)
            task.Breakdown.Costs = [new DropInfo { ItemTag = "WHALE_BAIT", RatePerHour = 212 }];
        tasks.Params.BazaarPrices = [new() { ProductId = "WHALE_BAIT" }];
        tasks.All.Add(Result("Ready", 500_000));
        var ctx = Context(state, tasks);
        ctx.BuyPrices["WHALE_BAIT"] = 9_128;

        var items = await new ActiveTaskProvider().Evaluate(ctx, default);

        items.First().Title.Should().Be("Ready");
        items.Skip(1).Should().OnlyContain(i => i.Affordable == false && i.Value.UpfrontCost == 53 * 9_128);
    }

    [TestCase(0, 800, false, true)]
    [TestCase(2, 400, true, true)]
    [TestCase(3, 200, true, true)]
    [TestCase(0, 800, false, false)]
    public async Task OnlyUncoveredPurchasesAddToGearCost(int ordered, int total, bool affordable, bool hasRawBazaarPrices)
    {
        var state = State();
        state.ExtractedInfo.Purse = 500;
        if (ordered > 0)
            state.BazaarOffers = [OpenBuyOrdersTests.BuyOrder(ordered, tag: "MOONDEW")];
        var task = Result("Hunt", 500_000, missingItemsCost: 200);
        task.Breakdown.Costs = [new DropInfo { ItemTag = "MOONDEW", RatePerHour = 12 }];
        var tasks = Source(task);
        tasks.Params.BazaarPrices = hasRawBazaarPrices ? [new() { ProductId = "MOONDEW" }] : [];
        var ctx = Context(state, tasks);
        ctx.BuyPrices["MOONDEW"] = 200;

        var item = (await new ActiveTaskProvider().Evaluate(ctx, default)).Single();

        item.Value.UpfrontCost.Should().Be(total);
        item.Affordable.Should().Be(affordable);
    }

    [Test]
    public async Task RecheckRestoresOnlyTheCancelledPortionOfAPartialOrder()
    {
        var state = State();
        state.ExtractedInfo.Purse = 300;
        state.BazaarOffers = [OpenBuyOrdersTests.BuyOrder(2)];
        var task = Result("Hunt", 500_000);
        task.Breakdown.Costs = [new DropInfo { ItemTag = "MOONDEW", RatePerHour = 12 }];
        var tasks = Source(task);
        tasks.Params.BazaarPrices = [new() { ProductId = "MOONDEW" }];
        var ctx = Context(state, tasks);
        ctx.BuyPrices["MOONDEW"] = 200;
        var initial = (await new ActiveTaskProvider().Evaluate(ctx, default)).Single();

        state.BazaarOffers = [];
        var resumed = OpenBuyOrders.Recheck(initial, ctx);

        resumed.Steps.First().Purchase.Amount.Should().Be(3);
        resumed.Value.UpfrontCost.Should().Be(600);
        resumed.Affordable.Should().BeFalse();
        initial.Value.UpfrontCost.Should().Be(200);
    }

    [Test]
    public async Task MissingSupplyQuoteDoesNotPromiseTheSetupIsAffordable()
    {
        var state = State();
        state.ExtractedInfo.Purse = 500;
        var task = Result("Hunt", 500_000, missingItemsCost: 200);
        task.Breakdown.Costs = [new DropInfo { ItemTag = "MOONDEW", RatePerHour = 0.1 }];
        var tasks = Source(task);
        tasks.Params.BazaarPrices = [new() { ProductId = "MOONDEW" }];

        var item = (await new ActiveTaskProvider().Evaluate(Context(state, tasks), default)).Single();

        item.Value.UpfrontCost.Should().BeNull();
        item.Affordable.Should().BeNull();
    }

    [Test]
    public async Task RareSupplyCountsAgainWhenTheOrderIsCancelled()
    {
        var state = State();
        state.ExtractedInfo.Purse = 100;
        state.BazaarOffers = [OpenBuyOrdersTests.BuyOrder(1, tag: "MOONDEW")];
        var task = Result("Hunt", 500_000);
        task.Breakdown.Costs = [new DropInfo { ItemTag = "MOONDEW", RatePerHour = 0.1 }];
        var tasks = Source(task);
        tasks.Params.BazaarPrices = [new() { ProductId = "MOONDEW" }];
        var ctx = Context(state, tasks);
        ctx.BuyPrices["MOONDEW"] = 200;
        var waiting = (await new ActiveTaskProvider().Evaluate(ctx, default)).Single();

        state.BazaarOffers = [];
        var resumed = OpenBuyOrders.Recheck(waiting, ctx);

        resumed.Value.UpfrontCost.Should().Be(200);
        resumed.Affordable.Should().BeFalse();
        waiting.Value.UpfrontCost.Should().BeNull();
    }

    [Test]
    public async Task PrepConsumable_OnOrder_WaitsForTheOrder()
    {
        var task = MinesTask();
        task.Breakdown.Costs = [new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 12 }];
        var tasks = Source(task);
        tasks.Params.BazaarPrices = [new Coflnet.Sky.Bazaar.Client.Model.ItemPrice { ProductId = "MOONDEW" }];
        var state = State();
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);
        state.BazaarOffers = [OpenBuyOrdersTests.BuyOrder(3, tag: null)];

        var item = (await new ActiveTaskProvider().Evaluate(Context(state, tasks), default)).Single();

        item.Steps[0].Text.Should().Be("Waiting for your buy order: 3 of 3 Moondew still to fill");
        item.DueAt.Should().Be(Now + OpenBuyOrders.WaitingRecheck);
    }

    [Test]
    public async Task SixWaitingTasksLeaveRoomForADueAlternative()
    {
        var waiting = Enumerable.Range(1, 6).Select(i =>
        {
            var task = Result($"Wait {i}", 1_000_000);
            task.Breakdown.Costs = [new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 12 }];
            return task;
        });
        var tasks = Source(waiting.Append(Result("Ready", 500_000)).ToArray());
        tasks.Params.BazaarPrices = [new Coflnet.Sky.Bazaar.Client.Model.ItemPrice { ProductId = "MOONDEW" }];
        var state = State();
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);
        state.BazaarOffers = [OpenBuyOrdersTests.BuyOrder(3, tag: null)];
        var items = await new ActiveTaskProvider().Evaluate(Context(state, tasks), default);
        items.Should().HaveCount(6);
        items[0].Title.Should().Be("Ready");
        items.Skip(1).Should().OnlyContain(i => !i.IsDue(Now));
    }

    [Test]
    public async Task TaskWithoutPrepSteps_KeepsItsOwnClick()
    {
        var task = Result("Plain", 1_000_000);

        var item = (await new ActiveTaskProvider().Evaluate(Context(State(), Source(task)), default)).Single();

        item.Steps.Select(s => s.Text).Should().Equal("Go there");
        item.OnClick.Should().BeNull();
    }

    [Test]
    public async Task FirstOpenPrepStepWithoutAClick_MeansNoClick_NotTheTaskWarp()
    {
        var task = MinesTask();
        task.Breakdown.RequiredItems = [new RequiredItem { ItemTag = "DIVAN_DRILL", Name = "Divan's Drill", Owned = false }];

        var item = (await new ActiveTaskProvider().Evaluate(Context(State(), Source(task)), default)).Single();

        item.Steps[0].Text.Should().Be("Get Divan's Drill at the Auction House in the Hub");
        item.OnClick.Should().BeNull("the first step to do has no click, the warp would skip it");
    }

    [Test]
    public async Task PlayerDoingTheTask_GetsNoPrepSteps()
    {
        var state = State();
        state.ExtractedInfo.CurrentTask = "Mithril";
        state.ExtractedInfo.CurrentTaskSince = Now.AddMinutes(-5);
        var task = MinesTask();
        task.Breakdown.RequiredItems = [new RequiredItem { ItemTag = "DIVAN_DRILL", Name = "Divan's Drill", Owned = false }];

        var item = (await new ActiveTaskProvider().Evaluate(Context(state, Source(task)), default)).Single();

        item.Steps.Select(s => s.Text).Should().NotContain(t => t.StartsWith("Get "));
    }

    private static TaskResult TorrhusTask(string where, params string[] steps)
    {
        var task = Result("Torrhus", 2_000_000);
        task.Breakdown.Where = where;
        task.Breakdown.Island = "Torrhus";
        task.Breakdown.Warp = "/warp torrhus";
        task.Breakdown.Steps = steps.Select((t, n) => new TaskStep { Number = n + 1, Text = t }).ToList();
        task.Breakdown.Steps.Insert(0, new TaskStep { Number = 0, Text = "Type /warp torrhus to get close.", OnClick = "/warp torrhus" });
        return task;
    }

    private static TaskResult HoneycombTask() => TorrhusTask("Torrhus Canyon", "Go to Torrhus Canyon.",
        "Warp to Torrhus (needs Foraging XII and Heart of the Forest tier 4), then collect Honeycomb from Honeyhives scattered around Torrhus Canyon.");

    private static async Task<Recommendation> Evaluate(TaskResult task, string zone)
    {
        var state = State();
        state.ExtractedInfo.CurrentLocation = zone;
        state.ExtractedInfo.CurrentLocationSeenAt = Now.AddMinutes(-1);
        return (await new ActiveTaskProvider().Evaluate(Context(state, Source(task)), default)).Single();
    }

    [Test]
    public async Task ArrivalZoneTask_OnTheIsland_HasNoGoToAndNoWarpSentence()
    {
        var item = await Evaluate(HoneycombTask(), "Torrhus Canyon");

        item.Steps.Select(s => (s.Text, s.Status)).Should().Equal(
            ("Warp to Torrhus Canyon", GuideStepStatus.Done),
            ("Collect Honeycomb from Honeyhives scattered around Torrhus Canyon.", GuideStepStatus.Todo));
    }

    [Test]
    public async Task ArrivalZoneTask_OffTheIsland_WarpsFirstThenCollects()
    {
        var item = await Evaluate(HoneycombTask(), "Village");

        item.Steps.Select(s => s.Text).Should().Equal(
            "Warp to Torrhus Canyon", "Collect Honeycomb from Honeyhives scattered around Torrhus Canyon.");
        item.Steps[0].OnClick.Should().Be("/warp torrhus");
        item.OnClick.Should().Be("/warp torrhus");
    }

    [TestCase("Torrhus Springs", true)]
    [TestCase("Torrhus Canyon", false)]
    public async Task SubAreaTask_KeepsGoTo_DoneOnlyInThatZone(string zone, bool done)
    {
        var task = TorrhusTask("Torrhus Springs", "Go to Torrhus Springs in Torrhus Canyon.", "Warp to Torrhus and go to the Torrhus Springs.");

        var item = await Evaluate(task, zone);

        item.Steps.Select(s => s.Text).Should().Equal("Warp to Torrhus Canyon", "Go to Torrhus Springs.");
        item.Steps[1].Status.Should().Be(done ? GuideStepStatus.Done : GuideStepStatus.Todo);
    }

    [Test]
    public async Task HuntingSentence_LosesItsWarpClause_AndKeepsTheRest()
    {
        var task = TorrhusTask("Torrhus Heights", "Warp to Torrhus Canyon and look for Hideonsuns.", "Warp to Torrhus Canyon.");

        var item = await Evaluate(task, "Village");

        item.Steps.Select(s => s.Text).Should().Equal("Warp to Torrhus Canyon", "Look for Hideonsuns.");
    }

    [Test]
    public void TrailingWarpClause_IsStripped_AndForeignWarpsStay()
    {
        var breakdown = HoneycombTask().Breakdown;

        TravelCoverage.WithoutWarpClause("Buy Pots of Honeycomb on the bazaar and warp to Torrhus.", breakdown)
            .Should().Be("Buy Pots of Honeycomb on the bazaar.");
        TravelCoverage.WithoutWarpClause("Warp to the Hub and sell.", breakdown).Should().Be("Warp to the Hub and sell.");
    }

    private static TaskResult TorrhusSpringsTask()
    {
        var real = new TorrhusSpringsHuntingTask();
        var task = Result("Spring Critters", 2_000_000);
        task.Breakdown.Where = real.WhereForTest;
        task.Breakdown.Island = real.IslandForTest;
        task.Breakdown.Warp = real.EffectiveWarpCommandForTest;
        task.Breakdown.Zones = ["Spring Shallows", "Spring Depths", "Torrhus Springs", "Spring Path"];
        task.Breakdown.Steps = real.StepsForTest;
        return task;
    }

    [Test]
    public async Task MultiZoneTask_HasOneGoTo_NotADuplicateFromTheHowTo()
    {
        var item = await Evaluate(TorrhusSpringsTask(), "Village");

        item.Steps.Select(s => s.Text).Where(t => t.StartsWith("Warp") || t.StartsWith("Go to", StringComparison.OrdinalIgnoreCase))
            .Should().Equal("Warp to Torrhus Canyon", "Go to Spring Shallows.");
    }

    [TestCase("Spring Shallows")]
    [TestCase("Spring Depths")]
    [TestCase("Torrhus Springs")]
    public async Task MultiZoneTask_GoTo_IsDoneInAnyOfItsZones(string zone)
    {
        var item = await Evaluate(TorrhusSpringsTask(), zone);

        item.Steps.Single(s => s.Text == "Go to Spring Shallows.").Status.Should().Be(GuideStepStatus.Done);
    }

    [Test]
    public async Task MultiZoneTask_GoTo_IsTodoOutsideItsZones()
    {
        var item = await Evaluate(TorrhusSpringsTask(), "Torrhus Canyon");

        item.Steps.Single(s => s.Text == "Go to Spring Shallows.").Status.Should().Be(GuideStepStatus.Todo);
    }

    [Test]
    public async Task TravelSteps_FollowThePlayersLocationAtReadTime_NotThePlanBuildTime()
    {
        var away = await Evaluate(TorrhusSpringsTask(), "Village");
        away.Steps.Where(s => s.Travel != null).Select(s => s.Status).Should().OnlyContain(s => s == GuideStepStatus.Todo);

        var arrived = State();
        arrived.ExtractedInfo.CurrentLocation = "Spring Depths";
        arrived.ExtractedInfo.CurrentLocationSeenAt = Now.AddSeconds(-5);
        var refreshed = TravelRefresh.Refresh(away, Context(arrived));

        refreshed.Steps.Where(s => s.Travel != null).Select(s => s.Status).Should().OnlyContain(s => s == GuideStepStatus.Done);
        refreshed.OnClick.Should().Be((await Evaluate(TorrhusSpringsTask(), "Spring Depths")).OnClick, "as if the plan was built there");
        away.Steps.First(s => s.Travel != null).Status.Should().Be(GuideStepStatus.Todo, "the plan's own item is not modified");
    }

    private static Recommendation Refreshed(Recommendation item, string zone)
    {
        var state = State();
        state.ExtractedInfo.CurrentLocation = zone;
        state.ExtractedInfo.CurrentLocationSeenAt = Now.AddSeconds(-5);
        return TravelRefresh.Refresh(item, Context(state));
    }

    [Test]
    public async Task TravelSteps_ReopenWhenThePlayerIsOnAnotherIsland()
    {
        var there = await Evaluate(TorrhusSpringsTask(), "Spring Depths");

        var refreshed = Refreshed(there, "Jungle");

        refreshed.Steps.Where(s => s.Travel != null).Select(s => s.Status).Should().OnlyContain(s => s == GuideStepStatus.Todo);
    }

    [Test]
    public async Task DoneTravelSteps_StayDone_WhileThePlayerWalksOverAZoneEdgeOnTheSameIsland()
    {
        var there = await Evaluate(TorrhusSpringsTask(), "Spring Depths");

        var refreshed = Refreshed(there, "Torrhus Heights");

        refreshed.Should().BeSameAs(there, "a zone edge must not flip the hashed status back and forth");
        refreshed.Steps.Where(s => s.Travel != null).Select(s => s.Status).Should().OnlyContain(s => s == GuideStepStatus.Done);
    }

    [Test]
    public async Task HandWrittenGoToSentence_IsKept_AndTracked_WhenNoGoToStepCoversIt()
    {
        var task = Result("Flint", 1_000_000);
        task.Breakdown.Where = "Gravel Mines";
        task.Breakdown.Island = "Spider's Den";
        task.Breakdown.Warp = "/warp spider";
        task.Breakdown.Zones = ["Gravel Mines"];
        task.Breakdown.Steps =
        [
            new TaskStep { Number = 1, Text = "Type /warp spider to get close.", OnClick = "/warp spider" },
            new TaskStep { Number = 2, Text = "Go to the Gravel Mines." },
            new TaskStep { Number = 3, Text = "Craft a Flint Shovel and dig up the Gravel." }
        ];

        var away = await Evaluate(task, "Village");
        var there = await Evaluate(task, "Gravel Mines");

        away.Steps.Select(s => s.Text).Should().Equal("Warp to Spider's Den", "Go to the Gravel Mines.", "Craft a Flint Shovel and dig up the Gravel.");
        away.Steps[1].Status.Should().Be(GuideStepStatus.Todo);
        there.Steps[1].Status.Should().Be(GuideStepStatus.Done);
    }

    [Test]
    public void TravelRefresh_ReturnsTheSameItem_WhenNothingChanged()
    {
        var item = new Recommendation { Steps = [new GuideStep { Text = "Plain", Status = GuideStepStatus.Todo }] };

        TravelRefresh.Refresh(item, Context(State())).Should().BeSameAs(item);
    }

    [Test]
    public async Task GalateaTask_WarpsToItsArrivalZone_AndNeedsNoGoToThere()
    {
        var task = TorrhusTask("Moonglade Marsh", "Go to Moonglade Marsh.", "Warp to Moonglade Marsh, then chop the trees.");
        task.Breakdown.Island = "Moonglade";
        task.Breakdown.Warp = "/warp galatea";
        task.Breakdown.Steps[0] = new TaskStep { Number = 0, Text = "Type /warp galatea to get close.", OnClick = "/warp galatea" };

        var item = await Evaluate(task, "Village");

        item.Steps.Select(s => s.Text).Should().Equal("Warp to Moonglade Marsh", "Chop the trees.");
    }

    [TestCase("Warp to the Hub, then sell the loot.", "Hub", "/warp hub", "Sell the loot.")]
    [TestCase("Warp to the Hub and sell the loot.", "Hub", "/warp hub", "Sell the loot.")]
    [TestCase("Warp to Moonglade Marsh, and then chop the trees.", "Moonglade", "/warp galatea", "Chop the trees.")]
    [TestCase("Warp to Hub, then sell the loot.", "Hub", "/warp hub", "Sell the loot.")]
    public void WarpClause_IsStripped_ForTheIslandTheWarpLeadsTo(string text, string island, string warp, string expected)
    {
        var breakdown = new MethodBreakdown { Island = island, Warp = warp, Where = island };

        TravelCoverage.WithoutWarpClause(text, breakdown).Should().Be(expected);
    }

    [Test]
    public void WarpClause_StaysWhenItNamesOnlyTheWhereOfATaskWithADifferentWarp()
    {
        var breakdown = new MethodBreakdown { Island = "Dwarven Mines", Warp = "/warp mines", Where = "Dwarven Village" };

        TravelCoverage.WithoutWarpClause("Warp to Dwarven Village, then mine.", breakdown).Should().Be("Warp to Dwarven Village, then mine.");
    }
}
