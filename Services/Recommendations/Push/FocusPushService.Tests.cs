using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using StackExchange.Redis;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations.Push;

/// <summary>Records what would be published; answers with a configurable subscriber count.</summary>
internal sealed class RecordingPublisher(bool enabled = true) : IModUserPublisher
{
    public ConcurrentQueue<(string UserId, Guid Uuid, long Revision)> Published { get; } = new();
    public long? Receivers { get; set; } = 1;
    public bool Enabled => enabled;

    public Task<long?> PublishFocusChanged(string userId, Guid minecraftUuid, long revision)
    {
        Published.Enqueue((userId, minecraftUuid, revision));
        return Task.FromResult(Receivers);
    }
}

/// <summary>Counts the "is the session active" reads.</summary>
internal sealed class CountingSessionStore(IFocusSessionStore inner) : IFocusSessionStore
{
    public int LastReads;
    /// <summary>When set, "is the session active" throws (state Redis down).</summary>
    public bool Failing;
    /// <summary>When set, "is the session active" waits for it (a slow state Redis).</summary>
    public TaskCompletionSource ReadGate;
    public Task<FocusPinState> GetPin(Guid playerUuid) => inner.GetPin(playerUuid);
    public Task<FocusSessionView> GetSession(Guid playerUuid) => inner.GetSession(playerUuid);
    public Task SetPin(Guid playerUuid, FocusPinState pin) => inner.SetPin(playerUuid, pin);
    public Task<FocusStampResult> Stamp(Guid playerUuid, FocusStampRequest request) => inner.Stamp(playerUuid, request);
    public Task<DateTime?> LastRead(Guid playerUuid)
    {
        Interlocked.Increment(ref LastReads);
        if (Failing)
            return Task.FromException<DateTime?>(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "state redis down"));
        return ReadGate == null ? inner.LastRead(playerUuid) : Gated(playerUuid);
    }

    private async Task<DateTime?> Gated(Guid playerUuid)
    {
        await ReadGate.Task;
        return await inner.LastRead(playerUuid);
    }
    public Task<string> GetSnapshot(Guid playerUuid) => inner.GetSnapshot(playerUuid);
    public Task ForgetSnapshot(Guid playerUuid) => inner.ForgetSnapshot(playerUuid);
    public Task Delete(Guid playerUuid, string playerName = null) => inner.Delete(playerUuid, playerName);
    public Task<Guid?> FindPlayer(string playerName) => inner.FindPlayer(playerName);
    public Task<StoredFocus> GetStored(Guid playerUuid) => inner.GetStored(playerUuid);
}

public class FocusPushServiceTests
{
    private StubProvider slots;
    private RecommendationFocusService focus;
    private FakeContextFactory contexts;
    private ManualTimeProvider time;
    private CountingSessionStore sessions;
    private RecordingPublisher publisher;
    private FocusPushService push;

    [SetUp]
    public void SetUp()
    {
        slots = new StubProvider(Kind("forge")).Returning(Item("forge", "collect", RecommendationTypes.Collect));
        (var engine, contexts, _, time) = Engine(slots);
        sessions = new CountingSessionStore(new InMemoryFocusSessionStore());
        focus = new RecommendationFocusService(engine, contexts, sessions);
        publisher = new RecordingPublisher();
        push = Create(publisher);
    }

    private FocusPushService Create(IModUserPublisher with, Microsoft.Extensions.Logging.ILogger<FocusPushService> log = null)
        => new(focus, sessions, with, time, log ?? NullLogger<FocusPushService>.Instance)
    {
        DebounceDelay = TimeSpan.FromMilliseconds(20)
    };

    private StateObject Live => contexts.States[Player];

    private static UpdateMessage Update(string userId = "user-1") => new() { Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = Player, UserId = userId };

    /// <summary>The mod shows the advisor: its focus GET created the session.</summary>
    private Task<FocusSnapshot> ModReads() => focus.Get(Player, default);

    private void StepDone()
    {
        var done = Item("forge", "collect", RecommendationTypes.Collect);
        done.Steps = [new GuideStep { Text = "Open the Forge", Status = GuideStepStatus.Done }];
        slots.Returning(done);
        Live.MarkApplied(Now);
    }

    [Test]
    public async Task BurstOfUpdates_IsOneEvaluation_AndOnePublishOfTheNewRevision()
    {
        var shown = await ModReads();
        StepDone();

        for (var i = 0; i < 5; i++)
            push.OnApplied(Update(), Live);
        await push.Drain();

        publisher.Published.Should().Equal([("user-1", Uuid, shown.Revision + 1)]);
        sessions.LastReads.Should().Be(1, "the burst coalesced into one run");
        (await focus.Get(Player, default)).Revision.Should().Be(shown.Revision + 1);
    }

    [Test]
    public async Task UpdateWithoutAVisibleChange_PublishesNothing()
    {
        await ModReads();
        Live.MarkApplied(Now);

        push.OnApplied(Update(), Live);
        await push.Drain();

        publisher.Published.Should().BeEmpty();
    }

    [Test]
    public async Task UnchangedFocusThatAsksForARefresh_IsEvaluatedAgainWhenItIsDue()
    {
        var throttled = Item("forge", "collect", RecommendationTypes.Collect);
        throttled.RefreshAt = Now.AddMilliseconds(150);
        slots.Returning(throttled);
        await ModReads();
        Live.MarkApplied(Now);

        push.OnApplied(Update(), Live);
        await push.Drain();
        sessions.LastReads.Should().Be(1);
        time.Advance(TimeSpan.FromMilliseconds(200));

        for (var i = 0; i < 100 && sessions.LastReads < 2; i++)
            await Task.Delay(50);
        await push.Drain();

        sessions.LastReads.Should().Be(2, "no later update would re-run the throttled read, the mod only learns the refresh time from a changed focus");
    }

    [Test]
    public async Task RefreshFarBeyondTheActiveWindow_PlansNoRecheck_SoNoStateCopyIsHeldForDays()
    {
        var forge = Item("forge", "collect", RecommendationTypes.Collect);
        forge.RefreshAt = Now.AddDays(2);
        slots.Returning(forge);
        await ModReads();
        Live.MarkApplied(Now);

        push.OnApplied(Update(), Live);
        await push.Drain();

        sessions.LastReads.Should().Be(1);
        push.RecheckCount.Should().Be(0, "a recheck holds the state copy, one days ahead would keep an evicted state alive");
    }

    [Test]
    public async Task UpdatesWithoutUserId_AndTheAnonymousState_NeverPush()
    {
        await ModReads();
        StepDone();
        var anonymous = new StateObject { PlayerId = StateObject.AnonymousId, McInfo = new McInfo { Uuid = Uuid } };

        push.OnApplied(Update(userId: null), Live);
        push.OnApplied(Update(userId: " "), Live);
        push.OnApplied(Update(), anonymous);
        push.OnApplied(Update(), new StateObject { PlayerId = Player }); // no uuid
        await push.Drain();

        sessions.LastReads.Should().Be(0);
        publisher.Published.Should().BeEmpty();
    }

    [Test]
    public async Task PlayerWithoutASession_IsCheckedOnce_ThenRememberedBriefly()
    {
        push.OnApplied(Update(), Live);
        await push.Drain();
        for (var i = 0; i < 3; i++)
            push.OnApplied(Update(), Live);
        await push.Drain();

        sessions.LastReads.Should().Be(1);

        time.Advance(push.InactiveCacheFor + TimeSpan.FromSeconds(1));
        push.OnApplied(Update(), Live);
        await push.Drain();
        sessions.LastReads.Should().Be(2);
        publisher.Published.Should().BeEmpty();
    }

    private static StateObject Other(int i) => new() { PlayerId = $"player{i}", McInfo = new McInfo { Uuid = Guid.NewGuid() } };

    [Test]
    public async Task AFailedSessionCheck_CountsAsInactiveForAMinute_AndLogsOncePerStreak()
    {
        // regression: during a state Redis outage every update of every player read Redis and logged a stack trace
        var log = new WarningCounter<FocusPushService>();
        var service = Create(publisher, log);
        sessions.Failing = true;
        var players = Enumerable.Range(0, 5).Select(Other).ToList();

        players.ForEach(p => service.OnApplied(Update(), p));
        await service.Drain();
        time.Advance(TimeSpan.FromSeconds(30));
        players.ForEach(p => service.OnApplied(Update(), p));
        await service.Drain();

        sessions.LastReads.Should().Be(5, "a failed check counts as inactive for a minute");
        log.Warnings.Should().Be(1);
    }

    [Test]
    public async Task InactiveEntries_AreSweptAtMostOncePerWindow()
    {
        push.OnApplied(Update(), Other(1));
        await push.Drain();
        time.Advance(TimeSpan.FromSeconds(10));
        push.OnApplied(Update(), Other(2));
        await push.Drain();
        push.Sweeps.Should().Be(1, "inserts within the window do not scan the cache");

        time.Advance(push.InactiveCacheFor + TimeSpan.FromSeconds(1));
        push.OnApplied(Update(), Other(3));
        await push.Drain();

        push.Sweeps.Should().Be(2);
        push.InactiveCount.Should().Be(1, "both expired players were dropped");
    }

    [Test]
    public void NoSession_IsRememberedForAMinute()
        => push.InactiveCacheFor.Should().Be(TimeSpan.FromSeconds(60), "one state Redis read per minute per logged-in player without the advisor");

    [Test]
    public async Task UpdatesDuringTheFirstSessionCheck_DoNotReadItASecondTime()
    {
        // regression: updates arriving while the check ran marked the run dirty and the follow-up read again
        sessions.ReadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        push.OnApplied(Update(), Live);
        await WaitFor(() => sessions.LastReads == 1);

        for (var i = 0; i < 3; i++)
            push.OnApplied(Update(), Live);
        sessions.ReadGate.SetResult();
        await push.Drain();

        sessions.LastReads.Should().Be(1);
    }

    [Test]
    public async Task APublishThatWasNotSent_DoesNotPauseThePlayer()
    {
        await ModReads();
        publisher.Receivers = null;
        StepDone();
        push.OnApplied(Update(), Live);
        await push.Drain();

        publisher.Receivers = 1;
        slots.Returning(Item("forge", "fill"));
        push.OnApplied(Update(), Live);
        await push.Drain();

        sessions.LastReads.Should().Be(2, "an events Redis outage is not a missing listener");
        publisher.Published.Should().HaveCount(2);
    }

    [Test]
    public async Task Disposing_CancelsAWaitingRun_AndSchedulesNothingAfterwards()
    {
        await ModReads();
        StepDone();
        push.DebounceDelay = TimeSpan.FromMinutes(5);
        push.OnApplied(Update(), Live);

        push.Dispose();
        await push.Drain().WaitAsync(TimeSpan.FromSeconds(5));
        push.OnApplied(Update(), Live);
        await push.Drain();

        sessions.LastReads.Should().Be(0);
        publisher.Published.Should().BeEmpty();
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until)
            await Task.Delay(5);
        condition().Should().BeTrue();
    }

    [Test]
    public async Task SessionNotReadWithinTheWindow_IsInactive()
    {
        await ModReads();
        time.Advance(push.ActiveWindow + TimeSpan.FromMinutes(1));
        StepDone();

        push.OnApplied(Update(), Live);
        await push.Drain();

        publisher.Published.Should().BeEmpty();
    }

    [Test]
    public async Task NobodyListening_PausesThePlayerLikeAnInactiveSession()
    {
        await ModReads();
        publisher.Receivers = 0;
        StepDone();
        push.OnApplied(Update(), Live);
        await push.Drain();

        slots.Returning(Item("forge", "fill"));
        push.OnApplied(Update(), Live);
        await push.Drain();

        publisher.Published.Should().HaveCount(1);
        sessions.LastReads.Should().Be(1);
    }

    [Test]
    public async Task WithoutTheEventsRedis_NothingRuns()
    {
        var disabled = Create(new DisabledFocusPublisher());
        await ModReads();
        StepDone();

        disabled.OnApplied(Update(), Live);
        await disabled.Drain();

        sessions.LastReads.Should().Be(0);
    }

    [Test]
    public async Task LockedState_IsCopiedOnlyAfterTheUpdateReleasesIt()
    {
        await ModReads();
        StepDone();
        await Live.Lock.WaitAsync(); // an update is running

        push.OnApplied(Update(), Live);
        await Task.Delay(100);
        publisher.Published.Should().BeEmpty("the evaluation waits for the lock instead of reading a state mid-update");

        Live.Lock.Release();
        await push.Drain();
        publisher.Published.Should().HaveCount(1);
    }

    [Test]
    public void Configuration_WithoutTheHost_IsDisabled()
    {
        var empty = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();

        RedisFocusPublisher.FromConfiguration(empty, TimeProvider.System, NullLogger<RedisFocusPublisher>.Instance).Enabled.Should().BeFalse();
    }
}

public class ModUserChannelContractTests
{
    // pinned in SkyBackendForFrontend Services/ModUserChannel.Tests.cs as well: change both together
    [Test]
    public void ChannelAndFocusChangedMessage_MatchTheBffContract()
    {
        ModUserChannelContract.Channel("abc").Should().Be("mod:user:abc");
        ModUserChannelContract.FocusChangedKind.Should().Be("focusChanged");
        ModUserChannelContract.FocusChanged(5, Guid.Parse("11111111-2222-3333-4444-555555555555"))
            .Should().Be("{\"kind\":\"focusChanged\",\"minecraftUuid\":\"11111111222233334444555555555555\",\"revision\":5}");
    }
}
