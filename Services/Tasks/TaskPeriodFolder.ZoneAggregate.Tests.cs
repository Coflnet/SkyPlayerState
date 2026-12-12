using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Only periods the estimate itself folded may reach the per zone "best spot" aggregate.</summary>
public class TaskPeriodFolderZoneAggregateTests
{
    private const string Task = "Diana";

    private class FakeAggregates : TaskAggregateService
    {
        public FakeAggregates() : base(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance) { }
        public TaskPlayerStatRow Stat { get; set; }
        public override System.Threading.Tasks.Task AddRealized(string playerUuid, string task, DateTime foldTime, long value)
            => System.Threading.Tasks.Task.CompletedTask;
        public override Task<TaskPlayerStatRow> GetPlayerStat(string playerUuid, string task) => System.Threading.Tasks.Task.FromResult(Stat);
        public override System.Threading.Tasks.Task UpsertPlayerStat(TaskPlayerStatRow row) => System.Threading.Tasks.Task.CompletedTask;
    }

    private static (TaskPeriodFolder folder, FakeAggregates aggregates) Make()
    {
        var aggregates = new FakeAggregates();
        var transactions = new Moq.Mock<ITransactionService>();
        transactions.Setup(t => t.GetTransactions(Moq.It.IsAny<Guid>(), Moq.It.IsAny<TimeSpan>(), Moq.It.IsAny<DateTime>()))
            .Returns(System.Threading.Tasks.Task.FromResult<IEnumerable<Transaction>>(new List<Transaction>()));
        var folder = new TaskPeriodFolder(aggregates,
            new StatScoreService(null, NullLogger<StatScoreService>.Instance), new TaskRegistry(),
            new CoinValueRegistry(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<CoinValueRegistry>.Instance),
            transactions.Object, NullLogger<TaskPeriodFolder>.Instance);
        return (folder, aggregates);
    }

    private static Period Session(double minutes) => new()
    {
        PlayerUuid = "aadcde4ae0714253b0a562aa13c9900e", Location = "Ruins", DetectedTask = Task,
        StartTime = new DateTime(2026, 10, 7, 12, 0, 0),
        EndTime = new DateTime(2026, 10, 7, 12, 0, 0).AddMinutes(minutes),
        ItemsCollected = new() { ["X"] = 3 },
        ZoneSeconds = new() { ["Ruins"] = minutes * 40, ["Forest"] = minutes * 20 },
        ZoneValue = new() { ["Ruins"] = 2000, ["Forest"] = 1000 }
    };

    private static readonly Dictionary<string, double> Prices = new() { ["X"] = 1000 };

    [Test]
    public async Task FoldedSession_ContributesItsZoneShares()
    {
        var (folder, aggregates) = Make();

        await folder.Fold(Session(30), new StateObject(), Prices);

        aggregates.PendingZoneForTest(Task, "Ruins").Should().Be((1200, 2000, 1));
        aggregates.PendingZoneForTest(Task, "Forest").Should().Be((600, 1000, 1));
    }

    [Test]
    public async Task TooShortSession_ContributesNothing()
    {
        var (folder, aggregates) = Make();

        await folder.Fold(Session(1), new StateObject(), Prices);

        aggregates.PendingZoneForTest(Task, "Ruins").Should().Be((0, 0, 0));
    }

    [Test]
    public async Task LateReward_CreditsItsValueToItsTierZoneWithoutTimeOrContributor()
    {
        var (folder, aggregates) = Make();
        aggregates.Stat = new TaskPlayerStatRow { CumulativeMinutes = 120, LastFold = DateTime.UtcNow };
        var claim = Session(30);
        claim.Location = "Kuudra's Hollow (T5)";

        await folder.FoldLateReward(claim, new StateObject(), Prices);

        // 3 X at 1000 coins for the tier zone, none of the work seconds, no contributor, none for the zones of the work
        aggregates.PendingZoneForTest(Task, "Kuudra's Hollow (T5)").Should().Be((0, 3000, 0));
        aggregates.PendingZoneForTest(Task, "Forest").Should().Be((0, 0, 0));
    }

    [Test]
    public async Task LateReward_HandInAtAnNpcZone_AddsNoZoneShare()
    {
        var (folder, aggregates) = Make();
        aggregates.Stat = new TaskPlayerStatRow { CumulativeMinutes = 120, LastFold = DateTime.UtcNow };
        var claim = Session(30);
        claim.Location = "Ruins";

        await folder.FoldLateReward(claim, new StateObject(), Prices);

        aggregates.PendingZoneForTest(Task, "Ruins").Should().Be((0, 0, 0));
    }

    [Test]
    public async Task EventLootInAPermanentTask_DoesNotRaiseItsZoneValue()
    {
        var (folder, aggregates) = Make();
        var period = new Period
        {
            PlayerUuid = "aadcde4ae0714253b0a562aa13c9900e", Location = "The Barn", DetectedTask = "Barn Animals",
            StartTime = new DateTime(2026, 10, 7, 12, 0, 0), EndTime = new DateTime(2026, 10, 7, 12, 30, 0),
            ItemsCollected = new() { ["LEATHER"] = 10, ["PURPLE_CANDY"] = 10 },
            ZoneSeconds = new() { ["The Barn"] = 1800 },
            ZoneValue = new() { ["The Barn"] = 10 * 100 + 10 * 100_000 }
        };
        var prices = new Dictionary<string, double> { ["LEATHER"] = 100, ["PURPLE_CANDY"] = 100_000 };

        await folder.Fold(period, new StateObject(), prices);

        var (_, value, _) = aggregates.PendingZoneForTest("Barn Animals", "The Barn");
        value.Should().BeLessThan(5_000);
        value.Should().BeGreaterThan(0);
    }
}
