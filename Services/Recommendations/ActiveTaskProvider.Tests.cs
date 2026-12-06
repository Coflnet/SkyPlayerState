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
        doing.LiveStatus.Should().Contain("2M/h");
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
}
