using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Confluent.Kafka;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Protected;
using NUnit.Framework;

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

        var error = await (Task<bool>)typeof(PlayerStateBackgroundService)
            .GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(service, new object[] { msg, 0 })!;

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
    public async Task StopAsync_ConsumerUsesItsWholeLimit_StillSavesTheStates()
    {
        // ExecuteAsync hangs in the handler load, so this also runs without a replaceable consumer
        var handler = new StuckLoadHandler();
        using var test = new ShutdownTest(handler);
        test.AddStates(3);
        await test.Service.StartAsync(default);
        await handler.Loading.Task.WaitAsync(TimeSpan.FromSeconds(10));

        test.StopHost();
        var stop = test.StopService();
        test.Clock.Advance(TimeSpan.FromSeconds(25));
        // the clock stands still from here, so the late limit can't pass before the saves have finished
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        test.Saved.Keys.Should().BeEquivalentTo("player0", "player1", "player2");
    }

    [TestCase(0, 20)]
    [TestCase(0, 24)]
    [TestCase(10, 12)]
    public async Task StopAsync_DrainEndsWithinTheHostLimit_SavesAndCommitsEverything(int usedByOtherServices, int drain)
    {
        var first = new GatedHandler("first");
        using var test = new ShutdownTest(first, new GatedHandler("second"));
        test.Config["STATE_UPDATE_BATCH_SIZE_PER_PARTITION"] = "2";
        // one long update, one batch with a chain, and a chain over two batches
        var consumer = test.Consume(("long", 0), ("chain", 1), ("chain", 1),
            ("batches", 2), ("batches", 2), ("batches", 2), ("batches", 2));
        await test.Service.StartAsync(default);
        await Task.WhenAll(first.Started("long"), first.Started("chain"), first.Started("batches"));

        test.StopHost();
        test.Clock.Advance(TimeSpan.FromSeconds(usedByOtherServices));
        var stop = test.StopService();
        for (var quarter = 1; quarter <= 4; quarter++)
        {
            test.Clock.Advance(TimeSpan.FromSeconds(drain / 4.0));
            first.Release("batches", quarter);
            if (quarter % 2 == 0)
                first.Release("chain", quarter / 2);
            if (quarter < 4)
                await first.Started("batches", quarter + 1);
            if (quarter == 2)
                await first.Started("chain", 2);
        }
        first.Release("long");
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        test.Saved.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["long"] = "first second",
            ["chain"] = "first second first second",
            ["batches"] = string.Join(' ', Enumerable.Repeat("first second", 4))
        });
        consumer.Committed.Should().BeEquivalentTo(new Dictionary<int, long> { [0] = 1, [1] = 2, [2] = 4 });
    }

    [Test]
    public async Task StopAsync_SlowDrain_EveryCommittedUpdateIsSaved_AndInterruptedOnesAreNeither()
    {
        var first = new GatedHandler("first");
        var second = new GatedHandler("second");
        using var test = new ShutdownTest(first, second);
        // batches of one: partition 0 has more fetched records when the host stops
        var consumer = test.Consume(("drained", 0), ("interrupted", 0), ("neverStarted", 0), ("finishing", 1), ("retrying", 2));
        first.FailFor = "retrying";
        await test.Service.StartAsync(default);
        await Task.WhenAll(first.Started("drained"), first.Started("finishing"), first.Started("retrying"));

        test.StopHost();
        var stop = test.StopService();
        first.Release("drained");
        await first.Started("interrupted"); // the real loop starts this batch after cancellation
        test.Clock.Advance(TimeSpan.FromSeconds(24));
        first.Release("retrying");
        first.Release("finishing");
        await Until(() => consumer.Committed.ContainsKey(1));
        test.Clock.Advance(TimeSpan.FromSeconds(1));
        await Until(() => test.Saved.Count == 2);
        first.Release("interrupted"); // only after the flush has started
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        test.Saved.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["drained"] = "first second",
            ["finishing"] = "first second"
        });
        consumer.Committed.Should().BeEquivalentTo(new Dictionary<int, long> { [0] = 1, [1] = 1 });
        second.Players.Should().BeEquivalentTo("drained", "finishing");
        test.Service.States.Should().NotContainKey("neverStarted");
        test.Service.States["retrying"].McInfo.Name.Should().BeEmpty();
        test.LogLines.Should().ContainSingle(line => line.Contains("2/4 states saved") && line.Contains("2 skipped (update interrupted)"));
        test.LogLines.Should().NotContain(line => line.Contains("failed update state for interrupted"));
    }

    public enum ConsumerEnd { Stall, ErrorDuringDrain, ErrorThenRetry }

    [Test]
    public async Task StopAsync_ConsumerEndedWithRunningUpdates_WaitsForTheirLocksButNotForTheirRetries([Values] ConsumerEnd end)
    {
        var first = new GatedHandler("first") { FailFor = "retrying" };
        var second = new GatedHandler("second");
        using var test = new ShutdownTest(first, second);
        test.Config["STATE_UPDATE_BATCH_SIZE_PER_PARTITION"] = "2";
        var consumer = test.Consume(("healthy", 1), ("healthy", 1), ("retrying", 2));
        await test.Service.StartAsync(default);
        await Task.WhenAll(first.Started("healthy"), first.Started("retrying"));
        first.Release("retrying");
        await Until(() => test.WaitsForRetry("retrying"));
        first.FailFor = null;

        if (end != ConsumerEnd.ErrorDuringDrain)
            consumer.Fail(stall: end == ConsumerEnd.Stall);
        if (end == ConsumerEnd.Stall)
            await Until(() => test.Service.ExecuteTask!.IsCompleted);
        if (end == ConsumerEnd.ErrorThenRetry)
            await Until(() => consumer.Built == 2); // after the 2s backoff of the retry loop
        test.StopHost();
        var stop = test.StopService();
        if (end == ConsumerEnd.ErrorDuringDrain)
            consumer.Fail();
        await Until(() => test.Saved.ContainsKey("retrying"));
        stop.IsCompleted.Should().BeFalse("the other update may still release its lock");
        first.Release("healthy");
        // the clock stands still, so the retry can't have run
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        // the second update of the chain hadn't started
        test.Saved.Should().BeEquivalentTo(new Dictionary<string, string> { ["healthy"] = "first second", ["retrying"] = "" });
        consumer.Committed.Should().BeEmpty();

        // a started update may still retry, but its state was saved once and isn't saved again
        test.Clock.Advance(TimeSpan.FromSeconds(10));
        await first.Started("retrying", 2);
        first.Release("retrying", 2);
        await Until(() => second.Players.Contains("retrying") && test.IsUnlocked("retrying"));
        first.Players.Where(player => player == "healthy").Should().ContainSingle();
        test.Started.Should().Be(2);
    }

    // a half applied update is saved as on main, it isn't committed and is applied again after the restart
    [TestCase(false, "first second")]
    [TestCase(true, "first second first")]
    public async Task StopAsync_ConsumeErrorDuringTheDrain_SavesCommittedChangesOfAStateBetweenAttempts(bool secondHandlerFails, string saved)
    {
        var first = new GatedHandler("first");
        var second = new GatedHandler("second");
        using var test = new ShutdownTest(first, second);
        var consumer = test.Consume(("player", 0), ("player", 0));
        await test.Service.StartAsync(default);
        await first.Started("player");
        first.Release("player");
        await first.Started("player", 2);
        await Until(() => consumer.Committed.ContainsKey(0));
        (secondHandlerFails ? second : first).FailFor = "player";
        first.Release("player", 2);
        await Until(() => test.WaitsForRetry("player"));

        test.StopHost();
        var stop = test.StopService();
        consumer.Fail();
        // the retry is 10s away, so this only ends in time when it isn't awaited
        await stop.WaitAsync(TimeSpan.FromSeconds(5));

        test.Saved.Should().BeEquivalentTo(new Dictionary<string, string> { ["player"] = saved });
        consumer.Committed.Should().BeEquivalentTo(new Dictionary<int, long> { [0] = 1 });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StopAsync_BackgroundSaveOfAStateBetweenAttempts_IsOnlySkippedWhenTheConsumerMayRun(bool consumerRuns)
    {
        var (persistence, connect, inserted, redisWrites) = PersistenceServiceTests.ServiceWithPendingTable();
        connect();
        var first = new GatedHandler("first");
        // the retry is due after the 25s the consumer may use
        using var test = new ShutdownTest("30000", first, new GatedHandler("second") { FailFor = "player" }) { Persistence = persistence };
        var consumer = test.Consume(("player", 0));
        await test.Service.StartAsync(default);
        await first.Started("player");
        first.Release("player");
        await Until(() => test.WaitsForRetry("player"));
        if (!consumerRuns)
        {
            consumer.Fail(stall: true);
            await Until(() => test.Service.ExecuteTask!.IsCompleted);
        }

        test.StopHost();
        var stop = test.StopService();
        if (consumerRuns)
            test.Clock.Advance(TimeSpan.FromSeconds(25));
        await stop.WaitAsync(TimeSpan.FromSeconds(10));
        var state = test.Service.States["player"];
        state.McInfo.Name = "changed after the flush";
        await persistence.SaveStateObject(state);

        var names = inserted.Select(saved => new Inventory { Serialized = saved }.GetStateObject().McInfo.Name);
        names.Should().Equal(consumerRuns ? [] : ["first", "changed after the flush"]);
        redisWrites().Should().Be(consumerRuns ? 0 : 1);
    }

    // without retries an update that fails is dropped at once
    [TestCase("10000")]
    [TestCase(",")]
    public async Task StopAsync_StateLoadCrossesTheClosedPoint_UpdateNeitherStartsNorRetriesNorIsDropped(string retryDelays)
    {
        var handler = new GatedHandler("second");
        var load = new TaskCompletionSource<StateObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var test = new ShutdownTest(retryDelays, handler) { Load = load.Task };
        test.Consume().Fail(stall: true);
        await test.Service.StartAsync(default);
        await Until(() => test.Service.ExecuteTask!.IsCompleted);
        var update = Update(test.Service, new() { PlayerId = "loading", Kind = UpdateMessage.UpdateKind.CHAT });

        test.StopHost();
        await test.StopService().WaitAsync(TimeSpan.FromSeconds(10));
        load.SetResult(new StateObject());
        await Until(() => update.IsCompleted || test.LogLines.Any(line => line.Contains("failed update state")));

        handler.Players.Should().BeEmpty();
        test.LogLines.Should().NotContain(line => line.Contains("failed update state") || line.Contains("Dropping update"));
        update.Exception!.InnerException!.GetType().Name.Should().Be("UpdatesStoppedException");
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StopAsync_UpdateEndsAfterTheFlush_IsNeitherCommittedNorDropped(bool failsItsLastAttempt)
    {
        var handler = new GatedHandler("first") { FailFor = failsItsLastAttempt ? "late" : null };
        using var test = new ShutdownTest(",", handler);
        var consumer = test.Consume(("late", 0));
        await test.Service.StartAsync(default);
        await handler.Started("late");

        test.StopHost();
        var stop = test.StopService();
        test.Clock.Advance(TimeSpan.FromSeconds(25));
        await test.FlushStarted();
        await Until(() => test.Clock.HasTimerWithin(TimeSpan.FromSeconds(3)));
        test.Clock.Advance(TimeSpan.FromSeconds(3));
        await stop.WaitAsync(TimeSpan.FromSeconds(10));
        handler.Release("late");
        await Until(() => consumer.Rewound || !consumer.Committed.IsEmpty);

        consumer.Committed.Should().BeEmpty();
        test.Saved.Should().BeEmpty();
        test.LogLines.Should().NotContain(line => line.Contains("Dropping update"));
    }

    // the flush waits for the lock, so a mark that is cleared before the last check would let it save the state
    [TestCase(false)]
    [TestCase(true)]
    public async Task StopAsync_LastHandlerEndsWhileTheFlushWaits_InterruptedStateIsNotSaved(bool failsItsLastAttempt)
    {
        var handler = new GatedHandler("first") { FailFor = failsItsLastAttempt ? "late" : null };
        using var test = new ShutdownTest(",", handler);
        var consumer = test.Consume(("late", 0));
        await test.Service.StartAsync(default);
        await handler.Started("late");

        test.StopHost();
        var stop = test.StopService();
        test.Clock.Advance(TimeSpan.FromSeconds(25));
        await test.FlushStarted();
        handler.Release("late");
        await stop.WaitAsync(TimeSpan.FromSeconds(10));
        await Until(() => consumer.Rewound || !consumer.Committed.IsEmpty);

        test.Started.Should().Be(0);
        consumer.Committed.Should().BeEmpty();
        test.LogLines.Should().ContainSingle(line => line.Contains("1 skipped (update interrupted)"));
    }

    [Test]
    public async Task StopAsync_UpdateDroppedDuringTheDrain_DoesNotKeepItsStateFromBeingSaved()
    {
        var handler = new GatedHandler("first") { FailFor = "dropped" };
        using var test = new ShutdownTest(",", handler);
        var consumer = test.Consume(("dropped", 0));
        await test.Service.StartAsync(default);
        await handler.Started("dropped");

        test.StopHost();
        var stop = test.StopService();
        handler.Release("dropped");
        await Until(() => stop.IsCompleted || test.Clock.HasTimerWithin(TimeSpan.FromSeconds(1)));

        test.Saved.Keys.Should().BeEquivalentTo("dropped");
        await stop;
        consumer.Committed.Should().ContainKey(0);
        test.LogLines.Should().ContainSingle(line => line.Contains("Dropping update"));
    }

    [Test]
    public async Task StopAsync_BatchEndsDuringTheDrain_EvictsNoState()
    {
        var handler = new GatedHandler("first");
        using var test = new ShutdownTest(handler);
        test.AddStates(200); // never accessed, so a cleanup would remove all of them
        test.Consume(("drained", 0));
        await test.Service.StartAsync(default);
        await handler.Started("drained");

        test.StopHost();
        var stop = test.StopService();
        handler.Release("drained");
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        test.Saved.Should().HaveCount(201);
    }

    [Test]
    public async Task StopAsync_NoConsumeTask_IsHandledLikeARunningConsumer()
    {
        var handler = new GatedHandler("first") { FailFor = "retrying" };
        using var test = new ShutdownTest(handler);
        test.AddStates(1);
        var update = Update(test.Service, new() { PlayerId = "retrying", Kind = UpdateMessage.UpdateKind.CHAT });
        handler.Release("retrying");
        await Until(() => test.WaitsForRetry("retrying"));
        test.Service.ExecuteTask.Should().BeNull();

        test.StopHost();
        await test.StopService().WaitAsync(TimeSpan.FromSeconds(10));
        test.Clock.Advance(TimeSpan.FromSeconds(10));
        await Task.WhenAny(update, handler.Started("retrying", 2));

        test.Saved.Keys.Should().BeEquivalentTo("player0");
        test.Calls.Should().Equal("StopSavingUnfinishedStates", "ForceSave");
        handler.Players.Should().ContainSingle("the retry may not start");
    }

    [Test]
    public async Task StopAsync_SaveFails_OtherStatesAndTheSummaryFollow()
    {
        using var test = new ShutdownTest(new FailingHandler(0)) { FailingPlayer = "player0" };
        test.AddStates(30);

        test.StopHost();
        await test.StopService().WaitAsync(TimeSpan.FromSeconds(10));

        test.Saved.Should().HaveCount(29);
        test.IsUnlocked("player0").Should().BeTrue();
        test.LogLines.Should().ContainSingle(line => line.Contains("29/30 states saved") && line.Contains("1 failed"));
    }

    [TestCase(22)]
    [TestCase(24.5)]
    public async Task StopAsync_SaveStartedBeforeTheHostLimit_IsAwaitedPastTheLateLimit(double flushStart)
    {
        using var test = new ShutdownTest(new GatedHandler("first")) { SaveTime = TimeSpan.FromSeconds(29 - flushStart) };
        test.AddStates(1);
        test.StopHost();
        test.Clock.Advance(TimeSpan.FromSeconds(flushStart));

        var stop = test.StopService();
        await Until(() => test.Started == 1);
        test.Clock.Advance(TimeSpan.FromSeconds(28.5 - flushStart));
        await Task.WhenAny(stop, Task.Delay(100));
        stop.IsCompleted.Should().BeFalse("main waits for this save too");
        test.Clock.Advance(TimeSpan.FromSeconds(0.5));
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        test.Saved.Keys.Should().BeEquivalentTo("player0");
        test.LogLines.Should().ContainSingle(line => line.Contains("1/1 states saved") && line.Contains("0 still running"));
    }

    [Test]
    public async Task StopAsync_LateSavesFreeTheirSlotsAtTheLimit_NoWaitingSaveStarts()
    {
        using var test = new ShutdownTest(new GatedHandler("first")) { SaveTime = TimeSpan.FromHours(1) };
        // holds the flush right after the slots are freed until the waiting save has started or given up
        test.AfterLateSavesEnd(() => test.Started > 20 || test.LogLines.Any(line => line.StartsWith("no time left")));
        test.AddStates(21);
        test.StopHost();
        test.Clock.Advance(TimeSpan.FromSeconds(27));

        var stop = test.StopService();
        test.Started.Should().Be(20, "without a consumer the call only returns once the flush waits");
        // two timers are due at 28s: the end of the wait fires before the one that cancels new saves
        test.Clock.AdvanceAndFireNewest(TimeSpan.FromSeconds(1));
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        test.Started.Should().Be(20);
        test.LogLines.Should().ContainSingle(line => line.Contains("1 not started in time") && line.Contains("20 still running"));
    }

    // 20 saves at a time take 2s each and may start until 25s after the host began to stop, as on main
    [TestCase(0, 260)]
    [TestCase(10, 160)]
    public async Task StopAsync_SlowDatabase_UsesExactlyTheTimeThatIsLeft(int usedByOtherServices, int expected)
    {
        using var test = new ShutdownTest(new FailingHandler(0)) { SaveTime = TimeSpan.FromSeconds(2) };
        test.AddStates(1000);
        test.StopHost();
        test.Clock.Advance(TimeSpan.FromSeconds(usedByOtherServices));

        var stop = test.StopService();
        for (var started = 20; started <= expected; started += 20)
        {
            await Until(() => test.Started == started);
            test.Clock.Advance(TimeSpan.FromSeconds(2));
        }
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        test.Saved.Should().HaveCount(expected);
        test.Clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(28));
    }

    [Test]
    public async Task StopAsync_DrainEndsInTheLastTwoSeconds_SavesMayStartForTwoSeconds()
    {
        var handler = new GatedHandler("first");
        using var test = new ShutdownTest(handler) { SaveTime = TimeSpan.FromSeconds(0.75) };
        test.AddStates(100);
        test.Consume(("drained", 0));
        await test.Service.StartAsync(default);
        await handler.Started("drained");

        test.StopHost();
        var stop = test.StopService();
        test.Clock.Advance(TimeSpan.FromSeconds(24));
        handler.Release("drained");
        // 20 saves at a time start at 24s, 24.75s and 25.5s, the next ones would start after 26s
        for (var started = 20; started <= 60; started += 20)
        {
            await Until(() => test.Started == started);
            test.Clock.Advance(TimeSpan.FromSeconds(0.75));
        }
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        test.Saved.Should().HaveCount(60);
        test.Started.Should().Be(60);
    }

    [Test]
    public void HostShutdownTimeout_Is25Seconds()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"] = "http://127.0.0.1:4318"
        }).Build();
        var collection = new ServiceCollection().AddSingleton<IConfiguration>(config);
        new Startup(config).ConfigureServices(collection);
        using var services = collection.BuildServiceProvider();

        services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout.Should().Be(TimeSpan.FromSeconds(25));
    }

    [Test]
    public async Task StopAsync_WaitsForLocks_ButNeverSavesHeldAnonymousOrUnloadedStates()
    {
        using var test = new ShutdownTest(new FailingHandler(0));
        test.AddStates(32);
        test.Service.States["anonymous"] = new StateObject { PlayerId = StateObject.AnonymousId };
        test.Service.States["unloaded"] = new StateObject();
        // more held locks than parallel saves; player30 is released later, player31 is free
        var locks = Enumerable.Range(0, 31).Select(i => test.Service.States["player" + i].Lock).ToList();
        locks.ForEach(l => l.Wait());

        test.StopHost();
        var stop = test.StopService();
        await Until(() => test.Saved.ContainsKey("player31"));
        test.Clock.Advance(TimeSpan.FromMilliseconds(500));
        locks[30].Release();
        await Until(() => test.Saved.ContainsKey("player30"));
        stop.IsCompleted.Should().BeFalse("the other locks may still be released");
        test.Clock.Advance(TimeSpan.FromSeconds(25));
        await stop.WaitAsync(TimeSpan.FromSeconds(10));
        locks.Take(30).ToList().ForEach(l => l.Release());

        test.Saved.Keys.Should().BeEquivalentTo("player30", "player31");
        test.LogLines.Should().ContainSingle(line => line.Contains("2/32 states saved") && line.Contains("30 skipped (lock held)"));
    }

    [TestCase(24.5)]
    [TestCase(25.5)]
    public async Task StopAsync_TimeAlreadyUsed_MakesOneAttemptThatEndsWithinTheGracePeriod(double usedByOtherServices)
    {
        var handler = new StuckLoadHandler();
        using var test = new ShutdownTest(handler) { HangingPlayer = "player0" };
        test.AddStates(2);
        await test.Service.StartAsync(default);
        await handler.Loading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        test.StopHost();
        test.Clock.Advance(TimeSpan.FromSeconds(usedByOtherServices));

        var stop = test.StopService();
        if (usedByOtherServices < 25)
            test.Clock.Advance(TimeSpan.FromSeconds(25 - usedByOtherServices)); // the consumer may use this time
        // a timer set while the clock moves would be due too late
        await Until(() => test.Saved.ContainsKey("player1") && test.Clock.HasTimerAt(TimeSpan.FromSeconds(28)));
        test.Clock.Advance(TimeSpan.FromSeconds(28) - test.Clock.Elapsed);
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        test.Saved.Keys.Should().BeEquivalentTo("player1");
        test.LogLines.Should().ContainSingle(line => line.Contains("1 still running"));
    }

    [TestCase(28)]
    [TestCase(29)]
    public async Task StopAsync_NoTimeLeft_StartsNoSave(int usedByOtherServices)
    {
        using var test = new ShutdownTest(new FailingHandler(0));
        test.AddStates(2);
        test.StopHost();
        test.Clock.Advance(TimeSpan.FromSeconds(usedByOtherServices));

        await test.StopService().WaitAsync(TimeSpan.FromSeconds(10));

        // the clock no longer moves, so no timer can fire: the limit has to apply before the first save
        test.Started.Should().Be(0);
        test.LogLines.Should().ContainSingle(line => line.Contains("0/2 states saved") && line.Contains("2 not started in time"));
    }

    private static Task<bool> Update(PlayerStateBackgroundService service, UpdateMessage msg)
        => (Task<bool>)typeof(PlayerStateBackgroundService)
            .GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(service, new object[] { msg, 0 })!;

    private static PlayerStateBackgroundService ServiceWithOnlyChatHandler(UpdateListener handler, string retryDelaysMs,
        IPersistenceService? persistence = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["UPDATE_RETRY_DELAYS_MS"] = retryDelaysMs })
            .Build();
        var service = new PlayerStateBackgroundService(new MockingServices(), config, NullLogger<PlayerStateBackgroundService>.Instance,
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
    private class MockingServices : IServiceProvider, IServiceScopeFactory, IServiceScope
    {
        public IServiceProvider ServiceProvider => this;
        public IServiceScope CreateScope() => this;
        public void Dispose() { }

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IServiceScopeFactory))
                return this;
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

    private static async Task Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10))
                throw new TimeoutException("condition was not met");
            await Task.Delay(5);
        }
    }

    private class StuckLoadHandler : UpdateListener
    {
        public TaskCompletionSource Loading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task Load(CancellationToken stoppingToken)
        {
            Loading.TrySetResult();
            return new TaskCompletionSource().Task;
        }

        public override Task Process(UpdateArgs args) => Task.CompletedTask;
    }

    /// <summary>
    /// The first handler waits until the test releases the player's nth run, then each appends its name to the state.
    /// </summary>
    private class GatedHandler(string name) : UpdateListener
    {
        private readonly ConcurrentDictionary<(string, int), TaskCompletionSource> started = new();
        private readonly ConcurrentDictionary<(string, int), TaskCompletionSource> released = new();
        private readonly ConcurrentDictionary<string, int> runs = new();
        public ConcurrentQueue<string> Players { get; } = new();
        public string? FailFor { get; set; }

        public Task Started(string player, int run = 1) => Get(started, player, run).Task.WaitAsync(TimeSpan.FromSeconds(10));
        public void Release(string player, int run = 1) => Get(released, player, run).TrySetResult();

        public override async Task Process(UpdateArgs args)
        {
            var player = args.msg.PlayerId;
            var run = runs.AddOrUpdate(player, 1, (_, previous) => previous + 1);
            Players.Enqueue(player);
            Get(started, player, run).TrySetResult();
            if (name == "first")
                await Get(released, player, run).Task;
            if (player == FailFor)
                throw new InvalidOperationException("synthetic");
            args.currentState.McInfo.Name = (args.currentState.McInfo.Name + " " + name).Trim();
        }

        private static TaskCompletionSource Get(ConcurrentDictionary<(string, int), TaskCompletionSource> all, string player, int run)
            => all.GetOrAdd((player, run), _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    /// <summary>
    /// The real service on a fake clock. Members the base version lacks are only used by name, so the file compiles there too.
    /// </summary>
    private sealed class ShutdownTest : IPersistenceService, ILogger<PlayerStateBackgroundService>, IDisposable
    {
        private readonly Mock<PlayerStateBackgroundService> mock;
        private readonly ApplicationLifetime lifetime = new(NullLogger<ApplicationLifetime>.Instance);
        private CancellationTokenSource? hostTimeout;
        private FakeConsumer? consumer;
        private int started;

        public FakeClock Clock { get; } = new();
        public PlayerStateBackgroundService Service => mock.Object;
        public ConcurrentDictionary<string, string> Saved { get; } = new();
        public ConcurrentQueue<string> LogLines { get; } = new();
        public int Started => Volatile.Read(ref started);
        public TimeSpan SaveTime { get; init; }
        public string? HangingPlayer { get; init; }
        public string? FailingPlayer { get; init; }
        /// <summary>When set, the service's saves go here instead of into <see cref="Saved"/>.</summary>
        public IPersistenceService? Persistence { get; init; }
        public Task<StateObject>? Load { get; init; }
        public ConcurrentQueue<string> Calls { get; } = new();
        public IConfiguration Config { get; }

        public ShutdownTest(params UpdateListener[] chatHandlers) : this("10000", chatHandlers)
        {
        }

        public ShutdownTest(string retryDelays, params UpdateListener[] chatHandlers)
        {
            Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["UPDATE_RETRY_DELAYS_MS"] = retryDelays,
                ["STATE_UPDATE_BATCH_SIZE_PER_PARTITION"] = "1",
                ["KAFKA_GROUP_ID"] = "test",
                ["KAFKA:BROKERS"] = "127.0.0.1:1"
            }).Build();
            var available = new object[] { new MockingServices(), Config, this, new ActivitySource("test"), NullLoggerFactory.Instance, Clock, lifetime };
            var args = typeof(PlayerStateBackgroundService).GetConstructors().Single().GetParameters()
                .Select(p => available.FirstOrDefault(p.ParameterType.IsInstanceOfType)).ToArray();
            mock = new Mock<PlayerStateBackgroundService>(args!) { CallBase = true };
            var handlers = (ConcurrentDictionary<UpdateMessage.UpdateKind, List<UpdateListener>>)typeof(PlayerStateBackgroundService)
                .GetField("Handlers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Service)!;
            handlers.Clear();
            handlers[UpdateMessage.UpdateKind.CHAT] = chatHandlers.ToList();
        }

        public void AddStates(int count)
        {
            for (var i = 0; i < count; i++)
                Service.States["player" + i] = new StateObject { PlayerId = "player" + i };
        }

        /// <summary>Like the host: signals the stop and starts the timeout all services share.</summary>
        public void StopHost()
        {
            hostTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(25), Clock);
            lifetime.StopApplication();
        }

        public Task StopService() => Service.StopAsync(hostTimeout!.Token);

        public Task FlushStarted() => Until(() => LogLines.Any(line => line.StartsWith("Shutdown: flushing")));

        public bool IsUnlocked(string player) => Service.States[player].Lock.CurrentCount == 1;

        /// <summary>Doesn't use the retry's timer, which isn't on the fake clock in the base version.</summary>
        public bool WaitsForRetry(string player)
            => LogLines.Any(line => line.StartsWith("failed update state for " + player)) && IsUnlocked(player);

        public void AfterLateSavesEnd(Func<bool> condition)
            => mock.Protected().Setup("EndLateSaves", ItExpr.IsAny<TaskCompletionSource>())
                .Callback((TaskCompletionSource lateSavesEnd) =>
                {
                    lateSavesEnd.SetResult();
                    if (!SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10)))
                        throw new TimeoutException("the waiting save neither started nor gave up");
                });

        /// <summary>Runs the library's real partitioned consume loop on a fake consumer holding these records.</summary>
        public FakeConsumer Consume(params (string Player, int Partition)[] records)
        {
            consumer = FakeConsumer.Create(records);
            mock.Protected().Setup<Task>("TestCassandraConnection").Returns(Task.CompletedTask);
            mock.Protected().Setup<Task>("ConsumeBatches", ItExpr.IsAny<ConsumerConfig>(),
                    ItExpr.IsAny<Func<TopicPartition, IEnumerable<UpdateMessage>, Task>>(), ItExpr.IsAny<CancellationToken>(),
                    ItExpr.IsAny<int>(), ItExpr.IsAny<Action<IEnumerable<TopicPartition>>>(), ItExpr.IsAny<TimeSpan>())
                .Returns((ConsumerConfig config, Func<TopicPartition, IEnumerable<UpdateMessage>, Task> action, CancellationToken token,
                    int batchSize, Action<IEnumerable<TopicPartition>> revoked, TimeSpan _) => Task.Factory.StartNew(
                        () => consumer.RunRealLoop(config, action, batchSize, revoked, token), TaskCreationOptions.LongRunning));
            return consumer;
        }

        public Task<StateObject> GetStateObject(string playerId) => Load ?? Task.FromResult(new StateObject());
        public Task SaveStateObject(StateObject stateObject) => Task.CompletedTask;
        public Task DeleteStateObject(string playerId) => Task.CompletedTask;

        public void StopSavingUnfinishedStates()
        {
            Calls.Enqueue("StopSavingUnfinishedStates");
            // by name, as the base version lacks it
            Persistence?.GetType().GetMethod(nameof(StopSavingUnfinishedStates))!.Invoke(Persistence, null);
        }

        public async Task ForceSave(StateObject state)
        {
            Calls.Enqueue("ForceSave");
            // the timer has to exist before the test sees the save and advances the clock
            var wait = SaveTime > TimeSpan.Zero ? Task.Delay(SaveTime, Clock) : Task.CompletedTask;
            Interlocked.Increment(ref started);
            if (Persistence != null)
                await Persistence.ForceSave(state);
            if (state.PlayerId == FailingPlayer)
                throw new InvalidOperationException("synthetic");
            if (state.PlayerId == HangingPlayer)
                await new TaskCompletionSource().Task;
            await wait;
            Saved[state.PlayerId] = state.McInfo.Name;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> format)
            => LogLines.Enqueue(format(state, e));

        public void Dispose()
        {
            consumer?.Fail(); // ends the loop thread when a batch is still running
            hostTimeout?.Dispose();
        }
    }

    /// <summary>In-memory consumer, so the library's loop needs no broker.</summary>
    public class FakeConsumer : DispatchProxy
    {
        private const string Topic = "updates";
        private readonly ConcurrentQueue<ConsumeResult<Ignore, UpdateMessage>> records = new();
        private List<TopicPartition> assignment = new();
        private Exception? error;
        private bool stalled;
        private int built;
        public int Built => Volatile.Read(ref built);
        /// <summary>True once a batch has failed, its records will be consumed again.</summary>
        public bool Rewound { get; private set; }
        /// <summary>Committed offset (the next one to consume) by partition.</summary>
        public ConcurrentDictionary<int, long> Committed { get; } = new();

        public static FakeConsumer Create((string Player, int Partition)[] records)
        {
            var fake = (FakeConsumer)(object)Create<IConsumer<Ignore, UpdateMessage>, FakeConsumer>();
            foreach (var partition in records.GroupBy(r => r.Partition))
            {
                fake.assignment.Add(new TopicPartition(Topic, partition.Key));
                var offset = 0;
                foreach (var (player, _) in partition)
                    fake.records.Enqueue(new()
                    {
                        Topic = Topic, Partition = partition.Key, Offset = offset++,
                        Message = new() { Value = new() { PlayerId = player, Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = DateTime.UtcNow } }
                    });
            }
            return fake;
        }

        /// <summary>
        /// The next consume throws, so the loop closes its consumer while batches still run. A stall is then rethrown:
        /// the library detects real ones on its own clock, but they leave its loop in the same way.
        /// </summary>
        public void Fail(bool stall = false)
        {
            stalled = stall;
            Volatile.Write(ref error, new InvalidOperationException("synthetic consume error"));
        }

        public void RunRealLoop(ConsumerConfig config, Func<TopicPartition, IEnumerable<UpdateMessage>, Task> action, int batchSize,
            Action<IEnumerable<TopicPartition>> revoked, CancellationToken token)
        {
            var loop = typeof(Kafka.KafkaConsumer)
                .GetMethod("ConsumePartitionedParallelBatchThread", BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(typeof(UpdateMessage));
            // the factory takes an internal type, a method with an object parameter can still be bound to it
            var factoryType = loop.GetParameters().Single(p => p.Name == "createConsumer").ParameterType;
            var factory = Delegate.CreateDelegate(factoryType, this, typeof(FakeConsumer).GetMethod(nameof(Build))!);
            loop.Invoke(null, new object?[] { config, new[] { Topic }, action, batchSize, revoked, null, factory, null, token });
            if (stalled)
                throw new TimeoutException("synthetic stall while lagging");
        }

        public IConsumer<Ignore, UpdateMessage> Build(ConsumerConfig config, object handlers)
        {
            Interlocked.Increment(ref built);
            return (IConsumer<Ignore, UpdateMessage>)(object)this;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "Consume":
                    if (Interlocked.Exchange(ref error, null) is { } failure)
                        throw failure;
                    if (records.TryDequeue(out var record))
                        return record;
                    if (args![0] is not TimeSpan wait || wait > TimeSpan.Zero)
                        Thread.Sleep(2);
                    return null;
                case "Commit" when args is [IEnumerable<TopicPartitionOffset> offsets]:
                    foreach (var offset in offsets)
                        Committed[offset.Partition.Value] = offset.Offset.Value;
                    return null;
                case "Seek":
                    Rewound = true;
                    return null;
                case "get_Assignment":
                    return assignment.ToList();
                default:
                    var type = method.ReturnType;
                    return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
            }
        }
    }

    /// <summary>Time only moves in <see cref="Advance"/>, which fires the due timers in order.</summary>
    private class FakeClock : TimeProvider
    {
        private readonly List<FakeTimer> timers = new();
        private long now;

        public TimeSpan Elapsed => TimeSpan.FromTicks(GetTimestamp());
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref now);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan time)
        {
            var end = GetTimestamp() + time.Ticks;
            while (NextDue(end) is { } timer)
                timer.Fire();
            Interlocked.Exchange(ref now, end);
        }

        public bool HasTimerWithin(TimeSpan time)
        {
            lock (timers)
                return timers.Any(t => t.Due <= GetTimestamp() + time.Ticks);
        }

        public bool HasTimerAt(TimeSpan due)
        {
            lock (timers)
                return timers.Any(t => t.Due == due.Ticks);
        }

        /// <summary>Timers that are due together can fire in any order, this fires only the one set last.</summary>
        public void AdvanceAndFireNewest(TimeSpan time)
        {
            var end = Interlocked.Add(ref now, time.Ticks);
            FakeTimer newest;
            lock (timers)
            {
                newest = timers.Last(t => t.Due <= end);
                timers.Remove(newest);
            }
            newest.Fire();
        }

        private FakeTimer? NextDue(long end)
        {
            lock (timers)
            {
                var next = timers.Where(t => t.Due <= end).MinBy(t => t.Due);
                if (next == null)
                    return null;
                timers.Remove(next);
                Interlocked.Exchange(ref now, Math.Max(now, next.Due));
                return next;
            }
        }

        private class FakeTimer(FakeClock clock, Action fire) : ITimer
        {
            public long Due { get; private set; }
            public void Fire() => fire();

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock.timers)
                {
                    clock.timers.Remove(this);
                    if (dueTime == Timeout.InfiniteTimeSpan)
                        return true;
                    Due = clock.GetTimestamp() + dueTime.Ticks;
                    clock.timers.Add(this);
                }
                return true;
            }

            public void Dispose() => Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)))
            Interlocked.CompareExchange(ref target, value, current);
    }
}
