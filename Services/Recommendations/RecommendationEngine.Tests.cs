using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class RecommendationEngineTests
{
    [Test]
    public async Task FailingProvider_IsListedInStatus_AndOthersStillDeliver()
    {
        var failing = new StubProvider(Kind("broken")) { Body = (_, _) => throw new InvalidOperationException("boom") };
        var healthy = new StubProvider(Kind("ok")).Returning(Item("ok", "a"));
        var (engine, _, _, _) = Engine(failing, healthy);
        var failures = RecommendationTelemetry.ProviderDuration.WithLabels(nameof(StubProvider), ProviderStates.Failed);
        var successes = RecommendationTelemetry.ProviderDuration.WithLabels(nameof(StubProvider), ProviderStates.Ok);
        var (failedBefore, okBefore) = (failures.Count, successes.Count);

        var plan = await engine.GetPlan(Player, default);

        plan.Checklist.Select(i => i.Id).Should().Equal("ok:a");
        var status = plan.ProviderStatus.Single(s => s.Kinds.Contains("broken"));
        status.State.Should().Be(ProviderStates.Failed);
        status.Error.Should().Contain("boom");
        plan.ProviderStatus.Single(s => s.Kinds.Contains("ok")).State.Should().Be(ProviderStates.Ok);
        failures.Count.Should().BeGreaterThan(failedBefore);
        successes.Count.Should().BeGreaterThan(okBefore);
    }

    [Test]
    public async Task HangingProvider_TimesOut_WithoutBlockingTheOthers()
    {
        var hanging = new StubProvider(Kind("slow")) { Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task };
        var healthy = new StubProvider(Kind("ok")).Returning(Item("ok", "a"));
        var (engine, _, _, _) = Engine(hanging, healthy);
        engine.ProviderTimeout = TimeSpan.FromMilliseconds(200);
        var timeouts = RecommendationTelemetry.ProviderDuration.WithLabels(nameof(StubProvider), ProviderStates.Timeout);
        var countBefore = timeouts.Count;

        var watch = Stopwatch.StartNew();
        var plan = await engine.GetPlan(Player, default);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        plan.ProviderStatus.Single(s => s.Kinds.Contains("slow")).State.Should().Be(ProviderStates.Timeout);
        plan.Checklist.Select(i => i.Id).Should().Equal("ok:a");
        timeouts.Count.Should().BeGreaterThan(countBefore);
    }

    [Test]
    public async Task ProviderBlockingSynchronously_TimesOut()
    {
        var blocking = new StubProvider(Kind("sync"))
        {
            Body = (_, ct) =>
            {
                ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(3));
                return Task.FromResult<IReadOnlyList<Recommendation>>([]);
            }
        };
        var (engine, _, _, _) = Engine(blocking);
        engine.ProviderTimeout = TimeSpan.FromMilliseconds(200);

        var watch = Stopwatch.StartNew();
        var plan = await engine.GetPlan(Player, default);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        plan.ProviderStatus.Single().State.Should().Be(ProviderStates.Timeout);
    }

    [Test]
    public async Task Snooze_HidesKindUntilItExpires()
    {
        var provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        var (engine, _, _, time) = Engine(provider);
        await engine.SetPreference(Player, Uuid, "forge", "", false, Now.AddHours(1));

        var snoozed = await engine.GetPlan(Player, default);
        snoozed.Checklist.Should().BeEmpty();
        snoozed.Suppressed.Should().ContainSingle(s => s.Kind == "forge" && s.ItemId == "" && s.Reason == SuppressionReasons.Snoozed
            && s.SnoozedUntil == Now.AddHours(1));

        time.Advance(TimeSpan.FromHours(2));
        var expired = await engine.GetPlan(Player, default);
        expired.Checklist.Select(i => i.Id).Should().Equal("forge:fill");
        expired.Suppressed.Should().BeEmpty();
    }

    [Test]
    public async Task DisabledKind_IsListedAsSuppressed_AndItsOnlyProviderDoesNotRun()
    {
        var provider = new StubProvider(Kind("kat")).Returning(Item("kat", "start"));
        var (engine, _, _, _) = Engine(provider);
        await engine.SetPreference(Player, Uuid, "kat", "", true, null);

        var plan = await engine.GetPlan(Player, default);

        provider.Runs.Should().Be(0);
        plan.Checklist.Should().BeEmpty();
        plan.Suppressed.Should().ContainSingle(s => s.Kind == "kat" && s.Title == "kat name" && s.Reason == SuppressionReasons.Disabled);
        plan.ProviderStatus.Single().State.Should().Be(ProviderStates.Skipped);
    }

    [Test]
    public async Task DisabledSingleItem_IsSuppressed_OtherItemsOfTheKindStay()
    {
        var provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"), Item("forge", "collect", RecommendationTypes.Collect));
        var (engine, _, _, _) = Engine(provider);
        await engine.SetPreference(Player, Uuid, "forge", "forge:fill", true, null);

        var plan = await engine.GetPlan(Player, default);

        plan.Checklist.Select(i => i.Id).Should().Equal("forge:collect");
        plan.Suppressed.Should().ContainSingle(s => s.ItemId == "forge:fill" && s.Title == "forge fill" && s.Reason == SuppressionReasons.Disabled);
    }

    [Test]
    public async Task DefaultOffKind_IsSuppressed_UntilExplicitlyEnabled()
    {
        var kind = Kind("bank");
        kind.DefaultEnabled = false;
        var provider = new StubProvider(kind).Returning(Item("bank", "topup"));
        var (engine, _, _, _) = Engine(provider);

        (await engine.GetPlan(Player, default)).Suppressed.Should().ContainSingle(s => s.Reason == SuppressionReasons.DefaultOff);

        await engine.SetPreference(Player, Uuid, "bank", "", false, null);
        (await engine.GetPlan(Player, default)).Checklist.Select(i => i.Id).Should().Equal("bank:topup");
    }

    [Test]
    public async Task ProviderWithOneVisibleKind_StillRuns_AndOnlyTheHiddenKindIsDropped()
    {
        var provider = new StubProvider(Kind("a"), Kind("b")).Returning(Item("a", "x"), Item("b", "y"));
        var (engine, _, _, _) = Engine(provider);
        await engine.SetPreference(Player, Uuid, "a", "", true, null);

        var plan = await engine.GetPlan(Player, default);

        provider.Runs.Should().Be(1);
        plan.Checklist.Select(i => i.Id).Should().Equal("b:y");
    }

    [Test]
    public async Task OnlyNeedsTaskListProviders_RunAllTasks()
    {
        var slots = new StubProvider(Kind("slot"))
        {
            Body = async (ctx, _) =>
            {
                await ctx.AllTasks();
                return [];
            }
        };
        var (engine, contexts, _, _) = Engine(slots);

        var plan = await engine.GetPlan(Player, default);

        plan.ProviderStatus.Single().State.Should().Be(ProviderStates.Failed);
        contexts.Tasks.ExecuteAllCalls.Should().Be(0);
    }

    [Test]
    public async Task SuppressedTaskListKind_DoesNotTriggerAllTasks()
    {
        var (engine, contexts, _, _) = Engine(new ActiveTaskProvider(), new StubProvider(Kind("slot")).Returning(Item("slot", "a")));
        await engine.SetPreference(Player, Uuid, ActiveTaskProvider.Kind, "", true, null);

        await engine.GetPlan(Player, default);

        contexts.Tasks.ExecuteAllCalls.Should().Be(0);
        contexts.Tasks.ParameterCalls.Should().Be(0);
    }

    [Test]
    public async Task Checklist_DueFirst_ThenByProfitPerActiveMinute()
    {
        var provider = new StubProvider(Kind("a", activeMinutes: 10), Kind("b", activeMinutes: 1)).Returning(
            Item("a", "big", oneOff: 1_000_000),                      // 100k per minute
            Item("b", "small", oneOff: 500_000),                      // 500k per minute
            Item("a", "later", oneOff: 9_000_000_000, dueAt: Now.AddHours(1)),
            Item("b", "unknown"));
        var (engine, _, _, _) = Engine(provider);

        var plan = await engine.GetPlan(Player, default);

        plan.Checklist.Select(i => i.Id).Should().Equal("b:small", "a:big", "b:unknown", "a:later");
        plan.NextEventAt.Should().Be(Now.AddHours(1));
    }

    [Test]
    public async Task ActiveMinutes_AreFilledFromTheKindDefaults()
    {
        var kind = new RecommendationKindInfo { Kind = "k", DisplayName = "k", Group = "Test", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 3 };
        var provider = new StubProvider(kind).Returning(Item("k", "plain"));
        var (engine, _, _, _) = Engine(provider);

        var plan = await engine.GetPlan(Player, default);

        var value = plan.Checklist.Single().Value;
        (value.ActiveMinutesMin, value.ActiveMinutesMax, value.ActiveMinutes).Should().Be((1, 3, 2));
    }

    [Test]
    public async Task ActiveMinutes_ProviderRangeWinsOverTheDefaults()
    {
        var item = Item("k", "own", oneOff: 100);
        item.Value.ActiveMinutesMin = 5;
        item.Value.ActiveMinutesMax = 9;
        var provider = new StubProvider(Kind("k", activeMinutes: 2)).Returning(item);
        var (engine, _, _, _) = Engine(provider);

        var plan = await engine.GetPlan(Player, default);

        var value = plan.Checklist.Single().Value;
        (value.ActiveMinutesMin, value.ActiveMinutesMax, value.ActiveMinutes).Should().Be((5, 9, 7));
    }

    [Test]
    public async Task Ranking_UsesTheMidpointOfTheRange()
    {
        var wide = new RecommendationKindInfo { Kind = "wide", DisplayName = "w", Group = "Test", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 9 };
        var narrow = new RecommendationKindInfo { Kind = "narrow", DisplayName = "n", Group = "Test", DefaultActiveMinutesMin = 3, DefaultActiveMinutesMax = 5 };
        var provider = new StubProvider(wide, narrow).Returning(
            Item("wide", "a", oneOff: 500),     // midpoint 5 -> 100 per minute
            Item("narrow", "b", oneOff: 600));  // midpoint 4 -> 150 per minute
        var (engine, _, _, _) = Engine(provider);

        var plan = await engine.GetPlan(Player, default);

        plan.Checklist.Select(i => i.Id).Should().Equal("narrow:b", "wide:a");
    }

    [Test]
    public async Task OpenEndedKind_ExposesNoMinutes()
    {
        var kind = new RecommendationKindInfo { Kind = "open", DisplayName = "o", Group = "Test", OpenEndedActiveMinutes = 60 };
        var provider = new StubProvider(kind).Returning(Item("open", "x", RecommendationTypes.ActiveTask));
        var (engine, _, _, _) = Engine(provider);

        var plan = await engine.GetPlan(Player, default);

        var value = plan.ActiveTask.Value;
        (value?.ActiveMinutesMin, value?.ActiveMinutesMax, value?.ActiveMinutes).Should().Be((null, null, null));
    }

    [Test]
    public void Ranking_FallsBackToTheOpenEndedMinutes()
    {
        var kind = new RecommendationKindInfo { Kind = "open", DisplayName = "o", Group = "Test", OpenEndedActiveMinutes = 60 };

        RecommendationPlanBuilder.ProfitPerActiveMinute(Item("open", "x", oneOff: 6000), kind).Should().Be(100);
    }

    [Test]
    public void Ranking_TreatsNonFiniteMinutesAsUnknown()
    {
        var item = Item("k", "x", oneOff: 100);
        item.Value.ActiveMinutes = double.NaN;

        RecommendationPlanBuilder.ProfitPerActiveMinute(item, Kind("k")).Should().BeNull();
    }

    private static Recommendation Minutes(double? min, double? max, double? expected, DateTime? dueAt = null)
    {
        var item = Item("k", "x", oneOff: 100, dueAt: dueAt);
        item.Value.ActiveMinutesMin = min;
        item.Value.ActiveMinutesMax = max;
        item.Value.ActiveMinutes = expected;
        return item;
    }

    private static ValueEstimate Applied(Recommendation item, RecommendationKindInfo kind = null)
    {
        DurationEstimate.ApplyKindDefaults(item, kind ?? Kind("k", activeMinutes: 2), Now);
        return item.Value;
    }

    [TestCase(4.0, null, null, 4.0, 4.0, 4.0)]
    [TestCase(null, 6.0, null, 6.0, 6.0, 6.0)]
    [TestCase(null, null, 5.0, 5.0, 5.0, 5.0)]
    [TestCase(2.0, 6.0, 99.0, 2.0, 6.0, 4.0)]
    [TestCase(6.0, 2.0, null, 2.0, 6.0, 4.0)]
    public void PartialProviderRanges_BecomeOneConsistentRange(double? min, double? max, double? expected, double wantMin, double wantMax, double wantExpected)
    {
        var value = Applied(Minutes(min, max, expected));

        (value.ActiveMinutesMin, value.ActiveMinutesMax, value.ActiveMinutes).Should().Be((wantMin, wantMax, wantExpected));
    }

    [Test]
    public void ApiMinutes_EqualTheRankingMinutes()
    {
        var item = Minutes(2, 6, null);
        item.Value.OneOffProfit = 400;

        Applied(item);

        RecommendationPlanBuilder.ProfitPerActiveMinute(item, null).Should().Be(400 / item.Value.ActiveMinutes);
    }

    [Test]
    public void NonFiniteProviderMinutes_AreUnknown_SoTheKindDefaultsApply()
    {
        var value = Applied(Minutes(double.NaN, double.PositiveInfinity, double.NaN));

        (value.ActiveMinutesMin, value.ActiveMinutesMax, value.ActiveMinutes).Should().Be((2, 2, 2));
    }

    [Test]
    public void WaitingItems_GetNoDuration_UntilDue()
    {
        var waiting = Item("k", "busy", dueAt: Now.AddMinutes(30));
        var due = Item("k", "ready", dueAt: Now);

        DurationEstimate.ApplyKindDefaults(waiting, Kind("k"), Now);
        DurationEstimate.ApplyKindDefaults(due, Kind("k"), Now);

        waiting.Value.Should().BeNull();
        due.Value.ActiveMinutes.Should().Be(2);
        RecommendationPlanBuilder.ProfitPerActiveMinute(Minutes(null, null, null, Now.AddHours(1)), Kind("k", activeMinutes: 4)).Should().Be(25);
    }

    [Test]
    public async Task RealPassiveKinds_FillKatCollectWithTheSpecifiedRange()
    {
        var provider = new StubProvider(new PassiveSlotProvider().Kinds.ToArray()).Returning(Item("kat", "collect", RecommendationTypes.Collect, dueAt: Now));
        var (engine, _, _, _) = Engine(provider);

        var plan = await engine.GetPlan(Player, default);

        var value = plan.Checklist.Single().Value;
        (value.ActiveMinutesMin, value.ActiveMinutesMax, value.ActiveMinutes).Should().Be((1, 3, 2));
    }

    [Test]
    public void ApplyItemsRange_ScalesWithTheRemainingCount_AndRoundsToWholeMinutes()
    {
        var item = Item("k", "scan");

        DurationEstimate.ApplyItemsRange(item, 4, 0.4, 0.9, 1, 2);

        (item.Value.ActiveMinutesMin, item.Value.ActiveMinutesMax, item.Value.ActiveMinutes).Should().Be((3, 6, 4.5));
    }

    [Test]
    public void ApplyItemsRange_NeverDropsBelowOneMinute_AndKeepsCoinValues()
    {
        var item = Item("k", "scan", coinsPerHour: 1000);

        DurationEstimate.ApplyItemsRange(item, 0, 0.1, 0.2, 0, 0.2);

        (item.Value.ActiveMinutesMin, item.Value.ActiveMinutesMax).Should().Be((1, 1));
        item.Value.CoinsPerHour.Should().Be(1000);
    }

    [Test]
    public void ApplyItemsRange_IgnoresNonFiniteInput()
    {
        var item = Item("k", "scan");

        DurationEstimate.ApplyItemsRange(item, 3, double.NaN, 1, 0, 0);

        item.Value.Should().BeNull();
    }

    [Test]
    public async Task Plan_SortsScansActiveTasksAndCompanions()
    {
        var active = Item("t", "best", RecommendationTypes.ActiveTask);
        var companion = Item("t", "pet", RecommendationTypes.Companion);
        companion.AttachTo = active.Id;
        var provider = new StubProvider(Kind("t")).Returning(
            active, Item("t", "second", RecommendationTypes.ActiveTask), companion, Item("t", "scan", RecommendationTypes.Scan));
        var (engine, _, _, _) = Engine(provider);

        var plan = await engine.GetPlan(Player, default);

        plan.ActiveTask.Id.Should().Be("t:best");
        plan.ActiveTaskAlternatives.Select(i => i.Id).Should().Equal("t:second");
        plan.Companions.Select(i => i.Id).Should().Equal("t:pet");
        plan.Scans.Select(i => i.Id).Should().Equal("t:scan");
        plan.Checklist.Should().BeEmpty();
    }

    [Test]
    public async Task ItemsOfForeignKinds_AreDropped()
    {
        var provider = new StubProvider(Kind("mine")).Returning(Item("mine", "a"), Item("other", "b"));
        var (engine, _, _, _) = Engine(provider);

        var plan = await engine.GetPlan(Player, default);

        plan.Checklist.Select(i => i.Id).Should().Equal("mine:a");
    }

    [Test]
    public void DuplicateKinds_AcrossProviders_AreRejected()
    {
        var act = () => Engine(new StubProvider(Kind("x")), new StubProvider(Kind("x")));
        act.Should().Throw<ArgumentException>();
    }

    [Test]
    public async Task BazaarChangesRefreshOnlySlotAdviceUntilTheProfileChanges()
    {
        var provider = new StubProvider(Kind("task", needsTaskList: true)).Returning(Item("task", "work", RecommendationTypes.ActiveTask));
        var (engine, contexts, _, _) = Engine(provider, new BazaarSlotProvider());
        var state = contexts.States[Player];
        state.BazaarObservedProfileId = state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        var original = await engine.GetPlan(Player, default);
        original.Scans.Should().ContainSingle(i => i.Id == BazaarSlotProvider.ScanId);
        state.BazaarObservedAt = Now.AddSeconds(-4);
        var fresh = await engine.GetPlanWithin(Player, state, TimeSpan.Zero, default);
        fresh.Scans.Should().BeEmpty();
        fresh.Checklist.Single().Title.Should().Contain("21");
        state.BazaarOffers.Add(new() { ItemTag = "COAL", Created = Now });
        state.ExtractedInfo.ObservedBazaarOrderLimit = 14;
        var limited = await engine.GetPlan(Player, default);
        limited.Checklist.Should().Contain(i => i.Id == BazaarSlotProvider.UpgradeId);
        limited.Checklist.Single(i => i.Id == BazaarSlotProvider.FillId).Title.Should().Contain("13");
        state.ExtractedInfo.BazaarOrderLimitPending = 21;
        var pending = await engine.GetPlan(Player, default);
        pending.Checklist.Should().NotContain(i => i.Id == BazaarSlotProvider.UpgradeId);
        pending.ActiveTask.Id.Should().Be("task:work");
        original.Scans.Should().ContainSingle("refresh must not mutate the cached plan");
        provider.Runs.Should().Be(1);
        state.DataReceivedAt[Services.ReceivedAtGuard.ProfileSwitch] = Now;
        await engine.GetPlan(Player, default);
        provider.Runs.Should().Be(2);
    }

    [Test]
    public async Task ManageAuctionsReading_RefreshesAuctionAdviceWithoutRebuildingTheTaskList()
    {
        var provider = new StubProvider(Kind("task", needsTaskList: true)).Returning(Item("task", "work", RecommendationTypes.ActiveTask));
        var (engine, contexts, _, _) = Engine(provider, new AuctionSlotsProvider());
        var state = contexts.States[Player];
        var profile = state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        var original = await engine.GetPlan(Player, default);
        original.Scans.Should().ContainSingle(i => i.Id == AuctionSlotsProvider.ScanId);

        state.ExtractedInfo.AuctionSlots[profile] = new AuctionSlotsReading { Active = 2, SeenAt = Now };
        var opened = await engine.GetPlanWithin(Player, state, TimeSpan.Zero, default);

        opened.Scans.Should().BeEmpty();
        opened.Checklist.Should().ContainSingle(i => i.Id == AuctionSlotsProvider.ListId);
        opened.ActiveTask.Id.Should().Be("task:work");
        provider.Runs.Should().Be(1);
        original.Scans.Should().ContainSingle(i => i.Id == AuctionSlotsProvider.ScanId);
    }

    /// <summary>Task values include the bonuses of the events running now: a plan from before an event ended must not be reused.</summary>
    [Test]
    public async Task PlanCache_IsNotReused_OnceTheRunningEventsChange()
    {
        var provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        var (engine, contexts, _, _) = Engine(provider);
        contexts.EventFingerprint = "active:spooky_festival;unknown:";

        await engine.GetPlan(Player, default);
        contexts.EventFingerprint = "active:;unknown:";
        await engine.GetPlan(Player, default);

        provider.Runs.Should().Be(2);
    }

    /// <summary>The stale-while-revalidate fallback lends task values: not those of a plan made while another event ran.</summary>
    [Test]
    public async Task LatestPlan_IsNotBorrowed_ByAContextOfOtherRunningEvents()
    {
        var provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        var (engine, contexts, _, _) = Engine(provider);
        contexts.EventFingerprint = "active:spooky_festival;unknown:";
        await engine.GetPlan(Player, default);
        var sameEvents = await contexts.Create(Player, null, default);
        contexts.EventFingerprint = "active:;unknown:";
        var eventEnded = await contexts.Create(Player, null, default);

        engine.LatestPlan(sameEvents, TimeSpan.FromMinutes(10)).Should().NotBeNull();
        engine.LatestPlan(eventEnded, TimeSpan.FromMinutes(10)).Should().BeNull();
    }

    [Test]
    public async Task PlanCache_ReusesThePlan_AndAPreferenceWriteInvalidatesIt()
    {
        var provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        var (engine, _, _, _) = Engine(provider);

        await engine.GetPlan(Player, default);
        await engine.GetPlan(Player, default);
        provider.Runs.Should().Be(1, "the second call is served from the plan cache");

        await engine.SetPreference(Player, Uuid, "forge", "forge:fill", false, Now.AddMinutes(30));
        var plan = await engine.GetPlan(Player, default);

        provider.Runs.Should().Be(2, "a preference write invalidates the cached plan");
        plan.Suppressed.Should().ContainSingle(s => s.ItemId == "forge:fill");
    }

    [Test]
    public async Task PlanCache_PreferenceWrittenElsewhere_ChangesTheFingerprint()
    {
        var provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        var (engine, _, prefs, _) = Engine(provider);

        await engine.GetPlan(Player, default);
        // written by another pod: this engine's cache was not told
        await prefs.Set(Uuid, "forge", "", true, null);
        var plan = await engine.GetPlan(Player, default);

        plan.Checklist.Should().BeEmpty();
        plan.Suppressed.Should().ContainSingle(s => s.Kind == "forge");
    }

    [Test]
    public async Task PlanCache_Expires()
    {
        var provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        var (engine, _, _, time) = Engine(provider);

        await engine.GetPlan(Player, default);
        time.Advance(engine.PlanCacheDuration + TimeSpan.FromSeconds(1));
        engine.CachedPlan(Player).Should().BeNull();
        await engine.GetPlan(Player, default);

        provider.Runs.Should().Be(2);
    }

    [Test]
    public async Task ConcurrentCallers_ShareOneBuild()
    {
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        var provider = new StubProvider(Kind("forge")) { Body = (_, _) => release.Task };
        var (engine, _, _, _) = Engine(provider);

        var first = engine.GetPlan(Player, default);
        var second = engine.GetPlan(Player, default);
        release.SetResult([Item("forge", "fill")]);
        await Task.WhenAll(first, second);

        provider.Runs.Should().Be(1);
    }

    [Test]
    public async Task EvaluateProviderOf_RunsOnlyTheOwningProvider_OnceForAllItsKinds()
    {
        var a = new StubProvider(Kind("a")).Returning(Item("a", "x"));
        var b = new StubProvider(Kind("b"), Kind("c")).Returning(Item("b", "y"), Item("c", "z"));
        var (engine, _, _, _) = Engine(a, b);

        var evaluation = await engine.EvaluateProviderOf(Context(State()), "b", TimeSpan.FromSeconds(5), default);

        evaluation.Ok.Should().BeTrue();
        evaluation.Items.Select(i => i.Id).Should().Equal("b:y", "c:z");
        a.Runs.Should().Be(0);
        b.Runs.Should().Be(1);
    }

    [Test]
    public async Task TimedOutProvider_IsCancelled()
    {
        var cancelled = new TaskCompletionSource<bool>();
        var provider = new StubProvider(Kind("slow"))
        {
            Body = async (_, ct) =>
            {
                ct.Register(() => cancelled.TrySetResult(true));
                await Task.Delay(Timeout.Infinite, ct);
                return [];
            }
        };
        var (engine, _, _, _) = Engine(provider);
        engine.ProviderTimeout = TimeSpan.FromMilliseconds(100);

        var plan = await engine.GetPlan(Player, default);

        plan.ProviderStatus.Single().State.Should().Be(ProviderStates.Timeout);
        (await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue("the provider's token must fire on timeout");
    }

    [Test]
    public async Task OnlyOneFullBuildPerPlayer_RunsAtATime()
    {
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        var provider = new StubProvider(Kind("forge"));
        provider.Body = (_, _) => provider.Runs == 1 ? release.Task : Task.FromResult<IReadOnlyList<Recommendation>>([Item("forge", "new")]);
        var (engine, _, prefs, _) = Engine(provider);

        var first = engine.GetPlan(Player, default);
        for (var i = 0; i < 200 && provider.Runs == 0; i++)
            await Task.Delay(10); // the first build is running
        await prefs.Set(Uuid, "forge", "forge:old", true, null); // a write on another pod: new fingerprint
        var second = engine.GetPlan(Player, default);
        await Task.Delay(200);

        provider.Runs.Should().Be(1, "the replacement waits for the running build");
        release.SetResult([Item("forge", "old")]);
        (await second).Checklist.Select(i => i.Id).Should().Equal("forge:new");
        await first;
        provider.Runs.Should().Be(2);
    }

    [Test]
    public async Task LocalPreferenceWrite_DuringABuild_DoesNotStartASecondOne()
    {
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        var provider = new StubProvider(Kind("forge"));
        provider.Body = (_, _) => provider.Runs == 1 ? release.Task : Task.FromResult<IReadOnlyList<Recommendation>>([Item("forge", "new")]);
        var (engine, _, _, _) = Engine(provider);

        var first = engine.GetPlan(Player, default);
        for (var i = 0; i < 200 && provider.Runs == 0; i++)
            await Task.Delay(10);
        await engine.SetPreference(Player, Uuid, "forge", "forge:old", true, null);
        var second = engine.GetPlan(Player, default);
        await Task.Delay(200);

        provider.Runs.Should().Be(1, "invalidating keeps the entry, so the replacement waits for the running build");
        release.SetResult([Item("forge", "old")]);
        await Task.WhenAll(first, second);
        provider.Runs.Should().Be(2);
    }

    [Test]
    public async Task FaultedBuild_IsEvicted_SoTheNextCallBuildsAgain()
    {
        var provider = new BreakableProvider();
        var (engine, _, _, _) = Engine(provider);
        provider.Broken = true;

        var act = () => engine.GetPlan(Player, default);

        await act.Should().ThrowAsync<InvalidOperationException>();
        engine.IsCached(Player).Should().BeFalse();
        provider.Broken = false;
        (await engine.GetPlan(Player, default)).ProviderStatus.Should().ContainSingle(s => s.State == ProviderStates.Ok);
    }

    /// <summary>A provider whose kinds become unreadable, which faults the whole plan build.</summary>
    private sealed class BreakableProvider : IRecommendationProvider
    {
        private readonly IReadOnlyList<RecommendationKindInfo> kinds = [Kind("forge")];
        public bool Broken;
        public IReadOnlyList<RecommendationKindInfo> Kinds => Broken ? throw new InvalidOperationException("broken") : kinds;
        public Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<Recommendation>>([]);
    }

    [Test]
    public async Task LatestPlan_IsServedOnlyUpToTheGivenAge()
    {
        var provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        var (engine, _, _, time) = Engine(provider);
        await engine.GetPlan(Player, default);

        time.Advance(TimeSpan.FromMinutes(9));
        engine.LatestPlan(Player, TimeSpan.FromMinutes(10)).Should().NotBeNull();
        time.Advance(TimeSpan.FromMinutes(2));
        engine.LatestPlan(Player, TimeSpan.FromMinutes(10)).Should().BeNull();
    }

    [Test]
    public void ApplyPreferences_DropsHiddenItems_AndPromotesTheNextActiveTask()
    {
        var (engine, _, _, _) = Engine(new StubProvider(Kind("a"), Kind("t")));
        var plan = new RecommendationPlan
        {
            Checklist = [Item("a", "x"), Item("a", "y")],
            ActiveTask = Item("t", "best", RecommendationTypes.ActiveTask),
            ActiveTaskAlternatives = [Item("t", "second", RecommendationTypes.ActiveTask)]
        };
        var prefs = new RecommendationPreferences();
        prefs.Entries.Add(new RecommendationPreference { Kind = "a", ItemId = "a:x", SnoozedUntil = Now.AddHours(1) });
        prefs.Entries.Add(new RecommendationPreference { Kind = "t", ItemId = "t:best", Disabled = true });

        var visible = engine.ApplyPreferences(plan, Context(State(), prefs: prefs));

        visible.Checklist.Select(i => i.Id).Should().Equal("a:y");
        visible.ActiveTask.Id.Should().Be("t:second");
        visible.ActiveTaskAlternatives.Should().BeEmpty();
        plan.Checklist.Should().HaveCount(2, "the cached plan itself is not changed");
    }

    [Test]
    public void ApplyPreferences_PromotedActiveTask_DoesNotKeepTheCompanionOfTheHiddenOne()
    {
        var (engine, _, _, _) = Engine(new StubProvider(Kind("t")));
        var best = Item("t", "best", RecommendationTypes.ActiveTask);
        var companion = Item("t", "pet", RecommendationTypes.Companion);
        companion.AttachTo = best.Id;
        var plan = new RecommendationPlan
        {
            ActiveTask = best, ActiveTaskAlternatives = [Item("t", "second", RecommendationTypes.ActiveTask)], Companions = [companion]
        };
        var prefs = new RecommendationPreferences();
        prefs.Entries.Add(new RecommendationPreference { Kind = "t", ItemId = "t:best", Disabled = true });

        engine.ApplyPreferences(plan, Context(State(), prefs: prefs)).Companions.Should().BeEmpty();
        engine.ApplyPreferences(plan, Context(State())).Companions.Should().ContainSingle();
    }

    [Test]
    public async Task PreferenceWrite_DropsTheLastKnownCopy()
    {
        var provider = new StubProvider(Kind("kat")).Returning(Item("kat", "start"));
        var (engine, _, prefs, _) = Engine(provider);
        await engine.SetPreference(Player, Uuid, "kat", "", true, null);
        await engine.GetPlan(Player, default); // remembers the disable

        await engine.ClearPreference(Player, Uuid, "kat", null);
        prefs.Failing = true;
        var duringOutage = await engine.GetPlan(Player, default);

        duringOutage.Checklist.Select(i => i.Id).Should().Equal(["kat:start"], "the copy from before the clear is outdated");
    }

    [Test]
    public async Task EvaluateWithoutTasks_UsesTheShortFocusTimeout()
    {
        var hanging = new StubProvider(Kind("slow")) { Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task };
        var (engine, _, _, _) = Engine(hanging);
        engine.FocusProviderTimeout = TimeSpan.FromMilliseconds(100);

        var watch = Stopwatch.StartNew();
        var plan = await engine.EvaluateWithoutTasks(Context(State()), default);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2), "the 20 s provider timeout does not apply here");
        plan.ProviderStatus.Single().State.Should().Be(ProviderStates.Timeout);
    }

    [Test]
    public async Task PlanCache_AgeCountsFromCompletion_NotFromBuildStart()
    {
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        var provider = new StubProvider(Kind("forge")) { Body = (_, _) => release.Task };
        var (engine, _, _, time) = Engine(provider);

        var building = engine.GetPlan(Player, default);
        time.Advance(engine.PlanCacheDuration + TimeSpan.FromSeconds(10)); // a slow build
        release.SetResult([Item("forge", "fill")]);
        await building;
        time.Advance(TimeSpan.FromSeconds(10));
        provider.Body = (_, _) => Task.FromResult<IReadOnlyList<Recommendation>>([]);

        var plan = await engine.GetPlan(Player, default);

        provider.Runs.Should().Be(1, "the plan finished 10 s ago and is still fresh");
        plan.Checklist.Select(i => i.Id).Should().Equal("forge:fill");
    }

    [Test]
    public async Task PlanFromNullState_IsNotCached()
    {
        var provider = new StubProvider(Kind("forge")).Returning(Item("forge", "scan", RecommendationTypes.Scan));
        var (engine, contexts, _, _) = Engine(provider);
        contexts.States.Remove(Player); // the state read timed out or there is none

        await engine.GetPlan(Player, default);
        await engine.GetPlan(Player, default);

        provider.Runs.Should().Be(2);
        engine.IsCached(Player).Should().BeFalse();
    }

    [Test]
    public async Task PlanFromEmptyUuid_IsNotCached()
    {
        var provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        var (engine, contexts, _, _) = Engine(provider);
        contexts.States[Player] = State(Guid.Empty);

        await engine.GetPlan(Player, default);
        await engine.GetPlan(Player, default);

        provider.Runs.Should().Be(2);
    }

    [Test]
    public async Task PreferenceOutage_UsesTheLastKnownCopy_AndDoesNotCache()
    {
        var provider = new StubProvider(Kind("kat")).Returning(Item("kat", "start"));
        var (engine, _, prefs, time) = Engine(provider);
        await engine.SetPreference(Player, Uuid, "kat", "", true, null);
        await engine.GetPlan(Player, default); // reads, and remembers, the disable

        prefs.Failing = true;
        engine.Invalidate(Player);
        var duringOutage = await engine.GetPlan(Player, default);
        var again = await engine.GetPlan(Player, default);

        duringOutage.Checklist.Should().BeEmpty("the last known copy still hides the disabled kind");
        duringOutage.Suppressed.Should().ContainSingle(s => s.Kind == "kat");
        again.Should().NotBeSameAs(duringOutage, "a plan from degraded preferences is not cached");

        time.Advance(RecommendationPreferenceReader.LastKnownLifetime + TimeSpan.FromMinutes(1));
        var afterLifetime = await engine.GetPlan(Player, default);
        afterLifetime.Checklist.Select(i => i.Id).Should().Equal(["kat:start"], "after the lifetime the reader fails open without preferences");
    }

    [Test]
    public void Rank_PutsDueChecklistItemsFirst_AndKeepsOtherTypesInOrder()
    {
        var (engine, _, _, _) = Engine(new StubProvider(Kind("a"), Kind("t")));
        var items = new[]
        {
            Item("t", "best", RecommendationTypes.ActiveTask), Item("t", "second", RecommendationTypes.ActiveTask),
            Item("a", "later", dueAt: Now.AddHours(1)), Item("a", "now")
        };

        engine.Rank(items, Now).Select(i => i.Id).Should().Equal("a:now", "a:later", "t:best", "t:second");
    }

    // ── /cofl op answered "unavailable" on a cold plan (7–9 s against the mod's 9 s): the plan GET is bounded ──

    [Test]
    public async Task GetPlanWithin_SlowTaskList_AnswersTheChecklistNow_WithTheTaskListPending()
    {
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        var slots = new StubProvider(Kind("forge")).Returning(Item("forge", "collect", RecommendationTypes.Collect));
        var tasks = new StubProvider(Kind("task", needsTaskList: true)) { Body = (_, _) => release.Task };
        var (engine, _, _, _) = Engine(slots, tasks);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var partial = await engine.GetPlanWithin(Player, null, TimeSpan.FromMilliseconds(100), default);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        partial.Checklist.Select(i => i.Id).Should().Equal("forge:collect");
        partial.ActiveTask.Should().BeNull();
        partial.ProviderStatus.Single(s => s.Kinds.Contains("task")).State.Should().Be(ProviderStates.Pending);

        release.SetResult([Item("task", "mithril", RecommendationTypes.ActiveTask, coinsPerHour: 1_000_000)]);
        var full = await engine.GetPlanWithin(Player, null, TimeSpan.FromSeconds(2), default);

        full.ActiveTask.Id.Should().Be("task:mithril");
        full.ProviderStatus.Should().OnlyContain(s => s.State == ProviderStates.Ok);
        tasks.Runs.Should().Be(1, "the second call got the build the first one started");
    }

    [Test]
    public async Task GetPlanWithin_FastBuild_IsTheFullPlan()
    {
        var tasks = new StubProvider(Kind("task", needsTaskList: true)).Returning(Item("task", "gold", RecommendationTypes.ActiveTask));
        var (engine, _, _, _) = Engine(tasks);

        var plan = await engine.GetPlanWithin(Player, null, TimeSpan.FromSeconds(5), default);

        plan.ActiveTask.Id.Should().Be("task:gold");
    }

    [Test]
    public async Task GetPlanWithin_FullPlanFinishesDuringQuickEvaluation_KeepsTheConfirmedSlot()
    {
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        var slots = new StubProvider(Kind("forge"));
        var tasks = new StubProvider(Kind("task", needsTaskList: true)) { Body = (_, _) => release.Task };
        var (engine, _, _, _) = Engine(slots, tasks);
        slots.Body = async (ctx, ct) =>
        {
            if (!ctx.HasTasks)
            {
                release.SetResult([]);
                await engine.GetPlan(Player, ct);
            }
            return [Item("forge", "fill")];
        };

        var plan = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default, reportRefresh: true);

        plan.Checklist.Select(i => i.Id).Should().Equal("forge:fill");
        plan.ProviderStatus.Should().OnlyContain(s => s.State == ProviderStates.Ok);
    }

    [TestCase("kat", "start", false)]
    [TestCase("forge", "fill", true)]
    public async Task QuickPlan_WaitsForAnUncheckedPurchase(string kind, string action, bool hadPlaceholder)
    {
        var slots = new StubProvider(Kind(kind)).Returning(hadPlaceholder ? [Item(kind, action)] : []);
        var tasks = new StubProvider(Kind("task", needsTaskList: true)).Returning();
        var (engine, _, _, time) = Engine(slots, tasks);
        await engine.GetPlan(Player, default);
        time.Advance(engine.PlanCacheDuration + TimeSpan.FromSeconds(1));
        slots.Returning(Item(kind, action));
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        tasks.Body = (_, _) => release.Task;

        var quick = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default);
        release.SetResult([]);

        quick.Checklist.Should().BeEmpty();
        quick.ProviderStatus.Should().Contain(s => s.State == ProviderStates.Pending);
    }

    [Test]
    public async Task ALastPlanOfTheSameProfile_IsServedComplete_WhileTheRefinedBuildRunsInTheBackground()
    {
        var slots = new StubProvider(Kind("forge")).Returning(Item("forge", "fill", oneOff: 50_000));
        var tasks = new StubProvider(Kind("task", needsTaskList: true)).Returning(Item("task", "mithril", RecommendationTypes.ActiveTask));
        var (engine, _, _, time) = Engine(slots, tasks);
        await engine.GetPlan(Player, default);
        time.Advance(engine.PlanCacheDuration + TimeSpan.FromSeconds(1));
        slots.Returning(Item("forge", "fill")); // the focus scope has no task value
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        tasks.Body = (_, _) => release.Task;

        var stale = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default);

        stale.Checklist.Single().Value.OneOffProfit.Should().Be(50_000);
        stale.ActiveTask.Id.Should().Be("task:mithril");
        stale.ProviderStatus.Should().NotContain(s => s.State == ProviderStates.Pending, "nothing is left to calculate for the chat view");
        stale.ProviderStatus.Single(s => s.Kinds.Contains("task")).State.Should().Be(ProviderStates.Ok);
        var web = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default, reportRefresh: true);
        web.ActiveTask.Id.Should().Be("task:mithril");
        web.ProviderStatus.Single(s => s.Kinds.Contains("task")).State.Should().Be(ProviderStates.Pending);
        tasks.Runs.Should().Be(2, "the refined build started in the background");

        release.SetResult([Item("task", "gold", RecommendationTypes.ActiveTask)]);
        (await engine.GetPlanWithin(Player, null, TimeSpan.FromSeconds(2), default)).ActiveTask.Id.Should().Be("task:gold");
    }

    private static Recommendation InvestmentItem(string kind, string suffix, double paybackHours)
    {
        var item = Item(kind, suffix, RecommendationTypes.Investment, coinsPerHour: 100);
        item.Value.PaybackHours = paybackHours;
        return item;
    }

    [Test]
    public async Task QuickPlan_KeepsTheFreshInvestments_AndBorrowsOnlyTheTaskListKindsFromTheLastPlan()
    {
        // regression: the quick plan copied the whole investment list of the last plan, discarding fresh minion/greenhouse results
        var minions = new StubProvider(Kind("minion_setup")).Returning(InvestmentItem("minion_setup", "old", 100),
            Item("minion_setup", "old_scan", RecommendationTypes.Scan));
        var upgrades = new StubProvider(Kind("upgrade_stat", needsTaskList: true));
        var (engine, _, _, time) = Engine(minions, upgrades);
        await engine.SetPreference(Player, Uuid, "upgrade_stat", "upgrade_stat:hidden", false, Now.AddMinutes(30));
        upgrades.Returning(InvestmentItem("upgrade_stat", "mid", 50), InvestmentItem("upgrade_stat", "hidden", 25),
            Item("upgrade_stat", "scan", RecommendationTypes.Scan));
        await engine.GetPlan(Player, default);
        time.Advance(engine.PlanCacheDuration + TimeSpan.FromSeconds(1));
        minions.Returning(InvestmentItem("minion_setup", "new", 10), Item("minion_setup", "new_scan", RecommendationTypes.Scan));
        upgrades.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;

        var quick = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default);

        quick.Investments.Select(i => i.Id).Should().Equal("minion_setup:new", "upgrade_stat:mid");
        quick.Scans.Select(i => i.Id).Should().Equal("minion_setup:new_scan", "upgrade_stat:scan");
        quick.Suppressed.Should().ContainSingle(i => i.ItemId == "upgrade_stat:hidden");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task SnoozeOrRetryAfterFailure_KeepsChatWaitingForTheReplacement(bool snooze)
    {
        var tasks = new StubProvider(Kind("task", needsTaskList: true)).Returning(Item("task", "mine", RecommendationTypes.ActiveTask));
        if (!snooze)
            tasks.Body = (_, _) => throw new InvalidOperationException("temporary failure");
        var (engine, _, _, time) = Engine(tasks);
        await engine.GetPlan(Player, default);
        if (snooze)
            await engine.SetPreference(Player, Uuid, "task", "task:mine", false, Now.AddMinutes(30));
        else
            time.Advance(engine.PlanCacheDuration + TimeSpan.FromSeconds(1));
        var release = new TaskCompletionSource<IReadOnlyList<Recommendation>>();
        tasks.Body = (_, _) => release.Task;

        var quick = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default);
        release.SetResult([Item("task", "fish", RecommendationTypes.ActiveTask)]);
        quick.ActiveTask.Should().BeNull();
        quick.ProviderStatus.Single().State.Should().Be(ProviderStates.Pending);
        (await engine.GetPlan(Player, default)).ActiveTask.Id.Should().Be("task:fish");
    }

    [Test]
    public async Task DegradedContext_WithoutALastPlan_SkipsTheTaskList_InsteadOfPendingForever()
    {
        // regression: a preference outage answered "pending" on every read, though no build can finish for it
        var slots = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        var tasks = new StubProvider(Kind("task", needsTaskList: true)).Returning(Item("task", "mithril", RecommendationTypes.ActiveTask));
        var (engine, _, prefs, _) = Engine(slots, tasks);
        prefs.Failing = true;

        var plan = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default);

        plan.ProviderStatus.Single(s => s.Kinds.Contains("task")).State.Should().Be(ProviderStates.Skipped);
        plan.Checklist.Select(i => i.Id).Should().Equal("forge:fill");
        tasks.Runs.Should().Be(0, "a degraded context never runs the task list inside a request");
    }

    [Test]
    public async Task DegradedContext_WithALastPlan_IsServedCompleteFromIt()
    {
        var slots = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        var tasks = new StubProvider(Kind("task", needsTaskList: true)).Returning(Item("task", "mithril", RecommendationTypes.ActiveTask));
        var (engine, _, prefs, _) = Engine(slots, tasks);
        await engine.GetPlan(Player, default);
        prefs.Failing = true;

        var plan = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default);

        plan.ActiveTask.Id.Should().Be("task:mithril");
        plan.ProviderStatus.Should().NotContain(s => s.State == ProviderStates.Pending);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Plan_AfterAProfileOrNameOwnerChange_NeverReusesThePreviousPlan(bool newOwner)
    {
        var slots = new StubProvider(Kind("forge")).Returning(Item("forge", "fill", oneOff: 50_000));
        var tasks = new StubProvider(Kind("task", needsTaskList: true)).Returning(Item("task", "mithril", RecommendationTypes.ActiveTask));
        var (engine, contexts, _, _) = Engine(slots, tasks);
        await engine.GetPlan(Player, default);
        if (newOwner)
            contexts.States[Player] = State(Guid.NewGuid()); // same name, neither profile known
        else
            contexts.States[Player].ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        slots.Returning(Item("forge", "fill"));
        tasks.Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task;

        var partial = await engine.GetPlanWithin(Player, null, TimeSpan.Zero, default);

        partial.ActiveTask.Should().BeNull("the active task was ranked for the other profile");
        TaskValues.HasCoinValue(partial.Checklist.Single()).Should().BeFalse();
        partial.ProviderStatus.Single(s => s.Kinds.Contains("task")).State.Should().Be(ProviderStates.Pending);
    }
}
