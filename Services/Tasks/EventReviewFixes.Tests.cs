using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Mayor.Client.Model;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Recommendations;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Evidence floors of the event pools: few hours or few players are no rate, a thin bucket does not beat everyone.</summary>
public class EventPoolEvidenceTests
{
    private static readonly MethodTask Task = (MethodTask)new TaskRegistry().GetByName("End Stone Mining");
    private static readonly EventLootSet Set = EventOnlyLoot.ByKey(EventOnlyLoot.SpookyFestivalKey);

    private static BucketAggregate Pool(int players, double secondsEach, double candy)
    {
        var agg = new BucketAggregate();
        agg.Events[Set.Key] = new EventAggregate
        {
            PlayerSeconds = Enumerable.Range(0, players).ToDictionary(i => "p" + i, _ => secondsEach),
            ItemCounts = new() { ["PURPLE_CANDY"] = candy }
        };
        return agg;
    }

    [Test]
    public void HalfAnEventHour_IsNoEvidence_EvenFromEnoughPlayers()
        => EventBonuses.PoolOf(Set, Task, null, Pool(3, 600, 5)).Should().BeNull();

    [Test]
    public void AnHourFromThreePlayers_IsEnoughForTheGlobalPool()
        => EventBonuses.PoolOf(Set, Task, null, Pool(3, 1200, 5)).Should().NotBeNull();

    [Test]
    public void ABucketOfThreePlayers_DoesNotBeatTheGlobalPool()
    {
        var bucket = Pool(3, 1200, 500);
        var global = Pool(12, 1200, 10);

        EventBonuses.PoolOf(Set, Task, bucket, global).Should().BeSameAs(global.Events[Set.Key]);
    }

    [Test]
    public void ABucketWithManyPlayers_BeatsTheGlobalPool()
    {
        var bucket = Pool(EventBonuses.MinBucketContributors, 1200, 500);

        EventBonuses.PoolOf(Set, Task, bucket, Pool(30, 1200, 10)).Should().BeSameAs(bucket.Events[Set.Key]);
    }
}

/// <summary>The mayor stamps and the term change lag: a stale mayor is never taken for the new term's.</summary>
public class MayorFreshnessTests
{
    private sealed class Clock(DateTime now) : TimeProvider
    {
        public DateTime Now = now;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private static readonly DateTime TermStart = SkyblockCalendar.MayorTermEnd(EventTimes.CandyEnd);

    private static Task<CoflnetSkyMayorModelsModelCandidate> Candidate(string name)
        => Task.FromResult(new CoflnetSkyMayorModelsModelCandidate { Key = name.ToLowerInvariant(), Name = name, Perks = [new() { Name = "Perk", Description = "" }] });

    private static (CurrentMayorService Service, Queue<Func<Task<CoflnetSkyMayorModelsModelCandidate>>> Answers, Mock<Mayor.Client.Api.IMayorApi> Api)
        Make(Clock clock)
    {
        var answers = new Queue<Func<Task<CoflnetSkyMayorModelsModelCandidate>>>();
        var api = new Mock<Mayor.Client.Api.IMayorApi>();
        api.Setup(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).Returns(() => answers.Dequeue()());
        return (new CurrentMayorService(api.Object, NullLogger<CurrentMayorService>.Instance,
            Mock.Of<Mayor.Client.Api.IElectionPeriodsApi>(), clock), answers, api);
    }

    [Test]
    public async Task LoadedAt_IsTakenBeforeTheSlowCall_NotWhenItReturns()
    {
        var clock = new Clock(TermStart.AddHours(-2));
        var (service, answers, _) = Make(clock);
        answers.Enqueue(() =>
        {
            clock.Now += TimeSpan.FromSeconds(30);
            return Candidate("Cole");
        });

        var mayor = await service.GetCurrentMayorSnapshot();

        mayor.LoadedAt.Should().Be(TermStart.AddHours(-2));
    }

    [Test]
    public async Task AnAnswerInTheLagAfterATermChange_IsUnknown_UnlessItNamesAnotherMayor()
    {
        var clock = new Clock(TermStart.AddHours(-2));
        var (service, answers, _) = Make(clock);
        answers.Enqueue(() => Candidate("Cole"));
        await service.GetCurrentMayorSnapshot();
        clock.Now = TermStart.AddMinutes(5);
        service.RequestRefresh();
        answers.Enqueue(() => Candidate("Cole")); // the service still names the old mayor
        var events = new SkyblockEventClock(service, clock);
        await service.GetCurrentMayorSnapshot();
        await Task.Delay(50);

        var stillOld = await events.CurrentMayor();

        stillOld.Should().BeNull("a mayor loaded within the lag after the term start may be the previous term's");

        clock.Now = TermStart.AddMinutes(20);
        service.RequestRefresh();
        answers.Enqueue(() => Candidate("Diana"));
        await service.GetCurrentMayorSnapshot();
        await Task.Delay(50);
        (await events.CurrentMayor()).Name.Should().Be("diana");
    }

    [Test]
    public async Task ADifferentMayor_InTheLag_IsTrustedAtOnce()
    {
        var clock = new Clock(TermStart.AddHours(-2));
        var (service, answers, _) = Make(clock);
        answers.Enqueue(() => Candidate("Cole"));
        await service.GetCurrentMayorSnapshot();
        clock.Now = TermStart.AddMinutes(5);
        service.RequestRefresh();
        answers.Enqueue(() => Candidate("Diana"));
        await service.GetCurrentMayorSnapshot();
        await Task.Delay(50);

        (await new SkyblockEventClock(service, clock).CurrentMayor()).Name.Should().Be("diana");
    }

    [Test]
    public async Task RequestedRefresh_RespectsTheFailureBackoff()
    {
        var clock = new Clock(TermStart.AddHours(-2));
        var (service, answers, api) = Make(clock);
        answers.Enqueue(() => Candidate("Cole"));
        await service.GetCurrentMayorSnapshot();
        clock.Now += TimeSpan.FromHours(2);
        answers.Enqueue(() => Task.FromException<CoflnetSkyMayorModelsModelCandidate>(new Exception("down")));
        await service.GetCurrentMayorSnapshot(); // starts the refresh that fails
        await Task.Delay(50);

        for (var i = 0; i < 5; i++)
        {
            clock.Now += TimeSpan.FromSeconds(15);
            service.RequestRefresh();
            await service.GetCurrentMayorSnapshot();
        }

        api.Verify(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Test]
    public async Task LoadedMayor_NeverWaitsForTheMayorService()
    {
        var clock = new Clock(EventTimes.CandyStart);
        var (service, answers, api) = Make(clock);
        var hanging = new TaskCompletionSource<CoflnetSkyMayorModelsModelCandidate>();
        answers.Enqueue(() => hanging.Task);
        var events = new SkyblockEventClock(service, clock);

        var watch = Stopwatch.StartNew();
        var mayor = events.LoadedMayor();

        watch.ElapsedMilliseconds.Should().BeLessThan(200);
        mayor.Should().BeNull("not loaded yet is unknown");
        api.Verify(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once, "but a load is started");
        hanging.SetResult(await Candidate("Cole"));
        await Task.Delay(50);
        events.LoadedMayor().Name.Should().Be("cole");
    }
}

/// <summary>Folding a period must not wait on the mayor service.</summary>
public class EventFoldMayorTests
{
    private sealed class FakeAggregates : TaskAggregateService
    {
        public FakeAggregates() : base(new Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance) { }
        public override System.Threading.Tasks.Task AddRealized(string playerUuid, string task, DateTime foldTime, long value)
            => System.Threading.Tasks.Task.CompletedTask;
        public override Task<TaskPlayerStatRow> GetPlayerStat(string playerUuid, string task) => Task.FromResult<TaskPlayerStatRow>(null);
        public override Task UpsertPlayerStat(TaskPlayerStatRow row) => Task.CompletedTask;
    }

    [Test]
    public async Task Fold_WithAHangingMayorService_DoesNotWait()
    {
        var api = new Mock<Mayor.Client.Api.IMayorApi>();
        api.Setup(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<CoflnetSkyMayorModelsModelCandidate>().Task);
        var events = new SkyblockEventClock(new CurrentMayorService(api.Object, NullLogger<CurrentMayorService>.Instance,
            Mock.Of<Mayor.Client.Api.IElectionPeriodsApi>()));
        var transactions = new Mock<ITransactionService>();
        transactions.Setup(t => t.GetTransactions(It.IsAny<Guid>(), It.IsAny<TimeSpan>(), It.IsAny<DateTime>()))
            .Returns(Task.FromResult<IEnumerable<Transaction>>(new List<Transaction>()));
        var folder = new TaskPeriodFolder(new FakeAggregates(), new StatScoreService(null, NullLogger<StatScoreService>.Instance), new TaskRegistry(),
            new CoinValueRegistry(new Mock<global::Cassandra.ISession>().Object, NullLogger<CoinValueRegistry>.Instance),
            transactions.Object, NullLogger<TaskPeriodFolder>.Instance, eventClock: events);
        var start = EventTimes.CandyStart.AddMinutes(5);
        var period = new Period
        {
            PlayerUuid = EventTimes.Player, Location = "The Barn", DetectedTask = "Barn Animals",
            StartTime = start, EndTime = start.AddMinutes(30), ItemsCollected = new() { ["LEATHER"] = 10 }
        };

        var watch = Stopwatch.StartNew();
        await folder.Fold(period, new StateObject(), new() { ["LEATHER"] = 100 });

        watch.ElapsedMilliseconds.Should().BeLessThan(500, "the 1 second mayor wait is not taken per fold");
    }
}

/// <summary>The Lapis Zombie veto must not take real mining periods.</summary>
public class LapisMiningVetoTests
{
    private static string NameAt(Dictionary<string, int> items, double minutes)
        => new TaskClassifier(new TaskRegistry()).Classify("Lapis Quarry", items, minutes)?.TaskName;

    [Test]
    public void ThirtyMinutesOfLapis_WithOneArmorPiece_StaysLapisMining()
        => NameAt(new() { ["INK_SACK:4"] = 2200, ["LAPIS_ARMOR_HELMET"] = 1 }, 30).Should().Be("Lapis Mining");

    [Test]
    public void TwoHelmetsAndShards_WithLittleLapis_StillGoToLapisZombie()
        => NameAt(new() { ["LAPIS_ARMOR_HELMET"] = 2, ["SHARD_LAPIS_ZOMBIE"] = 40, ["INK_SACK:4"] = 300 }, 10).Should().Be("Lapis Zombie (Hunting)");
}

/// <summary>The query value is the response cache key: one spelling per inclusion.</summary>
public class EventsQueryCanonicalTests
{
    [TestCase(null, true)]
    [TestCase("", true)]
    [TestCase("active", true)]
    [TestCase("ACTIVE", false)]
    [TestCase("mining_fiesta,spooky_festival", true)]
    [TestCase("spooky_festival,mining_fiesta", false)]
    [TestCase("Mining_Fiesta,spooky_festival", false)]
    [TestCase("mining_fiesta,mining_fiesta", false)]
    public void OnlyTheCanonicalSpelling_IsAccepted(string value, bool canonical)
        => EventInclusion.Parse(value).IsCanonical(value).Should().Be(canonical);
}
