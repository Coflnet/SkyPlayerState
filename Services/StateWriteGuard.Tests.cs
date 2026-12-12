using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using MessagePack;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class StateWriteGuardTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    private static UpdateMessage Msg(UpdateMessage.UpdateKind kind, string? user)
        => new() { Kind = kind, UserId = user!, PlayerId = "Victim", ReceivedAt = Now };

    private static StateObject State(bool authenticated)
        => new() { AuthenticatedSince = authenticated ? Now.AddDays(-1) : null };

    [TestCase(UpdateMessage.UpdateKind.CHAT, "user", false, StateWriteGuard.Decision.ApplyAndMarkAuthenticated)]
    [TestCase(UpdateMessage.UpdateKind.CHAT, "user", true, StateWriteGuard.Decision.Apply)]
    [TestCase(UpdateMessage.UpdateKind.CHAT, null, false, StateWriteGuard.Decision.Apply)]
    [TestCase(UpdateMessage.UpdateKind.CHAT, "", false, StateWriteGuard.Decision.Apply)]
    [TestCase(UpdateMessage.UpdateKind.CHAT, null, true, StateWriteGuard.Decision.Divert)]
    [TestCase(UpdateMessage.UpdateKind.CHAT, " ", true, StateWriteGuard.Decision.Divert)]
    [TestCase(UpdateMessage.UpdateKind.INVENTORY, "", true, StateWriteGuard.Decision.Divert)]
    [TestCase(UpdateMessage.UpdateKind.Tab, null, true, StateWriteGuard.Decision.Divert)]
    [TestCase(UpdateMessage.UpdateKind.Scoreboard, null, true, StateWriteGuard.Decision.Divert)]
    [TestCase(UpdateMessage.UpdateKind.Setting, null, true, StateWriteGuard.Decision.Divert)]
    [TestCase(UpdateMessage.UpdateKind.TaskClaim, null, true, StateWriteGuard.Decision.Divert)]
    [TestCase(UpdateMessage.UpdateKind.Achievement, null, true, StateWriteGuard.Decision.Apply)]
    [TestCase(UpdateMessage.UpdateKind.Achievement, null, false, StateWriteGuard.Decision.Apply)]
    public void Decide_FollowsTheDecisionTable(UpdateMessage.UpdateKind kind, string? user, bool authenticated, StateWriteGuard.Decision expected)
        => StateWriteGuard.Decide(Msg(kind, user), State(authenticated)).Should().Be(expected);

    [TestCase(SenderVerification.NotChecked, true, StateWriteGuard.Decision.Apply)]
    [TestCase(SenderVerification.Verified, false, StateWriteGuard.Decision.ApplyAndMarkAuthenticated)]
    [TestCase(SenderVerification.Verified, true, StateWriteGuard.Decision.Apply)]
    [TestCase(SenderVerification.Unclaimed, false, StateWriteGuard.Decision.ApplyAndMarkAuthenticated)]
    [TestCase(SenderVerification.NotVerified, false, StateWriteGuard.Decision.Divert)]
    [TestCase(SenderVerification.NotVerified, true, StateWriteGuard.Decision.Divert)]
    [TestCase(SenderVerification.Unknown, true, StateWriteGuard.Decision.Divert)]
    public void Decide_LoggedInSender_FollowsTheSenderCheck(SenderVerification sender, bool authenticated, StateWriteGuard.Decision expected)
        => StateWriteGuard.Decide(Msg(UpdateMessage.UpdateKind.CHAT, "user"), State(authenticated), sender).Should().Be(expected);

    [Test]
    public void VerifiedUserIds_SurviveCopyConstructorAndMessagePack()
    {
        var state = new StateObject { PlayerId = "p" };
        state.VerifiedUserIds["5"] = Now;

        var copy = new StateObject(state);
        var roundTrip = MessagePackSerializer.Deserialize<StateObject>(MessagePackSerializer.Serialize(copy));

        roundTrip.VerifiedUserIds.Should().ContainKey("5").WhoseValue.Should().Be(Now);
        System.Text.Json.JsonSerializer.Serialize(state, new System.Text.Json.JsonSerializerOptions { IncludeFields = true })
            .Should().NotContain("VerifiedUserIds", "user ids must not be exposed over REST");
    }

    [Test]
    public void TrustedKindsWithoutUserId_ArePinned()
        => StateWriteGuard.TrustedWithoutUserId.Should().BeEquivalentTo(new[] { UpdateMessage.UpdateKind.Achievement });

    [Test]
    public void DivertedHandlers_ArePinned()
        => StateWriteGuard.DivertedHandlers.Select(t => t.Name).Should().BeEquivalentTo(
            "ItemIdAssignUpdate", "MenuSamplerListener", "ShensListener", "MayorAuraListener", "PlayerElectionListener",
            "BitListener", "MythologicalRitualListener", "AhBrowserListener");

    [Test]
    public void DivertedKey_IsPerClaimedNameAndCaseInsensitive()
    {
        StateWriteGuard.DivertedKey("Victim").Should().Be(StateWriteGuard.DivertedKey("victim"));
        StateWriteGuard.DivertedKey("Victim").Should().NotBe(StateWriteGuard.DivertedKey("Other"));
        StateWriteGuard.DivertedKey("Victim").Should().NotBe(StateObject.AnonymousId);
    }

    [Test]
    public void AuthenticatedSince_SurvivesCopyConstructorAndMessagePack()
    {
        var state = new StateObject { PlayerId = "p", AuthenticatedSince = Now };

        var copy = new StateObject(state);
        var roundTrip = MessagePackSerializer.Deserialize<StateObject>(MessagePackSerializer.Serialize(copy));

        copy.AuthenticatedSince.Should().Be(Now);
        roundTrip.AuthenticatedSince.Should().Be(Now);
    }

    [Test]
    public void AuthenticatedSince_IsNullForStatesSerializedWithoutIt()
    {
        var roundTrip = MessagePackSerializer.Deserialize<StateObject>(MessagePackSerializer.Serialize(new StateObject { PlayerId = "p" }));

        roundTrip.AuthenticatedSince.Should().BeNull();
    }

    // ---- pipeline ----

    private class Recorder : UpdateListener
    {
        public List<(string? PlayerId, string? StatePlayerId)> Calls { get; } = new();
        public override Task Process(UpdateArgs args)
        {
            Calls.Add((args.msg.PlayerId, args.currentState.PlayerId));
            args.currentState.ChatHistory.Enqueue(new ChatMessage { Content = args.msg.ChatBatch?.FirstOrDefault() ?? "" });
            return Task.CompletedTask;
        }
    }

    private class RecordingPersistence : IPersistenceService
    {
        public ConcurrentBag<StateObject> Saved { get; } = new();
        public int FailingLoads { get; set; }
        public int Loads { get; private set; }
        public Func<StateObject> Load { get; set; } = () => new StateObject();
        public Task<StateObject> GetStateObject(string playerId)
        {
            Loads++;
            if (FailingLoads-- > 0)
                throw new InvalidOperationException("cassandra blip");
            return Task.FromResult(Load());
        }
        public Task SaveStateObject(StateObject stateObject) { Saved.Add(stateObject); return Task.CompletedTask; }
        public Task ForceSave(StateObject stateObject) => Task.CompletedTask;
        public Task DeleteStateObject(string playerId) => Task.CompletedTask;
    }

    /// <summary>Resolves registered services, every other interface to an inert mock.</summary>
    private class MockingServices(params object[] registered) : IServiceProvider, IServiceScopeFactory, IServiceScope
    {
        public IServiceProvider ServiceProvider => this;
        public IServiceScope CreateScope() => this;
        public void Dispose() { }

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IServiceScopeFactory))
                return this;
            var match = registered.FirstOrDefault(serviceType.IsInstanceOfType);
            if (match != null)
                return match;
            if (!serviceType.IsInterface)
                return null;
            return ((Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(serviceType))!).Object;
        }
    }

    private static (PlayerStateBackgroundService service, RecordingPersistence persistence) CreateService(Recorder chat, params object[] registered)
        => CreateService(true, chat, registered);

    private static (PlayerStateBackgroundService service, RecordingPersistence persistence) CreateService(bool enforce, Recorder chat, params object[] registered)
        => CreateService(enforce, chat, null, registered);

    private static (PlayerStateBackgroundService service, RecordingPersistence persistence) CreateService(bool enforce, Recorder chat,
        Recommendations.Push.FocusPushService? push, params object[] registered)
    {
        var persistence = new RecordingPersistence();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["StateWriteGuard:Enforce"] = enforce ? "true" : "false" }).Build();
        var service = new PlayerStateBackgroundService(new MockingServices(registered), config,
            NullLogger<PlayerStateBackgroundService>.Instance, persistence, new ActivitySource("test"), NullLoggerFactory.Instance, focusPush: push);
        var handlers = (ConcurrentDictionary<UpdateMessage.UpdateKind, List<UpdateListener>>)typeof(PlayerStateBackgroundService)
            .GetField("Handlers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;
        handlers[UpdateMessage.UpdateKind.CHAT] = new List<UpdateListener> { chat };
        return (service, persistence);
    }

    private static PlayerStateBackgroundService CreateSenderCheckedService(bool enforceSenders, Recorder chat, VerifiedSenderCheck? check)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["StateWriteGuard:Enforce"] = "true",
            ["StateWriteGuard:VerifiedSenders"] = enforceSenders ? "true" : "false"
        }).Build();
        var service = new PlayerStateBackgroundService(new MockingServices(), config, NullLogger<PlayerStateBackgroundService>.Instance,
            new RecordingPersistence(), new ActivitySource("test"), NullLoggerFactory.Instance, senderCheck: check);
        var handlers = (ConcurrentDictionary<UpdateMessage.UpdateKind, List<UpdateListener>>)typeof(PlayerStateBackgroundService)
            .GetField("Handlers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;
        handlers[UpdateMessage.UpdateKind.CHAT] = new List<UpdateListener> { chat };
        return service;
    }

    /// <summary>"Victim" resolves to an account verified by user 5, user 7 verified nothing</summary>
    private static VerifiedSenderCheck VictimVerifiedByFive()
    {
        const string uuid = "0123456789abcdef0123456789abcdef";
        var names = new Mock<PlayerName.Client.Api.IPlayerNameApi>();
        names.Setup(n => n.PlayerNameUuidNameGetAsync("Victim", It.IsAny<int>(), It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(uuid);
        var connect = new Mock<McConnect.Api.IConnectApi>();
        connect.Setup(c => c.ConnectMinecraftMcUuidGetAsync(uuid, It.IsAny<int>(), It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new McConnect.Model.User { ExternalId = "5" });
        connect.Setup(c => c.ConnectUserUserIdGetAsync("7", It.IsAny<int>(), It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new McConnect.Model.User { ExternalId = "7", Accounts = new() });
        return new VerifiedSenderCheck(connect.Object, names.Object, NullLogger<VerifiedSenderCheck>.Instance);
    }

    [Test]
    public async Task LoggedInSenderThatDidNotVerifyTheAccount_IsDiverted()
    {
        var chat = new Recorder();
        var service = CreateSenderCheckedService(true, chat, VictimVerifiedByFive());

        var failed = await Update(service, Chat("Victim", "7", "forged"));

        failed.Should().BeFalse("diverted, not failed and retried");
        chat.Calls.Should().BeEmpty("the chat handler is not a community data handler");
        service.States["Victim"].ChatHistory.Should().BeEmpty();
        service.States["Victim"].Lock.CurrentCount.Should().Be(1);
    }

    [Test]
    public async Task SenderThatVerifiedTheAccount_AppliesAndIsRemembered()
    {
        var chat = new Recorder();
        var service = CreateSenderCheckedService(true, chat, VictimVerifiedByFive());

        await Update(service, Chat("Victim", "5", "real"));

        chat.Calls.Should().ContainSingle();
        service.States["Victim"].VerifiedUserIds.Should().ContainKey("5");
    }

    [Test]
    public async Task VerifiedSendersOff_StillAppliesUnverifiedSenders()
    {
        var chat = new Recorder();
        var service = CreateSenderCheckedService(false, chat, VictimVerifiedByFive());

        await Update(service, Chat("Victim", "7", "observed"));

        chat.Calls.Should().ContainSingle("observe mode only counts");
    }

    [Test]
    public void VerifiedSendersWithoutCheck_FailsAtStartup()
        => FluentActions.Invoking(() => CreateSenderCheckedService(true, new Recorder(), null)).Should().Throw<InvalidOperationException>();

    private static Task<bool> Update(PlayerStateBackgroundService service, UpdateMessage msg)
        => (Task<bool>)typeof(PlayerStateBackgroundService)
            .GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(service, new object[] { msg, 0 })!;

    private static UpdateMessage Chat(string player, string? user, string text)
        => new() { Kind = UpdateMessage.UpdateKind.CHAT, PlayerId = player, UserId = user!, ReceivedAt = Now, ChatBatch = new() { text } };

    [Test]
    public async Task AQueuedMenuFromAnotherProfileCannotRefreshInventoryGearOrRecentViews()
    {
        var (service, _) = CreateService(new Recorder());
        await Update(service, Chat("Player", "user-1", "real"));
        service.States["Player"].ExtractedInfo.CurrentProfileName = "Apple";
        var handlers = (ConcurrentDictionary<UpdateMessage.UpdateKind, List<UpdateListener>>)typeof(PlayerStateBackgroundService)
            .GetField("Handlers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;
        var inventory = new Recorder();
        handlers[UpdateMessage.UpdateKind.INVENTORY] = [inventory];
        var msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = "Player", UserId = "user-1",
            ReceivedAt = Now, Tab = ["Profile: Kiwi"], Chest = new ChestView { Name = "Your Bazaar Orders", Items = new() } };
        await Update(service, msg);
        inventory.Calls.Should().BeEmpty();
        msg.Tab = ["Profile: Apple"];
        await Update(service, msg);
        inventory.Calls.Should().ContainSingle();
    }

    [Test]
    public async Task LoggedInUpdate_MarksTheStateAuthenticated()
    {
        var (service, _) = CreateService(new Recorder());

        await Update(service, Chat("Victim", "user-1", "real"));

        service.States["Victim"].AuthenticatedSince.Should().Be(Now);
    }

    [Test]
    public async Task AnonymousUpdate_AfterLoggedInUpdate_DoesNotTouchOrPersistTheRealState()
    {
        var chat = new Recorder();
        var (service, persistence) = CreateService(chat);
        await Update(service, Chat("Victim", "user-1", "real"));
        await Task.Delay(50); // the save of the first update is fire and forget
        var savedBefore = persistence.Saved.Count;
        var chatBefore = service.States["Victim"].ChatHistory.Select(c => c.Content).ToList();

        await Update(service, Chat("Victim", null, "forged"));
        await Task.Delay(50);

        service.States["Victim"].ChatHistory.Select(c => c.Content).Should().Equal(chatBefore);
        chat.Calls.Should().HaveCount(1, "the chat handler is not a community data handler");
        persistence.Saved.Count.Should().Be(savedBefore);
        service.States["Victim"].Lock.CurrentCount.Should().Be(1, "the real state lock must be released");
    }

    [Test]
    public async Task AnonymousUpdate_OnNeverAuthenticatedState_StillApplies()
    {
        var chat = new Recorder();
        var (service, persistence) = CreateService(chat);

        await Update(service, Chat("Nobody", null, "anonymous"));
        await Task.Delay(50);

        chat.Calls.Should().ContainSingle().Which.PlayerId.Should().Be("Nobody");
        service.States["Nobody"].ChatHistory.Should().ContainSingle();
        service.States["Nobody"].AuthenticatedSince.Should().BeNull();
        persistence.Saved.Should().NotBeEmpty();
    }

    [Test]
    public async Task DivertedUpdate_RunsCommunityHandlersOnAnonymousState_UnderTheAnonymousId()
    {
        var shen = new Mock<IShenStorage>();
        ShenHistory? stored = null;
        shen.Setup(s => s.Store(It.IsAny<ShenHistory>())).Callback<ShenHistory>(h => stored = h).Returns(Task.CompletedTask);
        var (service, persistence) = CreateService(new Recorder(), shen.Object);
        var handlers = (ConcurrentDictionary<UpdateMessage.UpdateKind, List<UpdateListener>>)typeof(PlayerStateBackgroundService)
            .GetField("Handlers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;
        handlers[UpdateMessage.UpdateKind.INVENTORY] = new List<UpdateListener> { new ShensListener(NullLogger<ShensListener>.Instance), new Recorder() };
        await Update(service, Chat("Victim", "user-1", "real"));
        await Task.Delay(50);
        var savedBefore = persistence.Saved.Count;

        await Update(service, new UpdateMessage
        {
            Kind = UpdateMessage.UpdateKind.INVENTORY,
            PlayerId = "Victim",
            ReceivedAt = Now,
            Chest = new ChestView { Name = "Shen's Auction", Items = new() }
        });
        await Task.Delay(50);

        stored.Should().NotBeNull("community data handlers keep working");
        stored!.Reporter.Should().Be(StateObject.AnonymousId);
        service.States.Keys.Should().Contain(StateWriteGuard.DivertedKey("Victim"));
        service.States[StateWriteGuard.DivertedKey("Victim")].PlayerId.Should().Be(StateObject.AnonymousId);
        service.States[StateWriteGuard.DivertedKey("Victim")].Lock.CurrentCount.Should().Be(1);
        persistence.Saved.Count.Should().Be(savedBefore);
    }

    private static StateObject ClaimedState(bool alpha = false)
        => new() { AuthenticatedSince = Now.AddDays(-1), ExtractedInfo = { OnAlphaNetwork = alpha }, ChatHistory = new(new[] { new ChatMessage { Content = "persisted" } }) };

    [Test]
    public async Task FailedLoad_RetryLoadsTheRealState_AndNeverSavesAnEmptyOne()
    {
        var chat = new Recorder();
        var (service, persistence) = CreateService(chat);
        persistence.FailingLoads = 1;
        persistence.Load = () => ClaimedState();

        await Update(service, Chat("Victim", null, "forged"));
        await Task.Delay(50);

        persistence.Loads.Should().Be(2, "the retry loads again");
        chat.Calls.Should().BeEmpty("the claimed player diverts the anonymous update");
        persistence.Saved.Should().BeEmpty();
        service.States["Victim"].ChatHistory.Select(c => c.Content).Should().Equal("persisted");
    }

    [Test]
    public async Task DivertedUpdate_OfAlphaNetworkPlayer_DoesNotRunCommunityHandlers()
    {
        var shen = new Mock<IShenStorage>();
        var (service, persistence) = CreateService(new Recorder(), shen.Object);
        persistence.Load = () => ClaimedState(alpha: true);
        var handlers = (ConcurrentDictionary<UpdateMessage.UpdateKind, List<UpdateListener>>)typeof(PlayerStateBackgroundService)
            .GetField("Handlers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;
        handlers[UpdateMessage.UpdateKind.INVENTORY] = new List<UpdateListener> { new ShensListener(NullLogger<ShensListener>.Instance) };

        await Update(service, new UpdateMessage
        {
            Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = "Victim", ReceivedAt = Now,
            Chest = new ChestView { Name = "Shen's Auction", Items = new() }
        });

        shen.Verify(s => s.Store(It.IsAny<ShenHistory>()), Times.Never);
    }

    [Test]
    public async Task DivertedStates_AreCapped_AndEvictedWhenIdle()
    {
        var (service, persistence) = CreateService(new Recorder());
        persistence.Load = () => ClaimedState();
        foreach (var i in Enumerable.Range(0, 205))
            await Update(service, Chat("Forged" + i, null, "x"));

        var diverted = service.States.Where(s => StateWriteGuard.IsDivertedKey(s.Key)).ToList();
        diverted.Should().HaveCount(200);

        foreach (var state in diverted)
            state.Value.LastAccess = DateTime.UtcNow.AddMinutes(-6);
        typeof(PlayerStateBackgroundService).GetMethod("KeepStateCountInCheck", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(service, null);

        service.States.Keys.Where(StateWriteGuard.IsDivertedKey).Should().BeEmpty();
        await Update(service, Chat("Forged0", null, "x"));
        service.States.Keys.Where(StateWriteGuard.IsDivertedKey).Should().HaveCount(1, "the freed slots can be used again");
    }

    [Test]
    public async Task ConcurrentFirstUpdates_LoadOnce_AndShareTheLoadedState()
    {
        var chat = new Recorder();
        var (service, persistence) = CreateService(chat);

        await Task.WhenAll(Update(service, Chat("Fresh", "user-1", "a")), Update(service, Chat("Fresh", "user-1", "b")));

        persistence.Loads.Should().Be(1);
        service.States["Fresh"].ChatHistory.Select(c => c.Content).Should().BeEquivalentTo(new[] { "a", "b" });
    }

    private static void SetLastRevoke(PlayerStateBackgroundService service)
        => typeof(PlayerStateBackgroundService).GetField("lastRevokeTicks", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(service, DateTime.UtcNow.AddSeconds(1).Ticks);

    [Test]
    public async Task AnonymousUpdate_AfterRevoke_AdoptsThePersistedClaimOnce_AndDiverts()
    {
        var chat = new Recorder();
        var (service, persistence) = CreateService(chat);
        await Update(service, Chat("Victim", null, "before")); // unclaimed here, loaded once
        persistence.Load = () => ClaimedState(); // another pod claimed it meanwhile
        SetLastRevoke(service);

        await Update(service, Chat("Victim", null, "forged"));
        await Update(service, Chat("Victim", null, "forged again"));

        chat.Calls.Should().HaveCount(1, "both later updates are diverted");
        service.States["Victim"].AuthenticatedSince.Should().NotBeNull();
        persistence.Loads.Should().Be(2, "one initial load plus a single re-check");
    }

    [Test]
    public async Task LoggedInUpdate_AfterRevoke_DoesNotRereadPersistence()
    {
        var (service, persistence) = CreateService(new Recorder());
        await Update(service, Chat("Victim", null, "before"));
        SetLastRevoke(service);

        await Update(service, Chat("Victim", "user-1", "real"));

        persistence.Loads.Should().Be(1);
    }

    [Test]
    public async Task ObserveMode_AnonymousUpdateOnClaimedState_IsAppliedAndCounted()
    {
        var chat = new Recorder();
        var (service, persistence) = CreateService(false, chat);
        await Update(service, Chat("Victim", "user-1", "real"));
        var before = WouldDivert();

        await Update(service, Chat("Victim", null, "anonymous"));

        chat.Calls.Should().HaveCount(2, "observe mode applies the update as before the guard existed");
        service.States["Victim"].ChatHistory.Select(c => c.Content).Should().Contain("anonymous");
        service.States.Keys.Where(StateWriteGuard.IsDivertedKey).Should().BeEmpty();
        (WouldDivert() - before).Should().Be(1);
    }

    private static double WouldDivert()
    {
        var counter = (Prometheus.Counter)typeof(PlayerStateBackgroundService)
            .GetField("wouldDivertCount", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        return counter.WithLabels("CHAT").Value;
    }

    [Test]
    public async Task EnforceMode_AnonymousUpdateOnClaimedState_IsDiverted()
    {
        var chat = new Recorder();
        var (service, _) = CreateService(true, chat);
        await Update(service, Chat("Victim", "user-1", "real"));

        await Update(service, Chat("Victim", null, "anonymous"));

        chat.Calls.Should().HaveCount(1);
        service.States.Keys.Should().Contain(StateWriteGuard.DivertedKey("Victim"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AuthenticatedSince_IsStamped_InBothModes(bool enforce)
    {
        var (service, _) = CreateService(enforce, new Recorder());

        await Update(service, Chat("Victim", "user-1", "real"));

        service.States["Victim"].AuthenticatedSince.Should().Be(Now);
    }

    [Test]
    public async Task ObserveMode_DoesNotRereadThePersistedClaimAfterRevoke()
    {
        var (service, persistence) = CreateService(false, new Recorder());
        await Update(service, Chat("Victim", null, "before"));
        SetLastRevoke(service);

        await Update(service, Chat("Victim", null, "after"));

        persistence.Loads.Should().Be(1);
    }

    [Test]
    public async Task EnforceMode_FailingClaimReread_FailsOpenWithoutRetryOrDrop()
    {
        var chat = new Recorder();
        var (service, persistence) = CreateService(true, chat);
        await Update(service, Chat("Victim", null, "before"));
        persistence.FailingLoads = 1;
        SetLastRevoke(service);

        var error = await Update(service, Chat("Victim", null, "after"));

        error.Should().BeFalse();
        chat.Calls.Should().HaveCount(2, "the state is treated as not claimed");
        persistence.Loads.Should().Be(2, "no retry");
    }

    [Test]
    public void AuthenticatedSince_IsNotExposedInRestJson()
    {
        var options = new System.Text.Json.JsonSerializerOptions { IncludeFields = true };

        var json = System.Text.Json.JsonSerializer.Serialize(new StateObject { PlayerId = "p", AuthenticatedSince = Now }, options);

        json.Should().NotContain("AuthenticatedSince");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task OnlyLoggedInUpdatesOfTheRealState_ScheduleAFocusPush(bool enforce)
    {
        var (engine, contexts, _, time) = Recommendations.RecommendationFixtures.Engine();
        var sessions = new Recommendations.Push.CountingSessionStore(new Recommendations.InMemoryFocusSessionStore());
        var push = new Recommendations.Push.FocusPushService(new Recommendations.RecommendationFocusService(engine, contexts, sessions), sessions,
            new Recommendations.Push.RecordingPublisher(), time, NullLogger<Recommendations.Push.FocusPushService>.Instance)
        {
            DebounceDelay = TimeSpan.FromMilliseconds(10), InactiveCacheFor = TimeSpan.Zero
        };
        var (service, persistence) = CreateService(enforce, new Recorder(), push);
        persistence.Load = () => new StateObject { McInfo = new McInfo { Uuid = Guid.NewGuid(), Name = "Victim" } };

        await Update(service, Chat("Victim", "user-1", "real"));
        await push.Drain();
        await Update(service, Chat("Victim", null, "forged"));
        await Update(service, Chat(null!, "user-1", "no player"));
        await push.Drain();

        sessions.LastReads.Should().Be(1, "only the logged-in update of the real state is evaluated");
        service.States["Victim"].AppliedAt.Should().NotBe(default);
    }
}
