using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Cassandra;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using ISession = Cassandra.ISession;

namespace Coflnet.Sky.PlayerState.Services;

public class PlayerStateBackgroundServiceTests
{
    private static UpdateMessage Msg(string? player, string? user = null, int seq = 0)
        => new() { PlayerId = player!, UserId = user!, ChatBatch = new() { seq.ToString() } };

    [Test]
    public void StateKey_SeparatesAnonymousUsers_ButKeepsRealPlayers()
    {
        PlayerStateBackgroundService.StateKey(Msg("abc", "u1")).Should().Be("abc");
        PlayerStateBackgroundService.StateKey(Msg(null)).Should().Be(StateObject.AnonymousId);
        PlayerStateBackgroundService.StateKey(Msg(" ", "")).Should().Be(StateObject.AnonymousId);
        PlayerStateBackgroundService.StateKey(Msg(StateObject.AnonymousId, "u1"))
            .Should().NotBe(PlayerStateBackgroundService.StateKey(Msg(null, "u2")));
    }

    [Test]
    public async Task ProcessGrouped_RunsAnonymousUsersConcurrently()
    {
        var running = 0;
        var maxRunning = 0;
        var updates = Enumerable.Range(0, 6).Select(i => Msg(null, "user" + i)).ToList();
        await PlayerStateBackgroundService.ProcessGrouped(updates, async _ =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref maxRunning, now);
            await Task.Delay(50);
            Interlocked.Decrement(ref running);
        });
        maxRunning.Should().BeGreaterThan(1);
    }

    [Test]
    public async Task ProcessGrouped_KeepsPerPlayerOrder_AndBoundsConcurrency()
    {
        var order = new List<int>();
        var running = 0;
        var maxRunning = 0;
        var updates = Enumerable.Range(0, 5).Select(i => Msg("player", null, i)).ToList();
        updates.AddRange(Enumerable.Range(0, 10).Select(i => Msg("other" + i)));
        await PlayerStateBackgroundService.ProcessGrouped(updates, async update =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref maxRunning, now);
            await Task.Delay(20);
            if (update.PlayerId == "player")
                lock (order)
                    order.Add(int.Parse(update.ChatBatch![0]));
            Interlocked.Decrement(ref running);
        }, maxParallelGroups: 3);
        order.Should().Equal(0, 1, 2, 3, 4);
        maxRunning.Should().BeLessThanOrEqualTo(3);
    }

    [TestCase(2, false)]
    [TestCase(int.MaxValue, true)]
    public async Task Update_WaitsBetweenRetries_AndOnlyDropsAfterTheLastAttempt(int failures, bool dropped)
    {
        var handler = new FailingHandler(failures);
        var service = ServiceWithOnlyChatHandler(handler, "60,60,60");
        var msg = Msg("retry-player");
        msg.Kind = UpdateMessage.UpdateKind.CHAT;

        var error = await Update(service, msg);

        error.Should().Be(dropped);
        handler.Calls.Should().HaveCount(dropped ? 4 : 3);
        for (var i = 1; i < handler.Calls.Count; i++)
            (handler.Calls[i] - handler.Calls[i - 1]).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(50));
    }

    [Test]
    public async Task Update_ReloadsAfterFailedLoad_AndNeverSavesAnEmptyState()
    {
        var stored = new StateObject();
        stored.McInfo.Name = "stored";
        var persistence = new Mock<IPersistenceService>();
        persistence.SetupSequence(p => p.GetStateObject("load-player"))
            .ThrowsAsync(new TimeoutException("synthetic"))
            .ReturnsAsync(stored);
        var saved = new TaskCompletionSource<StateObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        persistence.Setup(p => p.SaveStateObject(It.IsAny<StateObject>()))
            .Callback<StateObject>(s => saved.TrySetResult(s)).Returns(Task.CompletedTask);
        var handler = new FailingHandler(0);
        var service = ServiceWithOnlyChatHandler(handler, "0", persistence.Object);
        var msg = Msg("load-player");
        msg.Kind = UpdateMessage.UpdateKind.CHAT;

        var error = await Update(service, msg);

        error.Should().BeFalse();
        var savedState = await saved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        savedState.McInfo.Name.Should().Be("stored", "the retry has to load the persisted state instead of saving an empty one");
        savedState.PlayerId.Should().Be("load-player");
        service.States["load-player"].Should().BeSameAs(stored);
        handler.Calls.Should().HaveCount(1);
    }

    [TestCase("-1")]
    [TestCase("180000")]
    [TestCase("0,0,0,0,0,0")]
    [TestCase("abc")]
    public void RetryDelays_OutOfBoundsConfig_FallsBackToTheBoundedDefault(string configured)
    {
        var service = ServiceWithOnlyChatHandler(new FailingHandler(0), configured);

        var delays = (TimeSpan[])typeof(PlayerStateBackgroundService)
            .GetField("retryDelays", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;

        delays.Should().Equal(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task Update_WaitsForTheDatabase_InsteadOfDroppingOrAddingAttempts()
    {
        var probes = 0;
        var session = new Mock<ISession>();
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>())).Returns(() => ++probes < 6
            ? Task.FromException<RowSet>(Unreachable()) : Task.FromResult(new RowSet()));
        var calls = 0;
        var handler = new DelegateHandler(() =>
        {
            calls++;
            return probes < 6 ? Task.FromException(new InvalidOperationException("wrapped", Unreachable())) : Task.CompletedTask;
        });
        var service = ServiceWithOnlyChatHandler(handler, "0,0,0", session: session.Object);
        SetField(service, "waitDelay", NoDelay);

        (await Update(service, ChatMsg("outage-player"))).Should().BeFalse("the update has to wait until the database answers");

        calls.Should().Be(2, "waiting must not repeat handlers");
    }

    [Test]
    public async Task Update_StillDropsAfterTheSameAttempts_WhenTheDatabaseAnswersButTheUpdateFails()
    {
        var session = new Mock<ISession>();
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>())).ReturnsAsync(new RowSet());
        var calls = 0;
        var service = ServiceWithOnlyChatHandler(new DelegateHandler(() =>
        {
            calls++;
            return Task.FromException(Unreachable());
        }), "0,0,0", session: session.Object);

        (await Update(service, ChatMsg("poison-player"))).Should().BeTrue();

        calls.Should().Be(4);
    }

    [Test]
    public async Task Update_AbortedWaitThrows_SoTheBatchIsNotCommitted()
    {
        var session = new Mock<ISession>();
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>())).ThrowsAsync(Unreachable());
        var calls = 0;
        var service = ServiceWithOnlyChatHandler(new DelegateHandler(() =>
        {
            calls++;
            return Task.FromException(Unreachable());
        }), "0,0,0", session: session.Object);
        using var aborted = new CancellationTokenSource();
        var delay = new ManualDelay();
        SetField(service, "waitDelay", (Func<TimeSpan, CancellationToken, Task>)delay.Wait);

        var update = Update(service, ChatMsg("revoked-player"), aborted.Token);
        await delay.Started.WaitAsync(TimeSpan.FromSeconds(5));
        service.States["revoked-player"].Lock.CurrentCount.Should().Be(1, "a waiting update must not hold the state lock");
        aborted.Cancel();

        await FluentActions.Awaiting(() => update).Should().ThrowAsync<OperationCanceledException>();
        calls.Should().Be(1);
    }

    [Test]
    public async Task StopAsync_StillFlushes_AfterAHungConsumerUsedTheWholeHostTimeout()
    {
        var (service, saved) = HungService();
        var held = await AddState(service, "held", locked: true);
        await AddState(service, "free");
        service.States["not-loaded"] = new StateObject();
        using var hostTimeout = new CancellationTokenSource();
        await service.StartAsync(CancellationToken.None);

        var stop = service.StopAsync(hostTimeout.Token);
        hostTimeout.Cancel();
        await stop.WaitAsync(TimeSpan.FromSeconds(5));

        saved.Should().Equal("free");
        held.Lock.CurrentCount.Should().Be(0);
        service.States["free"].Lock.CurrentCount.Should().Be(1);
    }

    [Test]
    public async Task StopAsync_ReservesTimeForTheFlush_WhileTheHostTimeoutIsStillOpen()
    {
        var (service, saved) = HungService();
        await AddState(service, "free");
        SetField(service, "consumerStopTimeout", TimeSpan.Zero);
        await service.StartAsync(CancellationToken.None);

        await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        saved.Should().Equal("free");
    }

    [Test]
    public async Task Stall_WithAFailingFreshConnection_SavesOverTheExistingSessionOnce_AndKeepsTheHostUntilRecovery()
    {
        var (service, saved) = HungService();
        await AddState(service, "player");
        var reachable = false;
        SetField(service, "freshDatabaseCheck", (Func<CancellationToken, Task<bool>>)(_ => Task.FromResult(reachable)));
        var delay = new ManualDelay();
        SetField(service, "waitDelay", (Func<TimeSpan, CancellationToken, Task>)delay.Wait);

        var restart = PrepareStallRestart(service, CancellationToken.None);
        await delay.Started.WaitAsync(TimeSpan.FromSeconds(5));
        saved.Should().Equal(new[] { "player" }, "the existing session can still save before the wait");
        for (var i = 0; i < 3; i++)
            delay.Complete();
        restart.IsCompleted.Should().BeFalse("no replica gains anything from a restart while the database is unreachable");
        await FluentActions.Awaiting(() => Update(service, ChatMsg("player"))).Should().ThrowAsync<OperationCanceledException>();

        reachable = true;
        delay.Complete(); // the check after this delay succeeds
        delay.Complete(); // stagger
        await restart.WaitAsync(TimeSpan.FromSeconds(5));
        await service.StopAsync(CancellationToken.None);

        saved.Should().HaveCount(1, "after the wait the new partition owner can have saved a newer state");
    }

    [Test]
    public async Task Stall_WhileTheDatabaseIsReachable_FlushesOnceAndRestarts()
    {
        var (service, saved) = HungService();
        await AddState(service, "player");
        SetField(service, "freshDatabaseCheck", (Func<CancellationToken, Task<bool>>)(_ => Task.FromResult(true)));
        var savedBeforeStagger = 0;
        SetField(service, "waitDelay", (Func<TimeSpan, CancellationToken, Task>)((_, _) =>
        {
            savedBeforeStagger = saved.Count;
            return Task.CompletedTask;
        }));

        await PrepareStallRestart(service, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        await service.StopAsync(CancellationToken.None);

        savedBeforeStagger.Should().Be(1);
        saved.Should().Equal("player");
    }

    [Test]
    public async Task Stall_ShutdownEndsTheWait()
    {
        var (service, _) = HungService();
        SetField(service, "freshDatabaseCheck", (Func<CancellationToken, Task<bool>>)(_ => Task.FromResult(false)));
        var delay = new ManualDelay();
        SetField(service, "waitDelay", (Func<TimeSpan, CancellationToken, Task>)delay.Wait);
        using var shutdown = new CancellationTokenSource();

        var restart = PrepareStallRestart(service, shutdown.Token);
        await delay.Started.WaitAsync(TimeSpan.FromSeconds(5));
        restart.IsCompleted.Should().BeFalse();
        shutdown.Cancel();

        await FluentActions.Awaiting(() => restart.WaitAsync(TimeSpan.FromSeconds(5))).Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public void Stall_ReplicasWithDifferentOrdinalsRestartAtDifferentTimes()
    {
        var type = typeof(PlayerStateBackgroundService).Assembly.GetType("Coflnet.Sky.PlayerState.Services.StallRestart");
        type.Should().NotBeNull();
        TimeSpan Stagger(string pod) => (TimeSpan)type!.GetMethod("Stagger")!.Invoke(null, new object[] { pod })!;

        new[] { "app-0", "app-1", "app-2" }.Select(Stagger).Should()
            .Equal(TimeSpan.Zero, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(180));
        Stagger("localhost").Should().Be(TimeSpan.Zero);
    }

    // OptionalParamBinding: callers only pass the arguments they need
    private static Task<bool> Update(PlayerStateBackgroundService service, UpdateMessage msg, CancellationToken? waitAborted = null)
        => (Task<bool>)typeof(PlayerStateBackgroundService).InvokeMember("Update",
            BindingFlags.InvokeMethod | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.OptionalParamBinding,
            null, service, waitAborted == null ? new object[] { msg, 0 } : new object[] { msg, 0, waitAborted })!;

    private static Task PrepareStallRestart(PlayerStateBackgroundService service, CancellationToken stoppingToken)
    {
        var method = typeof(PlayerStateBackgroundService).GetMethod("PrepareStallRestart", BindingFlags.NonPublic | BindingFlags.Instance);
        method.Should().NotBeNull();
        return (Task)method!.Invoke(service, new object[] { stoppingToken })!;
    }

    private static void SetField(PlayerStateBackgroundService service, string name, object value)
        => typeof(PlayerStateBackgroundService).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(service, value);

    private static readonly Func<TimeSpan, CancellationToken, Task> NoDelay = (_, _) => Task.CompletedTask;

    private static NoHostAvailableException Unreachable() => new(new Dictionary<System.Net.IPEndPoint, Exception>());

    private static UpdateMessage ChatMsg(string player)
    {
        var msg = Msg(player);
        msg.Kind = UpdateMessage.UpdateKind.CHAT;
        return msg;
    }

    private static (PlayerStateBackgroundService Service, ConcurrentQueue<string> Saved) HungService()
    {
        var saved = new ConcurrentQueue<string>();
        var persistence = new Mock<IPersistenceService>();
        persistence.Setup(p => p.ForceSave(It.IsAny<StateObject>()))
            .Callback<StateObject>(s => saved.Enqueue(s.PlayerId)).Returns(Task.CompletedTask);
        return (new HungConsumerService(persistence.Object), saved);
    }

    private static async Task<StateObject> AddState(PlayerStateBackgroundService service, string playerId, bool locked = false)
    {
        var state = service.States[playerId] = new StateObject { PlayerId = playerId };
        if (locked)
            await state.Lock.WaitAsync();
        return state;
    }

    private class HungConsumerService(IPersistenceService persistence) : PlayerStateBackgroundService(new MockingServices(),
        new ConfigurationBuilder().Build(), NullLogger<PlayerStateBackgroundService>.Instance, persistence,
        new ActivitySource("test"), NullLoggerFactory.Instance)
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => new TaskCompletionSource().Task;
    }

    private class DelegateHandler(Func<Task> process) : UpdateListener
    {
        public override Task Process(UpdateArgs args) => process();
    }

    /// <summary>A delay that only ends when the test completes it; continuations run inside <see cref="Complete"/>.</summary>
    private class ManualDelay
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource current = new();
        public Task Started => started.Task;

        public Task Wait(TimeSpan delay, CancellationToken token)
        {
            current = new TaskCompletionSource();
            var waiting = current;
            token.Register(() => waiting.TrySetCanceled(token));
            started.TrySetResult();
            return waiting.Task;
        }

        public void Complete() => current.SetResult();
    }

    private static PlayerStateBackgroundService ServiceWithOnlyChatHandler(UpdateListener handler, string retryDelaysMs,
        IPersistenceService? persistence = null, ISession? session = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["UPDATE_RETRY_DELAYS_MS"] = retryDelaysMs })
            .Build();
        var service = new PlayerStateBackgroundService(new MockingServices(session), config, NullLogger<PlayerStateBackgroundService>.Instance,
            persistence ?? new InMemoryPersistence(), new ActivitySource("test"), NullLoggerFactory.Instance);
        var handlers = (ConcurrentDictionary<UpdateMessage.UpdateKind, List<UpdateListener>>)typeof(PlayerStateBackgroundService)
            .GetField("Handlers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;
        handlers[UpdateMessage.UpdateKind.CHAT] = new List<UpdateListener> { handler };
        return service;
    }

    private class FailingHandler(int failures) : UpdateListener
    {
        public List<TimeSpan> Calls { get; } = new();
        private readonly Stopwatch clock = Stopwatch.StartNew();

        public override Task Process(UpdateArgs args)
        {
            Calls.Add(clock.Elapsed);
            if (Calls.Count <= failures)
                throw new InvalidOperationException("Unable to connect to any of the specified MySQL hosts.");
            return Task.CompletedTask;
        }
    }

    /// <summary>Resolves every interface dependency of the built-in listeners to an inert mock.</summary>
    private class MockingServices(ISession? session = null) : IServiceProvider, IServiceScopeFactory, IServiceScope
    {
        public IServiceProvider ServiceProvider => this;
        public IServiceScope CreateScope() => this;
        public void Dispose() { }

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IServiceScopeFactory))
                return this;
            if (serviceType == typeof(ISession) && session != null)
                return session;
            if (!serviceType.IsInterface)
                return null;
            return ((Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(serviceType))!).Object;
        }
    }

    private class InMemoryPersistence : IPersistenceService
    {
        public Task<StateObject> GetStateObject(string playerId) => Task.FromResult(new StateObject());
        public Task SaveStateObject(StateObject stateObject) => Task.CompletedTask;
        public Task ForceSave(StateObject stateObject) => Task.CompletedTask;
        public Task DeleteStateObject(string playerId) => Task.CompletedTask;
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)))
            Interlocked.CompareExchange(ref target, value, current);
    }
}
