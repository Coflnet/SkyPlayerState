using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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

    [SetUp]
    public void SetUp()
    {
        slotsA = new StubProvider(Kind("a")).Returning(Item("a", "first", oneOff: 1_000_000));
        slotsB = new StubProvider(Kind("b")).Returning(Item("b", "next", oneOff: 10_000));
        tasks = new StubProvider(Kind("task", needsTaskList: true)).Returning(
            Item("task", "mithril", RecommendationTypes.ActiveTask, coinsPerHour: 2_000_000),
            Item("task", "gold", RecommendationTypes.ActiveTask, coinsPerHour: 1_000_000));
        Build(slotsA, slotsB, tasks);
    }

    private void Build(params IRecommendationProvider[] providers)
    {
        (engine, contexts, prefs, time) = Engine(providers);
        sessions = new InMemoryFocusSessionStore();
        focus = new RecommendationFocusService(engine, contexts, sessions);
    }

    [Test]
    public async Task Default_IsTheTopDueChecklistItem_WithTheRestQueued()
    {
        var snapshot = await focus.Get(Player, default);

        snapshot.Pinned.Should().BeFalse();
        snapshot.Status.Should().Be(FocusStatuses.Ok);
        snapshot.Focus.Id.Should().Be("a:first");
        snapshot.Queue.Select(i => i.Id).Should().Equal("b:next", "task:mithril", "task:gold");
        snapshot.Queue[0].Steps.Should().BeNull("queue entries carry title and value only");
    }

    [Test]
    public async Task Default_WithoutDueChecklistItems_IsTheActiveTask()
    {
        slotsA.Returning(Item("a", "busy", dueAt: Now.AddHours(1)));
        slotsB.Returning();

        var snapshot = await focus.Get(Player, default);

        snapshot.Focus.Id.Should().Be("task:mithril");
        snapshot.Queue.Select(i => i.Id).Should().Equal("a:busy", "task:gold");
    }

    [Test]
    public async Task Default_AdvancesWhenTheFocusedItemIsDone_AndTheQueueDropsIt()
    {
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
        var snapshot = await focus.Pin(Player, State(), "task", null, default);

        snapshot.Focus.Id.Should().Be("task:mithril");
        snapshot.Status.Should().Be(FocusStatuses.Ok);
    }

    [Test]
    public async Task PinnedTaskListKind_ReusesTheCachedPlanItem()
    {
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
            KatStatus = new KatStatus { IsKatActive = false }, Composter = new Composter(),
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
            KatStatus = new KatStatus { IsKatActive = false }, Composter = new Composter(),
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
}
