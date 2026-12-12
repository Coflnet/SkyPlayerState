using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Recommendations;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Shared times: the Spooky candy days (Autumn 29-31) are one real hour.</summary>
internal static class EventTimes
{
    public static readonly DateTime CandyStart = SkyblockCalendar.NextStartOf(
        SkyblockCalendar.Day(SkyblockCalendar.Autumn, 29), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
    public static readonly DateTime CandyEnd = CandyStart.AddHours(1);
    public const string Player = "aadcde4ae0714253b0a562aa13c9900e";
}

/// <summary>
/// Event drops in a task that does not own the event are kept in a separate pool with the seconds the event ran, not thrown
/// away (user requirement 2026-12-08: "the event loot should be captured and stored separately to be factored in or not on
/// demand").
/// </summary>
public class EventCaptureFoldTests
{
    private class FakeAggregates : TaskAggregateService
    {
        public FakeAggregates() : base(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance) { }
        public override System.Threading.Tasks.Task AddRealized(string playerUuid, string task, DateTime foldTime, long value)
            => System.Threading.Tasks.Task.CompletedTask;
        public override Task<TaskPlayerStatRow> GetPlayerStat(string playerUuid, string task) => Task.FromResult<TaskPlayerStatRow>(null);
        public override Task UpsertPlayerStat(TaskPlayerStatRow row) => Task.CompletedTask;

        public TaskBucketAggregateRow Pending(string task)
            => Enumerable.Range(0, 4).Select(b => PendingRowForTest(task, (byte)b)).Single(r => r != null);
    }

    private static (TaskPeriodFolder Folder, FakeAggregates Aggregates) Make()
    {
        var aggregates = new FakeAggregates();
        var transactions = new Moq.Mock<ITransactionService>();
        transactions.Setup(t => t.GetTransactions(Moq.It.IsAny<Guid>(), Moq.It.IsAny<TimeSpan>(), Moq.It.IsAny<DateTime>()))
            .Returns(Task.FromResult<IEnumerable<Transaction>>(new List<Transaction>()));
        var folder = new TaskPeriodFolder(aggregates, new StatScoreService(null, NullLogger<StatScoreService>.Instance), new TaskRegistry(),
            new CoinValueRegistry(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<CoinValueRegistry>.Instance),
            transactions.Object, NullLogger<TaskPeriodFolder>.Instance);
        return (folder, aggregates);
    }

    private static readonly Dictionary<string, double> Prices = new() { ["LEATHER"] = 100, ["PURPLE_CANDY"] = 100_000 };

    private static Period Barn(DateTime start, int candy, string task = "Barn Animals") => new()
    {
        PlayerUuid = EventTimes.Player, Location = "The Barn", DetectedTask = task,
        StartTime = start, EndTime = start.AddMinutes(30),
        ItemsCollected = candy > 0 ? new() { ["LEATHER"] = 10, ["PURPLE_CANDY"] = candy } : new() { ["LEATHER"] = 10 }
    };

    [Test]
    public async Task CandyInBarnAnimalsDuringTheEvent_GoesToTheEventPool_NotTheCounts()
    {
        var (folder, aggregates) = Make();

        await folder.Fold(Barn(EventTimes.CandyStart.AddMinutes(5), 10), new StateObject(), Prices);

        var row = aggregates.Pending("Barn Animals");
        row.ItemCounts.Should().ContainKey("LEATHER").And.NotContainKey("PURPLE_CANDY");
        row.EventItemCounts.Should().Equal(new Dictionary<string, double> { ["spooky_festival|PURPLE_CANDY"] = 10 });
        row.EventPlayerSeconds.Should().Equal(new Dictionary<string, double> { [$"spooky_festival|{EventTimes.Player}"] = 1800 });
    }

    [Test]
    public async Task PeriodDuringTheEventWithoutCandy_StillAddsEventTime()
    {
        var (folder, aggregates) = Make();

        await folder.Fold(Barn(EventTimes.CandyStart.AddMinutes(5), 0), new StateObject(), Prices);

        var row = aggregates.Pending("Barn Animals");
        row.EventPlayerSeconds.Values.Should().Equal(1800);
        row.EventItemCounts.Should().BeEmpty();
    }

    [Test]
    public async Task PeriodOutsideTheEventWithoutCandy_AddsNoEventTime()
    {
        var (folder, aggregates) = Make();

        await folder.Fold(Barn(EventTimes.CandyEnd.AddHours(2), 0), new StateObject(), Prices);

        aggregates.Pending("Barn Animals").EventPlayerSeconds.Should().BeEmpty();
    }

    [Test]
    public async Task CandyOutsideTheWindow_ProvesNothing_AddsNoEventTimeAndNoDrops()
    {
        var (folder, aggregates) = Make();

        await folder.Fold(Barn(EventTimes.CandyEnd.AddHours(2), 1000), new StateObject(), Prices);

        var row = aggregates.Pending("Barn Animals");
        row.EventPlayerSeconds.Should().BeEmpty("bought or carried candy is no proof the event ran");
        row.EventItemCounts.Should().BeEmpty();
        row.ItemCounts.Should().NotContainKey("PURPLE_CANDY");
    }

    [Test]
    public void UncertainWindow_AddsNothing_SoTheRateIsNotBiasedUpward()
    {
        var task = (MethodTask)new TaskRegistry().GetByName("Mithril Mining");
        var period = new Period
        {
            StartTime = EventTimes.CandyEnd.AddHours(5), EndTime = EventTimes.CandyEnd.AddHours(5).AddMinutes(20)
        };
        var drops = new Dictionary<string, int> { ["GLOSSY_GEMSTONE"] = 2 };

        // no mayor known: the Fiesta may or may not run
        EventCapture.Of(period, drops, task, 1200, null).Should().BeEmpty("with drops");
        EventCapture.Of(period, new Dictionary<string, int>(), task, 1200, null).Should().BeEmpty("and without");
        // a Foxy term may schedule an extra Spooky Festival at an unknown time
        var foxy = new MayorSnapshot("foxy", [new MayorPerk("Extra Event", "Schedules an extra Spooky Festival")]);
        EventCapture.Of(period, new Dictionary<string, int> { ["PURPLE_CANDY"] = 3 }, task, 1200, foxy)
            .Should().NotContain(s => s.EventKey == EventOnlyLoot.SpookyFestivalKey);
    }

    private const long CandyId = 481_233;
    private static long FakeIdOf(string tag) => tag switch
    {
        "PURPLE_CANDY" => CandyId,
        "BROKEN" => throw new InvalidOperationException("unknown"),
        _ => 0
    };

    private static Transaction Receipt(long itemId, long amount, Transaction.TransactionType type = Transaction.TransactionType.TRADE)
        => new() { ItemId = itemId, Amount = amount, Type = Transaction.TransactionType.RECEIVE | type };

    [Test]
    public void PeriodWithTradedCandy_AfterTheReceiptsAreSubtracted_AddsNoSeconds()
    {
        var task = (MethodTask)new TaskRegistry().GetByName("Barn Animals");
        var period = Barn(EventTimes.CandyEnd.AddHours(2), 1000);
        var items = new Dictionary<string, int> { ["PURPLE_CANDY"] = 1000, ["LEATHER"] = 10 };

        TaskPeriodFolder.SubtractReceived(items, [Receipt(CandyId, 1000)], FakeIdOf, null).Should().NotContainKey("PURPLE_CANDY");
        EventCapture.Of(period, items, task, 1800, null).Should().BeEmpty();
    }

    [Test]
    public void SubtractReceived_NeverGoesBelowZero_AndIgnoresUnknownTags()
    {
        var items = new Dictionary<string, int> { ["PURPLE_CANDY"] = 5, ["LEATHER"] = 10, ["BROKEN"] = 3 };

        TaskPeriodFolder.SubtractReceived(items, [Receipt(CandyId, 50), Receipt(0, 4)], FakeIdOf, null);

        items.Should().BeEquivalentTo(new Dictionary<string, int> { ["LEATHER"] = 10, ["BROKEN"] = 3 });
    }

    [Test]
    public void SubtractReceived_KeepsNegativeCounts_OfCompactionInputsAndCosts()
    {
        var items = new Dictionary<string, int> { ["PURPLE_CANDY"] = -60, ["ENCHANTED_COAL"] = 1 };

        TaskPeriodFolder.SubtractReceived(items, [Receipt(CandyId, 100)], FakeIdOf, null);

        items["PURPLE_CANDY"].Should().Be(-60);
    }

    [Test]
    public void SubtractReceived_WithoutReceipts_NeverResolvesAnyTag()
    {
        var resolved = new List<string>();
        var items = new Dictionary<string, int> { ["PURPLE_CANDY"] = 5 };

        TaskPeriodFolder.SubtractReceived(items, [], t => { resolved.Add(t); return 0; }, null);

        resolved.Should().BeEmpty();
    }

    [Test]
    public void SubtractReceived_NeverResolvesPseudoTags()
    {
        var resolved = new List<string>();
        var items = new Dictionary<string, int> { [PseudoItems.SAFARI_LOOT_SHARE] = 5, ["PURPLE_CANDY"] = 5 };

        TaskPeriodFolder.SubtractReceived(items, [Receipt(CandyId, 1)], t => { resolved.Add(t); return FakeIdOf(t); }, null);

        resolved.Should().Equal("PURPLE_CANDY");
    }

    [Test]
    public void SubtractReceived_PartialReceipt_KeepsTheRest()
    {
        var items = new Dictionary<string, int> { ["PURPLE_CANDY"] = 30 };

        TaskPeriodFolder.SubtractReceived(items, [Receipt(CandyId, 12)], FakeIdOf, null);

        items["PURPLE_CANDY"].Should().Be(18);
    }

    [Test]
    public void ReceivedItems_OnlyKeepsTrades_BazaarAndAuctionAreDiscountedThroughChat()
    {
        var uuid = Guid.NewGuid();
        var end = DateTime.UtcNow;
        var transactions = new Moq.Mock<ITransactionService>();
        transactions.Setup(t => t.GetTransactions(uuid, Moq.It.IsAny<TimeSpan>(), end)).Returns(Task.FromResult<IEnumerable<Transaction>>(new List<Transaction>
        {
            Receipt(CandyId, 1), Receipt(CandyId, 2, Transaction.TransactionType.BAZAAR), Receipt(CandyId, 3, Transaction.TransactionType.AH)
        }));
        var folder = new TaskPeriodFolder(null, null, null, null, transactions.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TaskPeriodFolder>.Instance);

        var kept = folder.ReceivedItems(new Period { PlayerUuid = uuid.ToString(), StartTime = end.AddHours(-1), EndTime = end }).Result;

        kept.Should().ContainSingle().Which.Amount.Should().Be(1);
    }

    [Test]
    public void SpookyFishing_UsesTheLongerSeaCreatureWindow_LandTasksTheCandyDays()
    {
        var set = EventOnlyLoot.ByKey(EventOnlyLoot.SpookyFestivalKey);
        var beforeCandy = SkyblockCalendar.NextStartOf(SkyblockCalendar.Day(SkyblockCalendar.Autumn, 27), EventTimes.CandyEnd).AddMinutes(5);
        var fishing = (MethodTask)new TaskRegistry().GetByName("Bayou Fishing");

        set.WindowFor(fishing).Check(beforeCandy, null).Available.Should().BeTrue();
        set.WindowFor((MethodTask)new TaskRegistry().GetByName("Barn Animals")).Check(beforeCandy, null).Available.Should().BeFalse();
    }

    [Test]
    public void OutlierShare_IsCappedAtTheFactorTimesThePoolsOwnRate()
    {
        var task = (MethodTask)new TaskRegistry().GetByName("Barn Animals");
        var pool = new BucketAggregate();
        pool.Events[EventOnlyLoot.SpookyFestivalKey] = new EventAggregate
        {
            PlayerSeconds = new() { ["a"] = 3600, ["b"] = 3600, ["c"] = 3600 },
            ItemCounts = new() { ["PURPLE_CANDY"] = 30 } // 10/h
        };
        var prices = new Dictionary<string, double> { ["PURPLE_CANDY"] = 100 };
        var share = new EventShare(EventOnlyLoot.SpookyFestivalKey, 3600, new Dictionary<string, int> { ["PURPLE_CANDY"] = 1000 });

        var capped = EventCapture.Winsorized([share], task, pool, prices, 4, 2).Single();

        capped.LootScale.Should().BeApproximately(40.0 / 1000, 1e-9, "4 times the pool's 10 candy an hour");
    }

    [Test]
    public async Task SpookyTask_KeepsItsCandyInItsRate_AndGetsNoSpookyPool()
    {
        var (folder, aggregates) = Make();
        var period = Barn(EventTimes.CandyStart.AddMinutes(5), 10, "Spooky Festival Candy Farming");

        await folder.Fold(period, new StateObject(), Prices);

        var row = aggregates.Pending("Spooky Festival Candy Farming");
        row.ItemCounts.Should().ContainKey("PURPLE_CANDY");
        row.EventPlayerSeconds.Keys.Should().NotContain(k => k.StartsWith("spooky_festival|"));
        row.EventItemCounts.Should().BeEmpty();
    }

    [Test]
    public void PeriodStraddlingTheEnd_CountsOnlyTheEventPart()
    {
        var set = EventOnlyLoot.ByKey(EventOnlyLoot.SpookyFestivalKey);

        EventCapture.ActiveFraction(set, EventTimes.CandyEnd.AddMinutes(-30), EventTimes.CandyEnd.AddMinutes(30), null)
            .Should().BeApproximately(0.5, 1e-9);
    }

    [Test]
    public void ForeignFestivalLoot_InAMiningTask_IsCapturedWhileTheFiestaRuns()
    {
        var task = (MethodTask)new TaskRegistry().GetByName("Mithril Mining");
        var period = new Period
        {
            StartTime = EventTimes.CandyEnd.AddHours(5), EndTime = EventTimes.CandyEnd.AddHours(5).AddMinutes(20),
            ItemsCollected = new() { ["MITHRIL_ORE"] = 500, ["GLOSSY_GEMSTONE"] = 2 }
        };

        var shares = EventCapture.Of(period, period.ItemsCollected, task, 1200, Cole());

        var fiesta = shares.Should().ContainSingle().Which;
        fiesta.EventKey.Should().Be(EventOnlyLoot.MiningFiestaKey);
        fiesta.Seconds.Should().Be(1200);
        fiesta.Loot.Should().Equal(new Dictionary<string, int> { ["GLOSSY_GEMSTONE"] = 2 });
    }

    internal static MayorSnapshot Cole() => new("cole", [new MayorPerk(MiningFiestaEvent.PerkName, "Fiesta")]);
}

/// <summary>The event pools survive the flush (merge with the stored row), the merge read and old rows without them.</summary>
public class EventPoolPersistenceTests
{
    private const string Task = "Barn Animals";

    private static TaskAggregateService Service()
        => new(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance);

    private static EventShare Candy(double seconds, int count)
        => new(EventOnlyLoot.SpookyFestivalKey, seconds, new Dictionary<string, int> { ["PURPLE_CANDY"] = count });

    [Test]
    public void PendingRow_FlushMerge_AndMergeRead_RoundTripThePools()
    {
        var aggregates = Service();
        aggregates.AddContribution(Task, 1, "a", 900, new() { ["LEATHER"] = 5 }, 0, 0, 500, new() { ["LEATHER"] = 500 }, null);
        aggregates.AddEventContribution(Task, 1, "a", [Candy(1800, 10)], 0.5);
        var row = aggregates.PendingRowForTest(Task, 1);
        var stored = new TaskBucketAggregateRow
        {
            TaskName = Task, Bucket = 1, WSeconds = 600, ItemCounts = new() { ["LEATHER"] = 1 }, ItemRefValues = new() { ["LEATHER"] = 100 },
            EventPlayerSeconds = new() { ["spooky_festival|b"] = 600 },
            EventItemCounts = new() { ["spooky_festival|PURPLE_CANDY"] = 2 }
        };

        TaskAggregateService.MergeIntoRow(row, stored, TaskAggregateService.RowItemLimit);
        var agg = new BucketAggregate();
        TaskAggregateService.AddRow(agg, row, 0.5);

        row.EventPlayerSeconds.Should().Equal(new Dictionary<string, double> { ["spooky_festival|a"] = 900, ["spooky_festival|b"] = 600 });
        row.EventItemCounts.Should().Equal(new Dictionary<string, double> { ["spooky_festival|PURPLE_CANDY"] = 7 });
        var pool = agg.Events[EventOnlyLoot.SpookyFestivalKey];
        pool.WSeconds.Should().Be(750);
        pool.Contributors.Should().Be(2);
        pool.ItemCounts.Should().Equal(new Dictionary<string, double> { ["PURPLE_CANDY"] = 3.5 });
        agg.ItemCounts.Should().NotContainKey("PURPLE_CANDY");
    }

    [Test]
    public void OldRowsWithoutThePools_StillMergeAndRead()
    {
        var legacy = new TaskBucketAggregateRow
        {
            TaskName = Task, Bucket = 1, WSeconds = 3600, ItemCounts = new() { ["LEATHER"] = 40 }, ItemRefValues = null,
            Players = ["a"], RarePlayers = null, RareItemCoins = null, RareItemCounts = null, RareItemCountedCoins = null,
            UndeclaredPlayerCoins = null, PlayerSeconds = null, PlayerCoins = null, EventPlayerSeconds = null, EventItemCounts = null
        };
        var aggregates = Service();
        aggregates.AddContribution(Task, 1, "b", 900, new() { ["LEATHER"] = 5 }, 0, 0, 500, null, null);
        aggregates.AddEventContribution(Task, 1, "b", [Candy(900, 1)], 1);
        var row = aggregates.PendingRowForTest(Task, 1);

        TaskAggregateService.MergeIntoRow(row, legacy, TaskAggregateService.RowItemLimit);
        var merged = new Dictionary<(string, byte), BucketAggregate>();
        TaskAggregateService.MergeDayRow(merged, legacy, 1);
        var read = merged[(Task, 1)];

        row.EventItemCounts.Should().Equal(new Dictionary<string, double> { ["spooky_festival|PURPLE_CANDY"] = 1 });
        row.WSeconds.Should().Be(4500);
        read.Events.Should().BeEmpty();
        read.WSeconds.Should().Be(3600);
        read.ItemCounts["LEATHER"].Should().Be(40);
    }

    [Test]
    public void Mapping_StoresThePoolsAsFrozenMaps()
    {
        global::Cassandra.Mapping.ITypeDefinition map = TaskAggregateService.BucketMap();
        bool IsFrozen(string property) => map.GetColumnDefinition(typeof(TaskBucketAggregateRow).GetProperty(property))?.IsFrozen ?? false;

        IsFrozen(nameof(TaskBucketAggregateRow.EventPlayerSeconds)).Should().BeTrue();
        IsFrozen(nameof(TaskBucketAggregateRow.EventItemCounts)).Should().BeTrue();
    }

    [Test]
    public void Insert_WritesThePoolColumnsWithTheRowTtl()
    {
        using var cluster = global::Cassandra.Cluster.Builder().AddContactPoint("127.0.0.1").Build();
        var session = new Moq.Mock<global::Cassandra.ISession>();
        session.SetupGet(s => s.Cluster).Returns(cluster);
        var table = new global::Cassandra.Data.Linq.Table<TaskBucketAggregateRow>(session.Object, TaskAggregateService.BucketMapping());
        var row = new TaskBucketAggregateRow { TaskName = Task, Bucket = 1, InstanceId = "pod", DayBucket = DateTime.UtcNow.Date };

        var cql = TaskAggregateService.InsertCommand(table, row).ToString();

        // unquoted names: Cassandra folds them to the lower case columns the ALTERs of existing tables add
        cql.Should().StartWith("INSERT INTO task_bucket_aggregates (");
        cql.Should().Contain("EventItemCounts, EventPlayerSeconds,").And.EndWith("USING TTL ?");
    }
}

/// <summary>Which events run at a time, when they end, and the mayor of the running term.</summary>
public class EventStatesTests
{
    [Test]
    public void SpookyDuringTheCandyDays_IsActiveUntilTheirEnd()
    {
        var spooky = EventStates.At(EventTimes.CandyStart.AddMinutes(10), null).Get(EventOnlyLoot.SpookyFestivalKey);

        spooky.Active.Should().BeTrue();
        spooky.EndsAt.Should().Be(EventTimes.CandyEnd);
    }

    [Test]
    public void SpookyAfterTheCandyDays_IsKnownEnded_WithItsNextStart()
    {
        var spooky = EventStates.At(EventTimes.CandyEnd.AddMinutes(1), null).Get(EventOnlyLoot.SpookyFestivalKey);

        spooky.Active.Should().BeFalse();
        spooky.Known.Should().BeTrue();
        spooky.NextStartAt.Should().Be(EventTimes.CandyStart + SkyblockCalendar.YearLength);
    }

    [Test]
    public void FiestaWithColesPerk_RunsUntilTheTermEnds_AndIsUncertainWithoutAMayor()
    {
        var now = EventTimes.CandyEnd.AddHours(5);

        var withCole = EventStates.At(now, EventCaptureFoldTests.Cole()).Get(EventOnlyLoot.MiningFiestaKey);
        var unknown = EventStates.At(now, null).Get(EventOnlyLoot.MiningFiestaKey);

        withCole.Active.Should().BeTrue();
        withCole.EndsAt.Should().Be(SkyblockCalendar.MayorTermEnd(now));
        unknown.Active.Should().BeFalse();
        unknown.Known.Should().BeFalse();
    }

    [Test]
    public void MayorTermEnd_IsTheNextDerpyCalendarTermStart()
    {
        var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

        SkyblockCalendar.MayorTermEnd(now).Should().Be(DerpyCalendar.TermStart(DerpyCalendar.YearAt(now) + 1));
        SkyblockCalendar.MayorTermOf(DerpyCalendar.TermStart(512)).Should()
            .Be(SkyblockCalendar.MayorTermOf(DerpyCalendar.TermStart(512).AddSeconds(-1)) + 1);
    }

    /// <summary>The mayor service refreshes hourly: after a term change it still serves the old mayor and their Fiesta.</summary>
    [Test]
    public void MayorLoadedInTheLastTerm_CountsAsUnknown_SoItsFiestaEndsWithTheTerm()
    {
        var termEnd = SkyblockCalendar.MayorTermEnd(EventTimes.CandyEnd);
        var clock = new SkyblockEventClock();
        var stale = EventCaptureFoldTests.Cole() with { LoadedAt = termEnd.AddMinutes(-30) };
        var reloadedTooEarly = stale with { LoadedAt = termEnd.AddMinutes(5) };
        var fresh = stale with { LoadedAt = termEnd.AddMinutes(11) };
        var now = termEnd.AddMinutes(20);

        clock.ForTermAt(stale, termEnd.AddMinutes(-1)).Should().BeSameAs(stale);
        clock.ForTermAt(stale, now).Should().BeNull();
        clock.ForTermAt(reloadedTooEarly, now).Should().BeNull();
        clock.ForTermAt(fresh, now).Should().BeSameAs(fresh);
        EventStates.At(now, clock.ForTermAt(stale, now)).Get(EventOnlyLoot.MiningFiestaKey).Active.Should().BeFalse();
    }

    [Test]
    public void FishingFestival_EndsAfterItsThreeDays()
    {
        var marina = new MayorSnapshot("marina", [new MayorPerk(FishingFestivalEvent.PerkName, "Sharks")]);
        var monthStart = SkyblockCalendar.NextStartOf(SkyblockCalendar.Day(4, 1), EventTimes.CandyEnd);

        var state = EventStates.At(monthStart.AddMinutes(5), marina).Get(EventOnlyLoot.FishingFestivalKey);

        state.Active.Should().BeTrue();
        state.EndsAt.Should().Be(monthStart + SkyblockCalendar.DayLength * 3);
    }

    [TestCase(null, "active")]
    [TestCase("", "active")]
    [TestCase("ALL", "all")]
    [TestCase("none", "none")]
    [TestCase("mining_fiesta, spooky_festival", "only:mining_fiesta,spooky_festival")]
    public void Inclusion_ParsesTheQueryValue(string value, string fingerprint)
        => EventInclusion.Parse(value).Fingerprint.Should().Be(fingerprint);

    [Test]
    public void Inclusion_RejectsUnknownEvents()
        => EventInclusion.Parse("spooky_festival,jerry").Should().BeNull();

    [Test]
    public void Fingerprint_ChangesWhenAnEventEnds()
        => EventStates.At(EventTimes.CandyEnd.AddMinutes(-1), null).Fingerprint
            .Should().NotBe(EventStates.At(EventTimes.CandyEnd.AddMinutes(1), null).Fingerprint);
}

/// <summary>
/// The estimate adds the event bonus (event drops over the event hours) while the event runs, drops it the moment it ends,
/// and lets callers include or exclude bonuses on demand. Task details carry a note either way.
/// </summary>
public class EventBonusEstimateTests
{
    private const string Task = "End Stone Mining";
    private static readonly Dictionary<string, double> Prices = new() { ["ENCHANTED_ENDSTONE"] = 100, ["PURPLE_CANDY"] = 100_000 };

    /// <summary>10 h of End Stone Mining from 3 players, 1 h of it during the candy days with 10 Purple Candy (1M/h).</summary>
    private static Dictionary<(string, byte), BucketAggregate> Snapshot() => new()
    {
        [(Task, 1)] = new BucketAggregate
        {
            TaskName = Task, Bucket = 1, WSeconds = 36_000, WPeriods = 20, ItemCounts = new() { ["ENCHANTED_ENDSTONE"] = 10_000 },
            Contributors = ["a", "b", "c"],
            Events = new()
            {
                [EventOnlyLoot.SpookyFestivalKey] = new EventAggregate
                {
                    PlayerSeconds = new() { ["a"] = 1200, ["b"] = 1200, ["c"] = 1200 },
                    ItemCounts = new() { ["PURPLE_CANDY"] = 10 }
                }
            }
        }
    };

    private static (TaskEstimator Estimator, ManualTimeProvider Time) Make(DateTime now, Dictionary<(string, byte), BucketAggregate> snapshot = null)
    {
        var registry = new TaskRegistry();
        var session = new Moq.Mock<global::Cassandra.ISession>().Object;
        var aggregates = new TaskAggregateService(session, NullLogger<TaskAggregateService>.Instance);
        aggregates.SetSnapshotForTest(snapshot ?? Snapshot());
        var time = new ManualTimeProvider(now);
        var estimator = new TaskEstimator(registry, aggregates, new StatScoreService(null, NullLogger<StatScoreService>.Instance),
            new TaskActivityService(new Moq.Mock<StackExchange.Redis.IConnectionMultiplexer>().Object, registry, NullLogger<TaskActivityService>.Instance),
            new CoinValueRegistry(session, NullLogger<CoinValueRegistry>.Instance), NullLogger<TaskEstimator>.Instance, time: time);
        return (estimator, time);
    }

    private static async Task<TaskEstimate> Estimate(TaskEstimator estimator, EventInclusion events = null)
        => (await estimator.EstimateAll(null, Prices, default, events)).Single(e => e.TaskName == Task);

    [Test]
    public async Task DuringTheEvent_TheBonusOverTheEventHoursIsIncluded()
    {
        var (estimator, _) = Make(EventTimes.CandyStart.AddMinutes(10));

        var included = await Estimate(estimator);
        var excluded = await Estimate(estimator, EventInclusion.None);

        var bonus = included.EventBonuses.Should().ContainSingle().Which;
        bonus.CoinsPerHour.Should().BeApproximately(1_000_000, 1e-6, "10 candy at 100k over the 1 event hour, not the 10 task hours");
        bonus.Included.Should().BeTrue();
        bonus.Active.Should().BeTrue();
        bonus.EndsAt.Should().Be(EventTimes.CandyEnd);
        bonus.TrackedHours.Should().BeApproximately(1, 1e-9);
        bonus.Note.Should().Be("Spooky Festival active: +1M/h from Purple Candy (included)");
        included.EventBonusCoinsPerHour.Should().BeApproximately(1_000_000, 1e-6);
        (included.CoinsPerHour - excluded.CoinsPerHour).Should().BeApproximately(1_000_000, 1e-3);
        included.Drops.Should().Contain(d => d.ItemTag == "PURPLE_CANDY" && d.Kind == TaskDropRate.EventKind && Math.Abs(d.RatePerHour - 10) < 1e-9);
    }

    [Test]
    public async Task OnDemandExclusion_DuringTheEvent_KeepsTheNote()
    {
        var (estimator, _) = Make(EventTimes.CandyStart.AddMinutes(10));

        var excluded = await Estimate(estimator, EventInclusion.None);

        excluded.EventBonusCoinsPerHour.Should().Be(0);
        excluded.EventBonuses.Single().Note.Should().Be("Spooky Festival active: +1M/h from Purple Candy (not included)");
        excluded.Drops.Should().NotContain(d => d.ItemTag == "PURPLE_CANDY");
    }

    [Test]
    public async Task AfterTheEvent_TheBonusIsOutImmediately_WithANote()
    {
        var (estimator, _) = Make(EventTimes.CandyEnd.AddSeconds(1));

        var after = await Estimate(estimator);
        var none = await Estimate(estimator, EventInclusion.None);

        var bonus = after.EventBonuses.Should().ContainSingle().Which;
        bonus.Included.Should().BeFalse();
        bonus.Active.Should().BeFalse();
        bonus.Note.Should().Be("Spooky Festival drops (+1M/h) not included: event ended");
        after.EventBonusCoinsPerHour.Should().Be(0);
        after.CoinsPerHour.Should().Be(none.CoinsPerHour);
    }

    [Test]
    public async Task OnDemandInclusion_AfterTheEvent_AddsTheBonus()
    {
        var (estimator, _) = Make(EventTimes.CandyEnd.AddMinutes(5));

        var all = await Estimate(estimator, EventInclusion.All);
        var only = await Estimate(estimator, EventInclusion.Only([EventOnlyLoot.SpookyFestivalKey]));
        var none = await Estimate(estimator, EventInclusion.None);

        (all.CoinsPerHour - none.CoinsPerHour).Should().BeApproximately(1_000_000, 1e-3);
        only.CoinsPerHour.Should().BeApproximately(all.CoinsPerHour, 1e-6);
        all.EventBonuses.Single().Note.Should().Be("Spooky Festival drops (+1M/h) included on request: event not running");
    }

    [Test]
    public async Task AFewPlayers_AreNoEvidence_ForABonus()
    {
        var snapshot = Snapshot();
        snapshot[(Task, 1)].Events[EventOnlyLoot.SpookyFestivalKey].PlayerSeconds.Remove("c");
        var (estimator, _) = Make(EventTimes.CandyStart.AddMinutes(10), snapshot);

        (await Estimate(estimator)).EventBonuses.Should().BeEmpty();
    }

    [Test]
    public void OwnerTask_HasNoBonus_ItsRateKeepsTheLoot()
    {
        var task = (MethodTask)new TaskRegistry().GetByName("Spooky Festival Candy Farming");
        var agg = Snapshot()[(Task, 1)];

        EventBonuses.For(task, agg, agg, Prices, new EventSelection(EventStates.At(EventTimes.CandyStart, null), EventInclusion.All), 1)
            .Bonuses.Should().BeEmpty();
    }

    /// <summary>The community estimates are cached for a minute: an ended event must not stay in them for that minute.</summary>
    [Test]
    public async Task CommunityCache_DropsTheBonusTheMomentTheEventEnds()
    {
        var (estimator, time) = Make(EventTimes.CandyEnd.AddSeconds(-5));

        var during = await estimator.GetCommunityEstimates(Prices);
        var again = await estimator.GetCommunityEstimates(Prices);
        time.Advance(TimeSpan.FromSeconds(10));
        var after = await estimator.GetCommunityEstimates(Prices);

        again.Should().BeSameAs(during, "nothing changed");
        during.Single(e => e.TaskName == Task).EventBonusCoinsPerHour.Should().BeGreaterThan(0);
        after.Single(e => e.TaskName == Task).EventBonusCoinsPerHour.Should().Be(0);
    }

    [Test]
    public async Task CommunityCache_KeepsOnDemandInclusionsApart()
    {
        var (estimator, _) = Make(EventTimes.CandyStart.AddMinutes(10));

        var active = await estimator.GetCommunityEstimates(Prices);
        var none = await estimator.GetCommunityEstimates(Prices, default, EventInclusion.None);

        active.Single(e => e.TaskName == Task).EventBonusCoinsPerHour.Should().BeGreaterThan(0);
        none.Single(e => e.TaskName == Task).EventBonusCoinsPerHour.Should().Be(0);
    }

    [Test]
    public async Task TaskDetails_CarryTheBonusesAndTheirNotes()
    {
        var (estimator, _) = Make(EventTimes.CandyStart.AddMinutes(10));
        var estimate = await Estimate(estimator);
        estimate.Source = "global";
        var task = (MethodTask)new TaskRegistry().GetByName(Task);

        var result = await task.Execute(Params(estimate));

        result.Breakdown.EventBonuses.Should().ContainSingle().Which.Note.Should().Contain("(included)");
        result.Breakdown.EventBonusPerHour.Should().BeApproximately(1_000_000, 1e-6);
        result.Details.Should().Contain("Spooky Festival active: +1M/h from Purple Candy (included)");
        result.Breakdown.Drops.Single(d => d.ItemTag == "PURPLE_CANDY").Label.Should().Be(TaskDropRate.EventLabel);
    }

    private static TaskParams Params(TaskEstimate estimate) => new()
    {
        TestTime = EventTimes.CandyStart.AddMinutes(10),
        ExtractedInfo = new ExtractedInfo(),
        Formatter = new SimpleTaskFormatProvider(),
        Cache = new System.Collections.Concurrent.ConcurrentDictionary<Type, TaskParams.CalculationCache>(),
        MaxAvailableCoins = 1_000_000_000,
        LocationProfit = new Dictionary<string, Period[]>(),
        CleanPrices = new Dictionary<string, long>(),
        BazaarPrices = [],
        Names = new Dictionary<string, string>(),
        ServerEstimates = new() { [Task] = estimate }
    };
}

/// <summary>The community response may be cached by proxies, but never past the next event start or end.</summary>
public class EventResponseCacheTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public void EventEndingSoon_ShortensTheCacheLifetime()
        => Controllers.TaskController.CacheControlUntil(Now.AddSeconds(30.5), Now, 120).Should().Be("public,max-age=30");

    [Test]
    public void NoKnownChange_KeepsTheFullLifetime()
        => Controllers.TaskController.CacheControlUntil(null, Now, 120).Should().Be("public,max-age=120");

    [Test]
    public void ChangeWithinASecond_IsNotCached()
        => Controllers.TaskController.CacheControlUntil(Now.AddMilliseconds(500), Now, 120).Should().Be("no-store");
}

/// <summary>The mayor service stamps its snapshots, so a mayor from the last term is recognised and reloaded.</summary>
public class SkyblockEventClockTests
{
    private sealed class Clock(DateTime now) : TimeProvider
    {
        public DateTime Now = now;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private static Task<Mayor.Client.Model.CoflnetSkyMayorModelsModelCandidate> Candidate(string name, string perk)
        => Task.FromResult(new Mayor.Client.Model.CoflnetSkyMayorModelsModelCandidate
        {
            Key = name.ToLowerInvariant(), Name = name, Perks = [new() { Name = perk, Description = "" }]
        });

    [Test]
    public async Task FiestaEndsWithTheTerm_AndTheNewMayorIsLoadedRightAway()
    {
        var termEnd = SkyblockCalendar.MayorTermEnd(EventTimes.CandyEnd);
        var clock = new Clock(termEnd.AddMinutes(-20));
        var answers = new Queue<Task<Mayor.Client.Model.CoflnetSkyMayorModelsModelCandidate>>();
        answers.Enqueue(Candidate("Cole", MiningFiestaEvent.PerkName));
        answers.Enqueue(Candidate("Diana", "Mythological Ritual"));
        var api = new Moq.Mock<Mayor.Client.Api.IMayorApi>();
        api.Setup(a => a.MayorCurrentGetAsync(Moq.It.IsAny<int>(), Moq.It.IsAny<System.Threading.CancellationToken>())).Returns(() => answers.Dequeue());
        var mayors = new CurrentMayorService(api.Object, NullLogger<CurrentMayorService>.Instance,
            Moq.Mock.Of<Mayor.Client.Api.IElectionPeriodsApi>(), clock);
        var events = new SkyblockEventClock(mayors, clock);

        var before = await events.Current();
        clock.Now = termEnd.AddMinutes(15); // the hourly refresh is not due yet
        var after = await events.Current();
        var reloaded = await events.CurrentMayor();

        (await mayors.GetCurrentMayorSnapshot()).LoadedAt.Should().Be(termEnd.AddMinutes(15));
        before.Get(EventOnlyLoot.MiningFiestaKey).Active.Should().BeTrue();
        after.Get(EventOnlyLoot.MiningFiestaKey).Active.Should().BeFalse();
        reloaded.Name.Should().Be("diana");
    }
}
