using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class RecommendationFocusServiceTests
{
    private StubProvider slotsA;
    private StubProvider slotsB;
    private StubProvider tasks;
    private RecommendationEngine engine;
    private FakeContextFactory contexts;
    private FlakyPreferenceStore prefs;
    private ManualTimeProvider time;
    private InMemoryFocusSessionStore sessions;
    private RecommendationFocusService focus;

    /// <summary>
    /// The task list answers late, like the real build (~1,700 estimates), so the full build a GET starts in the
    /// background is still running when the GET returns. A test that needs the finished plan awaits
    /// <see cref="RecommendationEngine.GetPlan(string, CancellationToken)"/>; without this delay such a test passed only
    /// while the thread pool happened to finish the build first, and failed intermittently in full-suite runs.
    /// </summary>
    private static readonly TimeSpan TaskListDelay = TimeSpan.FromMilliseconds(50);

    [SetUp]
    public void SetUp()
    {
        slotsA = new StubProvider(Kind("a")).Returning(Item("a", "first", oneOff: 1_000_000));
        slotsB = new StubProvider(Kind("b")).Returning(Item("b", "next", oneOff: 10_000));
        tasks = new StubProvider(Kind("task", needsTaskList: true)).ReturningAfter(TaskListDelay,
            Item("task", "mithril", RecommendationTypes.ActiveTask, coinsPerHour: 2_000_000),
            Item("task", "gold", RecommendationTypes.ActiveTask, coinsPerHour: 1_000_000));
        Build(slotsA, slotsB, tasks);
    }

    private void Build(params IRecommendationProvider[] providers)
    {
        (engine, contexts, prefs, time) = Engine(providers);
        sessions = new InMemoryFocusSessionStore();
        focus = new RecommendationFocusService(engine, contexts, sessions, time: time);
    }

    [Test]
    public async Task Default_IsTheTopDueChecklistItem_WithTheRestQueued()
    {
        await engine.GetPlan(Player, default);
        var statuses = RecommendationTelemetry.FocusStatus.WithLabels("request", FocusStatuses.Ok);
        var countBefore = statuses.Value;
        var snapshot = await focus.Get(Player, default);

        snapshot.Pinned.Should().BeFalse();
        snapshot.Status.Should().Be(FocusStatuses.Ok);
        snapshot.Focus.Id.Should().Be("a:first");
        snapshot.Queue.Select(i => i.Id).Should().Equal("b:next", "task:mithril", "task:gold");
        snapshot.Queue[0].Steps.Should().BeNull("queue entries carry title and value only");
        statuses.Value.Should().Be(countBefore + 1);
    }

    [Test]
    public async Task Default_WithoutDueChecklistItems_IsTheActiveTask()
    {
        slotsA.Returning(Item("a", "busy", dueAt: Now.AddHours(1)));
        slotsB.Returning();
        await engine.GetPlan(Player, default);

        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("task:mithril");
        snapshot.Queue.Select(i => i.Id).Should().Equal("a:busy", "task:gold");
    }

    [Test]
    public async Task Default_AdvancesWhenTheFocusedItemIsDone_AndTheQueueDropsIt()
    {
        await engine.GetPlan(Player, default);
        (await focus.Get(Player, default)).Focus.Id.Should().Be("a:first");

        slotsA.Returning(); // done: the current state no longer shows it
        var snapshot = await focus.Get(Player, default);

        engine.CachedPlan(Player).Checklist.Select(i => i.Id).Should().Contain("a:first", "the plan is still cached");
        snapshot.Focus.Id.Should().Be("b:next");
        snapshot.Queue.Select(i => i.Id).Should().NotContain("a:first", "the re-evaluation found it done");
    }

    [Test]
    public async Task Default_FollowsAReplacementOfTheSameKind()
    {
        await engine.GetPlan(Player, default);
        await focus.Get(Player, default);

        slotsA.Returning(Item("a", "restart"));
        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("a:restart");
    }

    [Test]
    public async Task PinnedItem_NeverAdvances_AndReportsDone()
    {
        var pinned = await focus.Pin(Player, State(), "b", "b:next", default);
        pinned.Pinned.Should().BeTrue();
        pinned.Focus.Id.Should().Be("b:next", "the pin wins over the higher ranked a:first");

        slotsB.Returning(); // the pinned item is done
        var after = await focus.Get(Player, default);

        after.Pinned.Should().BeTrue();
        after.Focus.Should().BeNull("a pinned focus does not move on to a:first by itself");
        after.Status.Should().Be(FocusStatuses.Done);
    }

    [Test]
    public async Task PinnedKind_WhoseProviderFails_IsUnavailable()
    {
        slotsB.Body = (_, _) => throw new InvalidOperationException("boom");

        var snapshot = await focus.Pin(Player, State(), "b", null, default);

        snapshot.Focus.Should().BeNull();
        snapshot.Status.Should().Be(FocusStatuses.Unavailable);
    }

    [Test]
    public async Task PinnedKind_ShowsItsDueItem_AndUnpinReturnsToAutomatic()
    {
        slotsB.Returning(Item("b", "later", dueAt: Now.AddHours(2)), Item("b", "now"));

        (await focus.Pin(Player, State(), "b", null, default)).Focus.Id.Should().Be("b:now");

        var unpinned = await focus.Unpin(Player, State(), default);
        unpinned.Pinned.Should().BeFalse();
        unpinned.Focus.Id.Should().Be("a:first");
    }

    [Test]
    public async Task PinnedActiveTaskKind_FocusesTheActiveTask_NotItsFirstAlternative()
    {
        await engine.GetPlan(Player, default);
        var snapshot = await focus.Pin(Player, State(), "task", null, default);

        snapshot.Focus.Id.Should().Be("task:mithril");
        snapshot.Status.Should().Be(FocusStatuses.Ok);
    }

    [Test]
    public async Task PinnedTaskListKind_ReusesTheCachedPlanItem()
    {
        await engine.GetPlan(Player, default);
        await focus.Pin(Player, State(), "task", "task:mithril", default);
        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("task:mithril");
        tasks.Runs.Should().Be(1, "only the plan build runs the task list provider, the focus scope reuses its item");
    }

    [Test]
    public async Task Get_NeverWritesThePin()
    {
        await focus.Pin(Player, State(), "b", "b:next", default);
        var writes = sessions.PinWrites;

        await focus.Get(Player, default);
        await focus.Get(Player, default);

        sessions.PinWrites.Should().Be(writes);
        (await sessions.GetPin(Uuid)).Should().Be(new FocusPinState("b", "b:next"));
    }

    [Test]
    public async Task GetRunningWhileAPinIsSet_DoesNotUndoThePin()
    {
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        slotsA.Body = (_, _) => release.Task;
        focus.PlanWait = TimeSpan.FromSeconds(5);

        var slowGet = focus.Get(Player, default); // read "no pin", now waits for the plan
        await sessions.SetPin(Uuid, new FocusPinState("b", "b:next")); // a PUT on another pod
        release.SetResult([Item("a", "first")]);
        await slowGet;

        (await sessions.GetPin(Uuid)).Should().Be(new FocusPinState("b", "b:next"));
    }

    [Test]
    public async Task Pin_IsStoredBeforeTheSnapshot_SoAFailingSnapshotKeepsIt()
    {
        contexts.Failure = new TimeoutException("state read timed out");

        var act = () => focus.Pin(Player, State(), "b", "b:next", default);

        await act.Should().ThrowAsync<TimeoutException>();
        (await sessions.GetPin(Uuid)).Should().Be(new FocusPinState("b", "b:next"));
    }

    [Test]
    public async Task Unpin_DoesNotWaitForAFullPlanBuild()
    {
        tasks.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task; // never finishes
        engine.ProviderTimeout = TimeSpan.FromMilliseconds(200); // so the background build does not linger
        await sessions.SetPin(Uuid, new FocusPinState("b", null));

        var watch = Stopwatch.StartNew();
        var snapshot = await focus.Unpin(Player, State(), default);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        (await sessions.GetPin(Uuid)).Should().BeNull();
        snapshot.Focus.Id.Should().Be("a:first", "the focus-scope providers answer while the full build runs");
    }

    [Test]
    public async Task Unpin_KeepsThePinnedActiveTask_WhenThisReplicaHasNoRecentPlan()
    {
        slotsA.Returning();
        slotsB.Returning();
        await engine.GetPlan(Player, default);
        (await focus.Pin(Player, State(), "task", "task:gold", default)).Focus.Id.Should().Be("task:gold");
        focus.MaxFallbackAge = TimeSpan.FromSeconds(30);
        engine.PartialFallbackAge = TimeSpan.FromSeconds(30);
        time.Advance(TimeSpan.FromMinutes(3)); // another replica built the last plan; here it is too old
        tasks.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task; // the rebuild does not finish in time
        engine.ProviderTimeout = TimeSpan.FromMilliseconds(200);

        var snapshot = await focus.Unpin(Player, State(), default);

        snapshot.Pinned.Should().BeFalse();
        snapshot.Status.Should().Be(FocusStatuses.Ok);
        snapshot.Focus.Id.Should().Be("task:gold");
    }

    [Test]
    public async Task Get_ShowsTravelStepsAsDone_WhenThePlayerArrivedAfterThePlanWasBuilt()
    {
        slotsA.Returning();
        slotsB.Returning();
        var item = Item("task", "springs", RecommendationTypes.ActiveTask, coinsPerHour: 2_000_000);
        item.Steps =
        [
            new GuideStep { Text = "Warp to Torrhus Canyon", OnClick = "/warp torrhus", Status = GuideStepStatus.Todo, Travel = new StepTravel { Island = "Torrhus" } },
            new GuideStep { Text = "Go to Spring Depths.", Status = GuideStepStatus.Todo, Travel = new StepTravel { Island = "Torrhus", Zones = ["Spring Depths"], ZoneOnly = true } },
            new GuideStep { Text = "Net the critters.", Status = GuideStepStatus.Todo }
        ];
        item.OnClick = "/warp torrhus";
        tasks.Returning(item);
        await engine.GetPlan(Player, default);
        var arrived = State();
        arrived.ExtractedInfo.CurrentLocation = "Spring Depths";
        arrived.ExtractedInfo.CurrentLocationSeenAt = time.Now.AddSeconds(-5);

        var snapshot = await focus.Get(Player, arrived, default);

        snapshot.Focus.Id.Should().Be("task:springs");
        snapshot.Focus.Steps.Select(s => s.Status).Should().Equal(GuideStepStatus.Done, GuideStepStatus.Done, GuideStepStatus.Todo);
        item.Steps[0].Status.Should().Be(GuideStepStatus.Todo, "the cached plan item is not modified");
    }

    [Test]
    public void ContentHash_IgnoresPriceDriftOfAPassiveCycleProfit()
    {
        FocusSnapshot Snapshot(double oneOff) => new()
        {
            Status = FocusStatuses.Ok, Queue = [],
            Focus = new Recommendation
            {
                Kind = "forge", Id = "forge:fill", Title = "Forge", Steps = [],
                Value = new ValueEstimate { OneOffProfit = oneOff, CoinsPerHour = 1_000_000, ActiveMinutesMin = 3, ActiveMinutesMax = 5 }
            }
        };

        RecommendationFocusService.ContentHash(Snapshot(3_012_345)).Should().Be(RecommendationFocusService.ContentHash(Snapshot(3_041_000)));
        RecommendationFocusService.ContentHash(Snapshot(3_012_345)).Should().NotBe(RecommendationFocusService.ContentHash(Snapshot(4_500_000)));
    }

    [Test]
    public async Task Unpin_IgnoresAPinnedSnapshotTheModStoppedReading()
    {
        slotsA.Returning();
        slotsB.Returning();
        await engine.GetPlan(Player, default);
        (await focus.Pin(Player, State(), "task", "task:gold", default)).Focus.Id.Should().Be("task:gold");
        focus.MaxFallbackAge = TimeSpan.FromSeconds(30);
        engine.PartialFallbackAge = TimeSpan.FromSeconds(30);
        time.Advance(FocusSessionRules.ActiveWindow + TimeSpan.FromMinutes(1)); // the mod has not read since
        tasks.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;
        engine.ProviderTimeout = TimeSpan.FromMilliseconds(200);

        var snapshot = await focus.Unpin(Player, State(), default);

        snapshot.Pinned.Should().BeFalse();
        snapshot.Focus?.Id.Should().NotBe("task:gold", "a snapshot nobody read for a long time is not what the player does now");
    }

    [Test]
    public async Task ColdGet_IsCapped_ThenTheBackgroundBuildServesTheNextCall()
    {
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        tasks.Body = (_, _) => release.Task;
        slotsA.Returning();
        slotsB.Returning();
        focus.PlanWait = TimeSpan.FromMilliseconds(100);

        var watch = Stopwatch.StartNew();
        var cold = await focus.Get(Player, default);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        cold.Status.Should().Be(FocusStatuses.Unavailable, "no checklist item and the active task is still being built");

        release.SetResult([Item("task", "mithril", RecommendationTypes.ActiveTask)]);
        await engine.GetPlan(Player, default);
        var warm = await focus.Get(Player, default);

        warm.Focus.Id.Should().Be("task:mithril");
        tasks.Runs.Should().Be(1, "later calls reuse the build started by the first");
    }

    [Test]
    public async Task ColdGet_WithHangingProviders_StaysBounded()
    {
        var never = new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;
        tasks.Body = (_, _) => never;
        slotsA.Body = (_, _) => never;
        engine.ProviderTimeout = TimeSpan.FromSeconds(2); // longer than the bound, so only the focus timeout can meet it
        engine.FocusProviderTimeout = TimeSpan.FromMilliseconds(200);
        focus.PlanWait = TimeSpan.FromMilliseconds(200);

        var watch = Stopwatch.StartNew();
        var snapshot = await focus.Get(Player, default);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1.5), "plan wait plus one focus-scope budget");
        snapshot.Focus.Id.Should().Be("b:next");
    }

    [Test]
    public async Task HangingReEvaluation_IsCapped_AndTrustsThePlan()
    {
        await engine.GetPlan(Player, default);
        slotsA.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;
        engine.FocusProviderTimeout = TimeSpan.FromMilliseconds(200);

        var watch = Stopwatch.StartNew();
        var snapshot = await focus.Get(Player, default);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1.5));
        snapshot.Focus.Id.Should().Be("a:first", "the cached plan item stands when its re-evaluation times out");
    }

    [Test]
    public async Task DegradedPreferences_StartNoFullBuild()
    {
        prefs.Failing = true;

        var snapshot = await focus.Get(Player, default);

        tasks.Runs.Should().Be(0, "a plan from degraded input would not be cached, so nobody would use it");
        snapshot.Focus.Id.Should().Be("a:first");
    }

    [Test]
    public async Task SnoozeFromAnotherPod_WithASlowRebuild_IsNotFocused()
    {
        slotsA.Returning();
        slotsB.Returning();
        await engine.GetPlan(Player, default);
        (await focus.Get(Player, default)).Focus.Id.Should().Be("task:mithril");

        await prefs.Set(Uuid, "task", "task:mithril", false, Now.AddHours(1)); // fingerprint changes, no local invalidation
        tasks.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;
        engine.ProviderTimeout = TimeSpan.FromMilliseconds(300);
        focus.PlanWait = TimeSpan.FromMilliseconds(100);
        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("task:gold", "the fallback plan is filtered by the current preferences");
        snapshot.Queue.Select(i => i.Id).Should().NotContain("task:mithril");
    }

    [Test]
    public async Task FallbackPlan_OlderThanTheLimit_IsNotUsed()
    {
        await engine.GetPlan(Player, default); // finished before the clock moves, so it is too old afterwards
        await focus.Get(Player, default);

        time.Advance(focus.MaxFallbackAge + TimeSpan.FromMinutes(1));
        tasks.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;
        engine.ProviderTimeout = TimeSpan.FromMilliseconds(300);
        focus.PlanWait = TimeSpan.FromMilliseconds(100);
        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("a:first");
        snapshot.Queue.Select(i => i.Id).Should().Equal(["b:next"], "only the focus-scope providers answer, no old task items");
    }

    [Test]
    public async Task NothingToDo_IsIdle_NotUnavailable()
    {
        slotsA.Returning();
        slotsB.Returning();
        tasks.Returning();
        await engine.GetPlan(Player, default);

        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Should().BeNull();
        snapshot.Status.Should().Be(FocusStatuses.Idle);
    }

    [Test]
    public async Task NothingDue_NoTasks_FocusIsTheItemThatIsDueNext_NotEmpty()
    {
        slotsA.Returning(Item("a", "later", dueAt: Now.AddHours(2)));
        slotsB.Returning(Item("b", "sooner", dueAt: Now.AddMinutes(10)));
        tasks.Returning();
        await engine.GetPlan(Player, default);

        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("b:sooner", "a running composter or forge is better than an empty display");
        snapshot.Status.Should().Be(FocusStatuses.Ok);
        snapshot.Queue.Select(i => i.Id).Should().Equal("a:later");
    }

    [Test]
    public async Task NothingDue_NoTasks_ScanBeatsAnItemThatIsNotDueYet()
    {
        slotsA.Returning(Item("a", "busy", dueAt: Now.AddHours(1)));
        slotsB.Returning(Item("b", "scan", RecommendationTypes.Scan));
        tasks.Returning();
        await engine.GetPlan(Player, default);

        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("b:scan", "opening a menu the advisor lacks is something to do now");
        snapshot.Status.Should().Be(FocusStatuses.Ok);
    }

    [Test]
    public async Task FallbackScan_DoesNotStick_AnItemThatBecomesDueTakesTheFocus()
    {
        slotsA.Returning(Item("a", "scan", RecommendationTypes.Scan));
        slotsB.Returning(Item("b", "soon", dueAt: Now.AddMinutes(10)));
        tasks.Returning();
        await engine.GetPlan(Player, default);
        (await focus.Get(Player, default)).Focus.Id.Should().Be("a:scan");

        time.Advance(TimeSpan.FromMinutes(20));
        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("b:soon");
    }

    [Test]
    public async Task FallbackItem_ThatTurnedIntoADueItemOfTheSameKind_IsFound()
    {
        slotsA.Returning();
        slotsB.Returning(Item("b", "running", dueAt: Now.AddMinutes(10)));
        tasks.Returning();
        await engine.GetPlan(Player, default);
        (await focus.Get(Player, default)).Focus.Id.Should().Be("b:running");

        slotsB.Returning(Item("b", "refill")); // due now, other id
        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("b:refill");
    }

    [Test]
    public async Task Unpin_KeepsThePinnedActiveTask_WhenThisReplicaHasNoRecentPlan_EvenIfASlotItemIsNotDueYet()
    {
        slotsA.Returning(Item("a", "busy", dueAt: Now.AddHours(1)));
        slotsB.Returning();
        await engine.GetPlan(Player, default);
        (await focus.Pin(Player, State(), "task", "task:gold", default)).Focus.Id.Should().Be("task:gold");
        focus.MaxFallbackAge = TimeSpan.FromSeconds(30);
        engine.PartialFallbackAge = TimeSpan.FromSeconds(30);
        time.Advance(TimeSpan.FromMinutes(3));
        tasks.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;
        engine.ProviderTimeout = TimeSpan.FromMilliseconds(200);

        var snapshot = await focus.Unpin(Player, State(), default);

        snapshot.Focus.Id.Should().Be("task:gold", "the not-due slot item must not replace the task the player is doing");
    }

    [Test]
    public async Task EveryKindDisabled_StaysIdle_TheChoiceIsRespected()
    {
        slotsA.Returning(Item("a", "busy", dueAt: Now.AddHours(1)));
        slotsB.Returning();
        tasks.Returning();
        await prefs.Set(Uuid, "a", "", disabled: true, snoozedUntil: null);
        await engine.GetPlan(Player, default);

        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Should().BeNull();
        snapshot.Status.Should().Be(FocusStatuses.Idle);
    }

    [Test]
    public async Task EveryItemSnoozed_StaysIdle()
    {
        slotsA.Returning(Item("a", "busy", dueAt: Now.AddHours(1)));
        slotsB.Returning();
        tasks.Returning();
        await prefs.Set(Uuid, "a", "a:busy", false, Now.AddHours(3));
        await engine.GetPlan(Player, default);

        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Should().BeNull();
        snapshot.Status.Should().Be(FocusStatuses.Idle);
    }

    [Test]
    public async Task OneGet_UsesOneContext_AndRunsEachProviderOnce()
    {
        var both = new StubProvider(Kind("x"), Kind("y")).Returning(Item("x", "gone", oneOff: 100), Item("y", "due", oneOff: 1));
        Build(both);
        await engine.GetPlan(Player, default);
        both.Returning(Item("y", "due", oneOff: 1)); // x:gone is done, so the focus moves on to the y candidate
        var runsBefore = both.Runs;
        var createsBefore = contexts.Creates;

        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("y:due");
        both.Runs.Should().Be(runsBefore + 1, "both kinds are served from one focus-scope run");
        contexts.Creates.Should().Be(createsBefore + 1);
    }

    [Test]
    public async Task Revision_IncreasesOnlyWhenTheContentChanges()
    {
        await engine.GetPlan(Player, default);
        var first = await focus.Get(Player, default);
        var same = await focus.Get(Player, default);
        same.Revision.Should().Be(first.Revision);

        slotsA.Returning(Item("a", "first", oneOff: 2_000_000));
        var changed = await focus.Get(Player, default);
        changed.Revision.Should().Be(first.Revision + 1);

        (await focus.Get(Player, default)).Revision.Should().Be(changed.Revision);
    }

    [Test]
    public void ContentHash_IgnoresSmallValueMoves_ButNotStepProgress()
    {
        static FocusSnapshot Snapshot(double coins, string status) => new()
        {
            Focus = new Recommendation
            {
                Kind = "a", Id = "a:x", Title = "x", Value = new ValueEstimate { CoinsPerHour = coins },
                Steps = [new GuideStep { Text = "go", Status = status }]
            }
        };

        var baseline = RecommendationFocusService.ContentHash(Snapshot(1_000_000, GuideStepStatus.Todo));

        RecommendationFocusService.ContentHash(Snapshot(1_010_000, GuideStepStatus.Todo)).Should().Be(baseline);
        RecommendationFocusService.ContentHash(Snapshot(1_500_000, GuideStepStatus.Todo)).Should().NotBe(baseline);
        RecommendationFocusService.ContentHash(Snapshot(1_000_000, GuideStepStatus.Done)).Should().NotBe(baseline);
    }

    [TestCase(1_234_567d, 1_200_000d)]
    [TestCase(987d, 990d)]
    [TestCase(-45_678d, -46_000d)]
    public void RoundSignificant_KeepsTwoDigits(double value, double expected)
    {
        RecommendationFocusService.RoundSignificant(value).Value.Should().BeApproximately(expected, 0.001);
    }

    [Test]
    public async Task FocusScope_BuildsNoTaskParams_AndTakesTheValueFromTheCachedPlan()
    {
        Build(new PassiveSlotProvider());
        contexts.States[Player].ExtractedInfo = new ExtractedInfo
        {
            KatStatus = new KatStatus { IsKatActive = false }, Composter = RecommendationFixtures.EmptyComposter(),
            CurrentLocation = "Pet Care", CurrentLocationSeenAt = Now, // in the Hub: the first step not done is buying the pet
            ForgeItems = [new ForgeItem { Tag = "X", ForgeEnd = Now.AddHours(5) }]
        };
        contexts.Tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 120_000, OnClick = "/viewauction abc" };
        await engine.GetPlan(Player, default);
        var executeCallsAfterPlan = contexts.Tasks.ExecuteCalls;

        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("kat:start");
        snapshot.Focus.Value.CoinsPerHour.Should().Be(120_000);
        snapshot.Focus.OnClick.Should().Be("/viewauction abc");
        contexts.Tasks.ExecuteCalls.Should().Be(executeCallsAfterPlan, "the focus scope must not run tasks");
    }

    [Test]
    public async Task FocusScope_KeepsItsOwnMinutes_WhenBorrowingTheTaskValue()
    {
        Build(new PassiveSlotProvider());
        contexts.States[Player].ExtractedInfo = new ExtractedInfo
        {
            KatStatus = new KatStatus { IsKatActive = false }, Composter = RecommendationFixtures.EmptyComposter(),
            ForgeItems = [new ForgeItem { Tag = "X", ForgeEnd = Now.AddHours(5) }]
        };
        contexts.Tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 120_000 };
        var plan = await engine.GetPlan(Player, default);

        var snapshot = await focus.Get(Player, default);

        var value = snapshot.Focus.Value;
        (value.ActiveMinutesMin, value.ActiveMinutesMax, value.CoinsPerHour).Should().Be((1, 3, 120_000));
        value.Should().NotBeSameAs(plan.Checklist.First(i => i.Id == "kat:start").Value);
    }

    [Test]
    public void ContentHash_ChangesWhenTheMinutesRangeChanges()
    {
        FocusSnapshot Snapshot(double max) => new()
        {
            Focus = new Recommendation { Kind = "k", Id = "k:a", Value = new ValueEstimate { ActiveMinutesMin = 1, ActiveMinutesMax = max } }
        };

        RecommendationFocusService.ContentHash(Snapshot(2)).Should().NotBe(RecommendationFocusService.ContentHash(Snapshot(5)));
    }

    [Test]
    public async Task PinOfARemovedKind_IsIgnored_ButNotClearedByAGet()
    {
        await sessions.SetPin(Uuid, new FocusPinState("gone", null));

        var snapshot = await focus.Get(Player, default);

        snapshot.Pinned.Should().BeFalse();
        snapshot.Focus.Id.Should().Be("a:first");
        (await sessions.GetPin(Uuid)).Kind.Should().Be("gone");
    }

    // ── WP3: the focus never waits for the full plan, pushes re-evaluate against the live state ──

    /// <summary>The bug report's state: forge items finished, location unknown; the plan was built from it.</summary>
    private StateObject ForgeState()
    {
        Build(new PassiveSlotProvider(), tasks);
        var state = contexts.States[Player];
        state.ExtractedInfo = new ExtractedInfo
        {
            KatStatus = new KatStatus { IsKatActive = true, KatEnd = Now.AddHours(3), ItemName = "Bee" }, Composter = null,
            ForgeItems = [new ForgeItem { Tag = "REFINED_MITHRIL", ForgeEnd = Now.AddMinutes(-10) }, new ForgeItem { Tag = "FUEL_TANK", ForgeEnd = Now.AddMinutes(-10) }]
        };
        state.AppliedAt = Now.AddMinutes(-1);
        return state;
    }

    /// <summary>What the forge listener and the recent views leave behind when "The Forge" menu is opened.</summary>
    private static void OpenForgeMenu(StateObject state, DateTime at)
    {
        state.RecentViews.Enqueue(new ChestView { Name = "The Forge", OpenedAt = at });
        state.DataReceivedAt["forge"] = at;
        state.MarkApplied(at);
    }

    private static List<(string, string)> Steps(FocusSnapshot snapshot) => snapshot.Focus.Steps.Select(s => (s.Text, s.Status)).ToList();

    [Test]
    public async Task SlowOrStalePlan_GetDoesNotWait_AndRecomputesTheTravelStepFromTheCurrentState()
    {
        var state = ForgeState();
        await engine.GetPlan(Player, default);
        (await focus.Get(Player, default)).Focus.Steps[0].Status.Should().Be(GuideStepStatus.Todo);

        OpenForgeMenu(state, Now.AddSeconds(-5));
        time.Advance(engine.PlanCacheDuration + TimeSpan.FromSeconds(1)); // the plan expired, its rebuild hangs
        tasks.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;
        engine.ProviderTimeout = TimeSpan.FromSeconds(30);
        var watch = Stopwatch.StartNew();
        var snapshot = await focus.Get(Player, default);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1), "the focus never waits for the full plan");
        snapshot.Focus.Id.Should().Be("forge:collect");
        Steps(snapshot).Should().Equal(
            ("Warp to the Forge", GuideStepStatus.Done), ("Open the Forge", GuideStepStatus.Done), ("Claim the finished items", GuideStepStatus.Todo));
    }

    [Test]
    public async Task ColdGet_WithAHangingTaskList_AnswersFromTheFocusScopeRightAway()
    {
        var started = new TaskCompletionSource();
        tasks.Body = (_, _) =>
        {
            started.TrySetResult();
            return new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;
        };
        engine.ProviderTimeout = TimeSpan.FromSeconds(30);

        var watch = Stopwatch.StartNew();
        var snapshot = await focus.Get(Player, default);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
        snapshot.Focus.Id.Should().Be("a:first");
        // the build's provider runs on the thread pool and may start only after the GET returned
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        tasks.Runs.Should().Be(1, "the full build was started in the background");
    }

    [Test]
    public async Task Republish_WithoutAStoredSnapshot_DoesNothing()
    {
        var state = ForgeState();

        (await focus.Republish(Player, new StateObject(state), default)).Should().BeNull();
    }

    [Test]
    public async Task Republish_AfterTheForgeMenu_StoresANewRevision_ThatALaggingMirrorGetReturns()
    {
        var state = ForgeState();
        await engine.GetPlan(Player, default);
        var shown = await focus.Get(Player, new StateObject(state), default);
        var mirror = new StateObject(state); // the mirror still holds the state before the menu

        OpenForgeMenu(state, Now.AddSeconds(-5));
        var pushed = await focus.Republish(Player, new StateObject(state), default);

        pushed.Changed.Should().BeTrue();
        pushed.Snapshot.Revision.Should().Be(shown.Revision + 1);
        Steps(pushed.Snapshot)[1].Should().Be(("Open the Forge", GuideStepStatus.Done));

        var afterPush = await focus.Get(Player, mirror, default);
        afterPush.Revision.Should().Be(pushed.Snapshot.Revision, "a GET after the publish must not return the older snapshot");
        Steps(afterPush)[1].Should().Be(("Open the Forge", GuideStepStatus.Done));
    }

    [Test]
    public async Task Republish_WithoutAVisibleChange_KeepsTheRevision()
    {
        var state = ForgeState();
        await engine.GetPlan(Player, default);
        var shown = await focus.Get(Player, new StateObject(state), default);

        state.MarkApplied(Now); // a chat line: nothing the focus shows changed
        var pushed = await focus.Republish(Player, new StateObject(state), default);

        pushed.Changed.Should().BeFalse();
        (await focus.Get(Player, new StateObject(state), default)).Revision.Should().Be(shown.Revision);
    }

    [TestCase(RecommendationTypes.Investment)]
    [TestCase(RecommendationTypes.Companion)]
    public async Task Republish_PreservesPinnedTaskAdvice(string type)
    {
        var advice = Item("upgrade", "gear", type);
        advice.AttachTo = "task:mithril";
        Build(tasks, new StubProvider(Kind("upgrade", needsTaskList: true)).Returning(advice));
        OrderMoondew();
        tasks.Body = (ctx, _) => Task.FromResult<IReadOnlyList<Recommendation>>(
            [Buying(ctx, "task", "gold", RecommendationTypes.ActiveTask, coinsPerHour: 2_000_000),
             Item("task", "mithril", RecommendationTypes.ActiveTask, coinsPerHour: 1_000_000)]);
        await engine.GetPlan(Player, default);
        var state = contexts.States[Player];
        var pinned = await focus.Pin(Player, state, advice.Kind, advice.Id, default);
        pinned.Focus.Id.Should().Be(advice.Id);
        pinned.Queue.First().Id.Should().Be("task:mithril");

        OrderMoondew(filled: 64);
        state.MarkApplied(Now);
        var pushed = await focus.Republish(Player, new StateObject(state), default);

        pushed.Changed.Should().BeFalse();
        pushed.Snapshot.Focus.Id.Should().Be(advice.Id);
        var next = await focus.Get(Player, new StateObject(state), default);
        next.Status.Should().Be(FocusStatuses.Ok);
        next.Focus.Id.Should().Be(advice.Id);

        if (type == RecommendationTypes.Companion)
        {
            await engine.SetPreference(Player, Uuid, "task", advice.AttachTo, false, Now.AddMinutes(30));
            await engine.GetPlan(Player, default);
            (await focus.Get(Player, default)).Focus.Should().BeNull("a pin must not revive the snoozed task's pet");
        }
    }

    [Test]
    public async Task Republish_KeepsAScanThatWasTheFallbackFocus()
    {
        slotsA.Returning(Item("a", "busy", dueAt: Now.AddHours(1)));
        slotsB.Returning(Item("b", "scan", RecommendationTypes.Scan));
        tasks.Returning();
        await engine.GetPlan(Player, default);
        var state = contexts.States[Player];
        var shown = await focus.Get(Player, new StateObject(state), default);
        shown.Focus.Id.Should().Be("b:scan");

        state.MarkApplied(Now);
        var pushed = await focus.Republish(Player, new StateObject(state), default);

        pushed.Changed.Should().BeFalse("PlanOf must hold the scans, else the focus is lost on every push");
        pushed.Snapshot.Focus.Id.Should().Be("b:scan");
        (await focus.Get(Player, new StateObject(state), default)).Revision.Should().Be(shown.Revision);
    }

    [Test]
    public async Task Republish_OnAPodWithoutThePlan_DoesNotPushQueueDifferences()
    {
        await engine.GetPlan(Player, default);
        var shown = await focus.Get(Player, default);
        shown.Queue.Select(i => i.Id).Should().Contain("task:mithril");
        var otherPod = new RecommendationFocusService(Engine(slotsA, slotsB, tasks).Engine, contexts, sessions);

        var pushed = await otherPod.Republish(Player, new StateObject(contexts.States[Player]), default);

        pushed.Changed.Should().BeFalse();
        tasks.Runs.Should().Be(1, "a push never starts a full plan build");
    }

    [Test]
    public async Task PinAfterAPush_IsNotAnsweredWithTheStoredSnapshot()
    {
        var state = ForgeState();
        await engine.GetPlan(Player, default);
        await focus.Get(Player, new StateObject(state), default);
        var mirror = new StateObject(state);
        OpenForgeMenu(state, Now.AddSeconds(-5));
        await focus.Republish(Player, new StateObject(state), default);

        var pinned = await focus.Pin(Player, mirror, PassiveSlotProvider.Kat, null, default);

        pinned.Pinned.Should().BeTrue();
        pinned.Focus.Kind.Should().Be(PassiveSlotProvider.Kat);
    }

    [Test]
    public void PlanOf_KeepsTheSnapshotOrder_AndMarksItsKindsAnswered()
    {
        var snapshot = new FocusSnapshot
        {
            Focus = Item("a", "first"),
            Queue = [Item("b", "next"), Item("task", "mithril", RecommendationTypes.ActiveTask), Item("task", "gold", RecommendationTypes.ActiveTask)]
        };

        var plan = RecommendationFocusService.PlanOf(snapshot);

        plan.Checklist.Select(i => i.Id).Should().Equal("a:first", "b:next");
        plan.ActiveTask.Id.Should().Be("task:mithril");
        plan.ActiveTaskAlternatives.Select(i => i.Id).Should().Equal("task:gold");
        plan.ProviderStatus.SelectMany(s => s.Kinds).Should().BeEquivalentTo("a", "b", "task");
    }

    [Test]
    public async Task RefinedPlanRankingAnotherItemHigher_DoesNotReplaceAnUnfinishedFocus()
    {
        // user decision 2026-12-06: the focus the player may be working on stays until it is done, hidden or picked away
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        tasks.Body = (_, _) => release.Task;
        engine.ProviderTimeout = TimeSpan.FromSeconds(30);
        // only the full build can value b (task parameters); unvalued it ranks below a
        slotsB.Body = (ctx, _) => Task.FromResult<IReadOnlyList<Recommendation>>(
            [ctx.HasTasks ? Item("b", "huge", oneOff: 1_000_000_000) : Item("b", "huge")]);
        (await focus.Get(Player, default)).Focus.Id.Should().Be("a:first", "cold: the checklist answers first");

        release.SetResult([Item("task", "mithril", RecommendationTypes.ActiveTask, coinsPerHour: 2_000_000)]);
        await engine.GetPlan(Player, default);
        var refined = await focus.Get(Player, default);

        refined.Focus.Id.Should().Be("a:first");
        refined.Queue.Select(i => i.Id).Should().StartWith("b:huge", "the refined ranking shows up as the next task");

        slotsA.Returning(); // the player finished it
        (await focus.Get(Player, default)).Focus.Id.Should().Be("b:huge");
    }

    [Test]
    public async Task ShownActiveTask_StaysWhileThePodHasNoTaskList()
    {
        slotsA.Returning();
        slotsB.Returning();
        await engine.GetPlan(Player, default);
        (await focus.Get(Player, default)).Focus.Id.Should().Be("task:mithril");
        var otherPod = new RecommendationFocusService(Engine(slotsA, slotsB, tasks).Engine, contexts, sessions);
        tasks.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;
        engine.ProviderTimeout = TimeSpan.FromSeconds(30);

        var snapshot = await otherPod.Get(Player, default);

        snapshot.Focus.Id.Should().Be("task:mithril", "a plan without the task list cannot tell that the task is done");
    }

    [Test]
    public async Task SnoozedFocus_IsReplaced()
    {
        await engine.GetPlan(Player, default);
        (await focus.Get(Player, default)).Focus.Id.Should().Be("a:first");

        await engine.SetPreference(Player, Uuid, "a", "a:first", false, Now.AddHours(1));
        await focus.ForgetStoredSnapshot(Uuid);

        (await focus.Get(Player, default)).Focus.Id.Should().Be("b:next");
    }

    // ── waiting for buy orders ──

    /// <summary>An item whose first step buys 64 Moondew, counted against the orders of the evaluated state like a real provider does.</summary>
    private static Recommendation Buying(RecommendationContext ctx, string kind, string suffix, string type = RecommendationTypes.Slot,
        double? oneOff = null, double? coinsPerHour = null)
    {
        var item = Item(kind, suffix, type, oneOff: oneOff, coinsPerHour: coinsPerHour);
        item.Steps = [OpenBuyOrdersTests.BuyStep(64), new GuideStep { Text = "Do it", Status = GuideStepStatus.Todo }];
        OpenBuyOrders.Apply(item, ctx);
        return item;
    }

    private StateObject PlayerState() => contexts.States[Player];

    private void OrderMoondew(long filled = 0)
    {
        PlayerState().BazaarOffers = [OpenBuyOrdersTests.BuyOrder(64, filled)];
    }

    [Test]
    public async Task WaitingChecklistItem_IsSkipped_ForTheNextActionableOne()
    {
        OrderMoondew();
        slotsA.Body = (ctx, _) => Task.FromResult<IReadOnlyList<Recommendation>>([Buying(ctx, "a", "first", oneOff: 1_000_000)]);
        await engine.GetPlan(Player, default);

        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("b:next", "a:first only waits for its buy order");
        engine.CachedPlan(Player).NextEventAt.Should().Be(Now + OpenBuyOrders.WaitingRecheck, "the display asks again when the wait is rechecked");
    }

    [Test]
    public async Task WaitingActiveTask_FallsBackToTheNextActionableAlternative_AndReturnsToTheQueueTopWhenFilled()
    {
        OrderMoondew();
        slotsA.Returning();
        slotsB.Returning();
        tasks.Body = async (ctx, ct) =>
        {
            await Task.Delay(TaskListDelay, ct);
            return [Buying(ctx, "task", "mithril", RecommendationTypes.ActiveTask, coinsPerHour: 2_000_000),
                Item("task", "gold", RecommendationTypes.ActiveTask, coinsPerHour: 1_000_000)];
        };
        var plan = await engine.GetPlan(Player, default);
        plan.ActiveTask.Id.Should().Be("task:gold");
        plan.ActiveTaskAlternatives.Select(i => i.Id).Should().Equal("task:mithril");
        (await focus.Get(Player, default)).Focus.Id.Should().Be("task:gold");

        OrderMoondew(filled: 64); // the cached plan still says it waits
        engine.WithCurrentOrders(plan, Context(PlayerState())).ActiveTask.Id.Should().Be("task:mithril", "it pays more and is ready again");
        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("task:gold", "the current focus is not finished, so it is not taken away");
        snapshot.Queue.Select(i => i.Id).Should().StartWith("task:mithril");
        snapshot.Queue[0].DueAt.Should().BeNull();
    }

    [Test]
    public async Task FilledOrder_PutsTheItemAtTheQueueTop_AboveBetterDueItems()
    {
        OrderMoondew();
        slotsA.Body = (ctx, _) => Task.FromResult<IReadOnlyList<Recommendation>>([Buying(ctx, "a", "first", oneOff: 10_000)]);
        slotsB.Returning(Item("b", "next", oneOff: 1_000_000), Item("b", "other", oneOff: 500_000));
        await engine.GetPlan(Player, default);
        (await focus.Get(Player, default)).Focus.Id.Should().Be("b:next");

        OrderMoondew(filled: 64);
        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("b:next");
        snapshot.Queue.Select(i => i.Id).Should().StartWith("a:first", "b:other");
    }

    [Test]
    public async Task QueueEntry_KeepsItsOrderSteps_SoAPushSeesTheFilledOrder()
    {
        // regression: queue entries had no steps, so a push from the stored snapshot could not see that an order filled
        OrderMoondew();
        slotsA.Body = (ctx, _) => Task.FromResult<IReadOnlyList<Recommendation>>([Buying(ctx, "a", "first", oneOff: 1_000_000)]);
        await engine.GetPlan(Player, default);
        var shown = await focus.Get(Player, default);
        var queued = shown.Queue.Single(i => i.Id == "a:first");
        queued.Steps.Should().ContainSingle("only the order step is kept");
        OpenBuyOrders.IsWaiting(queued).Should().BeTrue();

        OrderMoondew(filled: 64);
        var plan = engine.WithCurrentOrders(RecommendationFocusService.PlanOf(shown), Context(PlayerState()));

        var rechecked = plan.Checklist.Single(i => i.Id == "a:first");
        OpenBuyOrders.IsResumable(rechecked).Should().BeTrue();
        rechecked.IsDue(Now).Should().BeTrue();
    }

    [Test]
    public void WithCurrentOrders_AnotherActiveTask_DropsTheCompanionsOfTheOldOne()
    {
        // regression: the companions built for a waiting task stayed when a filled order put another task first
        var state = State();
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);
        state.BazaarOffers = [OpenBuyOrdersTests.BuyOrder(64), OpenBuyOrdersTests.BuyOrder(64, tag: "COAL", name: "Coal")];
        var ctx = Context(state);
        var mithril = Buying(ctx, "task", "mithril", RecommendationTypes.ActiveTask);
        var gold = Item("task", "gold", RecommendationTypes.ActiveTask);
        gold.Steps = [OpenBuyOrdersTests.BuyStep(64, "Buy 64× Coal", "COAL", "Coal"), new GuideStep { Text = "Mine", Status = GuideStepStatus.Todo }];
        OpenBuyOrders.Apply(gold, ctx);
        var firstPet = Item("pet", "swap", RecommendationTypes.Companion);
        firstPet.AttachTo = mithril.Id;
        var secondPet = Item("pet", "gold", RecommendationTypes.Companion);
        secondPet.AttachTo = gold.Id;
        var plan = RecommendationPlanBuilder.Build([mithril, gold, firstPet, secondPet], new Dictionary<string, RecommendationKindInfo>(),
            ctx.Preferences, [], [], Now);
        engine.WithCurrentOrders(plan, ctx).Companions.Should().ContainSingle("nothing filled yet, the task stays first");

        state.BazaarOffers[1].FilledAmount = 64;
        var now = engine.WithCurrentOrders(plan, ctx);

        now.ActiveTask.Id.Should().Be("task:gold");
        now.Companions.Should().Equal(secondPet);
        plan.Companions.Should().Equal(firstPet);
    }

    [Test]
    public void ContentHash_IgnoresTheOrderStepTextsOfQueueEntries_ButNotWhetherTheyResume()
    {
        // regression: queue entries kept their buy steps, so every inventory change moved a text and the revision
        var queued = Item("a", "first");
        queued.Steps = [OpenBuyOrdersTests.BuyStep(64, "Buy 64× Moondew")];
        var snapshot = new FocusSnapshot { Focus = Item("b", "next"), Status = FocusStatuses.Ok, Queue = [queued] };
        var before = RecommendationFocusService.ContentHash(snapshot);

        queued.Steps[0].Text = "Buy 60× Moondew";
        RecommendationFocusService.ContentHash(snapshot).Should().Be(before);

        queued.Steps = [new GuideStep { Text = "Claim 64× Moondew from your Bazaar orders", Status = GuideStepStatus.Todo }];
        RecommendationFocusService.ContentHash(snapshot).Should().NotBe(before);
    }

    [Test]
    public void PushPlan_NeverOffersASlimQueueEntry_AsTheActiveTaskFocus()
    {
        // regression: after the order recheck put a queued (slim) task first, a push could show it as the focus
        var stored = new FocusSnapshot
        {
            Focus = Item("task", "gold", RecommendationTypes.ActiveTask),
            Queue = [Item("task", "mithril", RecommendationTypes.ActiveTask)]
        };
        var plan = RecommendationFocusService.PlanOf(stored);
        plan.ActiveTaskAlternatives.Single().IsSlim.Should().BeTrue();

        (plan.ActiveTask, plan.ActiveTaskAlternatives) = (plan.ActiveTaskAlternatives[0], [plan.ActiveTask]);

        RecommendationFocusService.FullActiveTask(plan).Id.Should().Be("task:gold");
        plan.ActiveTaskAlternatives.Clear();
        RecommendationFocusService.FullActiveTask(plan).Should().BeNull();
    }

    [Test]
    public void PinnedKind_NeverPicksASlimQueueEntry_AndWithOnlySlimOnesIsUnavailable()
    {
        // regression: a pinned task kind could pick a slim queue entry that the order recheck made due first
        var slim = Item("task", "mithril", RecommendationTypes.ActiveTask);
        slim.IsSlim = true;
        var waiting = Item("task", "gold", RecommendationTypes.ActiveTask);
        waiting.DueAt = Now.AddMinutes(3);

        RecommendationFocusService.PickPinned([slim, waiting], null, Now).Id.Should().Be("task:gold", "the waiting pinned task stays");
        RecommendationFocusService.PickPinned([slim], "task:mithril", Now).Should().BeNull();
        var none = RecommendationFocusService.PickPinned([slim], null, Now);
        none.Should().BeNull();
        RecommendationFocusService.PinnedStatus(true, none, slimLeft: true).Should().Be(FocusStatuses.Unavailable);
        RecommendationFocusService.PinnedStatus(true, none, slimLeft: false).Should().Be(FocusStatuses.Done);
    }

    [Test]
    public async Task PinnedWaitingItem_StaysPinned_AndSaysItWaits()
    {
        var state = State();
        state.BazaarOffers = [OpenBuyOrdersTests.BuyOrder(64)];
        contexts.States[Player] = state;
        slotsA.Body = (ctx, _) => Task.FromResult<IReadOnlyList<Recommendation>>([Buying(ctx, "a", "first", oneOff: 1_000_000)]);

        var snapshot = await focus.Pin(Player, state, "a", "a:first", default);

        snapshot.Pinned.Should().BeTrue();
        snapshot.Status.Should().Be(FocusStatuses.Ok);
        snapshot.Focus.Id.Should().Be("a:first");
        snapshot.Focus.LiveStatus.Should().Be("Waiting for your buy order: 64 of 64 Moondew still to fill");
        (await focus.Get(Player, default)).Focus.Id.Should().Be("a:first", "a pin does not move on while it waits");
    }
}
