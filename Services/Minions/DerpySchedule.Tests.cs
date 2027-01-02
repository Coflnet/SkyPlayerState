using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Mayor.Client.Model;
using Coflnet.Sky.PlayerState.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class DerpyCalendarTests
{
    [Test]
    public void YearFiveTwelve_StartedOnTheSeptemberNinth()
        => DerpyCalendar.TermStart(512).Should().Be(new DateTime(2026, 9, 9, 7, 15, 0, DateTimeKind.Utc));

    [Test]
    public void NextDerpyYear_AfterDecemberSeventh_IsFiveThirtySix()
    {
        var now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

        DerpyCalendar.NextDerpyYear(now, DerpyCalendar.DefaultPhase).Should().Be(536);
        DerpyCalendar.TermStart(536).Should().Be(new DateTime(2027, 1, 11, 7, 15, 0, DateTimeKind.Utc));
        (DerpyCalendar.TermOf(536).End - DerpyCalendar.TermOf(536).Start).Should().Be(TimeSpan.FromHours(124));
    }

    [Test]
    public void YearAt_IsTheYearWhoseTermRuns()
    {
        var start = DerpyCalendar.TermStart(512);

        DerpyCalendar.YearAt(start).Should().Be(512);
        DerpyCalendar.YearAt(start - TimeSpan.FromSeconds(1)).Should().Be(511);
        DerpyCalendar.YearAt(start + TimeSpan.FromHours(123)).Should().Be(512);
    }

    [Test]
    public void NextDerpyYear_DuringTheTerm_IsTheNextCycle()
        => DerpyCalendar.NextDerpyYear(DerpyCalendar.TermStart(512) + TimeSpan.FromHours(1), 8).Should().Be(536);

    [Test]
    public void NextDerpyYear_BeforeTheTerm_IsThatTerm()
        => DerpyCalendar.NextDerpyYear(DerpyCalendar.TermStart(536) - TimeSpan.FromSeconds(1), 8).Should().Be(536);

    [TestCase(0)]
    [TestCase(8)]
    [TestCase(23)]
    public void NextDerpyYear_HasThePhase(int phase)
        => (DerpyCalendar.NextDerpyYear(new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc), phase) % 24).Should().Be(phase);
}

public class DerpyScheduleTests
{
    private class TestClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private Mock<Mayor.Client.Api.IMayorApi> mayorApi = null!;
    private Mock<Mayor.Client.Api.IElectionPeriodsApi> electionApi = null!;
    private TestClock clock = null!;
    private string currentMayor = "Diaz";
    private string? ballotLeader;
    private List<(int Year, string Winner)> history = null!;

    [SetUp]
    public void Setup()
    {
        mayorApi = new();
        electionApi = new();
        clock = new();
        currentMayor = "Diaz";
        ballotLeader = null;
        history = [(511, "Diaz"), (512, "Derpy")];
        mayorApi.Setup(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(Candidate(currentMayor)));
        mayorApi.Setup(a => a.MayorNextGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(ballotLeader == null ? null! : Candidate(ballotLeader)));
        electionApi.Setup(a => a.ElectionPeriodRangeGetAsync(It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(history.ConvertAll(h => new CoflnetSkyMayorModelsModelElectionPeriod { Year = h.Year, Winner = new CoflnetSkyMayorModelsModelWinner { Name = h.Winner } })));
    }

    private static CoflnetSkyMayorModelsModelCandidate Candidate(string name) => new() { Key = name.ToLowerInvariant(), Name = name, Perks = [] };

    private CurrentMayorService Mayors()
        => new(mayorApi.Object, NullLogger<CurrentMayorService>.Instance, Mock.Of<Mayor.Client.Api.IElectionPeriodsApi>(), clock);

    private DerpySchedule Schedule(TimeSpan? cap = null, CurrentMayorService? mayors = null)
        => new(mayorApi.Object, electionApi.Object, mayors ?? Mayors(),
            NullLogger<DerpySchedule>.Instance, clock, cap ?? TimeSpan.FromMinutes(1));

    private static DateTimeOffset At(int year, int month, int day, int hour = 12, int minute = 0)
        => new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [Test]
    public async Task BeforeTheBallot_DerpyIsScheduledAtTheNextCycle()
    {
        var outlook = await Schedule().GetOutlook();

        outlook.Status.Should().Be(DerpyStatus.Scheduled);
        outlook.IsScheduled.Should().BeTrue();
        outlook.Year.Should().Be(536);
        outlook.TermStart.Should().Be(new DateTime(2027, 1, 11, 7, 15, 0, DateTimeKind.Utc));
        outlook.TermEnd.Should().Be(outlook.TermStart + TimeSpan.FromHours(124));
        mayorApi.Verify(a => a.MayorNextGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never, "no ballot is open yet");
    }

    [Test]
    public async Task PhaseIsReadFromTheLatestDerpyWin()
    {
        history = [(520, "Derpy"), (519, "Diaz"), (512, "Derpy")];

        var outlook = await Schedule().GetOutlook();

        (outlook.Year % 24).Should().Be(520 % 24);
        outlook.Year.Should().Be(544);
    }

    [Test]
    public async Task WithoutDerpyInTheHistory_TheDefaultPhaseIsUsed()
    {
        history = [(511, "Diaz")];

        (await Schedule().GetOutlook()).Year.Should().Be(536);
    }

    [TestCase("Derpy", DerpyStatus.Leading)]
    [TestCase("Aatrox", DerpyStatus.Trailing)]
    public async Task OpenBallot_ReportsWhoLeads(string leader, DerpyStatus expected)
    {
        clock.Now = At(2027, 1, 9);
        ballotLeader = leader;

        var outlook = await Schedule().GetOutlook();

        outlook.Status.Should().Be(expected);
        outlook.IsScheduled.Should().BeTrue("both leading and trailing count as scheduled");
        outlook.Year.Should().Be(536);
    }

    [Test]
    public async Task CachedDerpyMayorAfterTheTermEnded_IsNotInOffice()
    {
        history = [(512, "Derpy")];
        currentMayor = "Derpy";
        clock.Now = new DateTimeOffset(DerpyCalendar.TermStart(513) + TimeSpan.FromHours(2), TimeSpan.Zero);

        var outlook = await Schedule().GetOutlook();

        outlook.Status.Should().NotBe(DerpyStatus.InOffice);
        outlook.Year.Should().Be(536);
    }

    [Test]
    public async Task DerpyMayorInTheDerpyYear_IsInOffice()
    {
        history = [(512, "Derpy")];
        currentMayor = "Derpy";
        clock.Now = new DateTimeOffset(DerpyCalendar.TermStart(512) + TimeSpan.FromHours(2), TimeSpan.Zero);

        (await Schedule().GetOutlook()).Status.Should().Be(DerpyStatus.InOffice);
    }

    [Test]
    public async Task OpenBallotWithoutALeader_StaysScheduled()
    {
        clock.Now = At(2027, 1, 9);
        ballotLeader = null;

        (await Schedule().GetOutlook()).Status.Should().Be(DerpyStatus.Scheduled);
    }

    [Test]
    public async Task DerpyAsCurrentMayor_IsInOfficeWithTheRunningTerm()
    {
        currentMayor = "Derpy";
        clock.Now = At(2026, 9, 10);

        var outlook = await Schedule().GetOutlook();

        outlook.Status.Should().Be(DerpyStatus.InOffice);
        outlook.IsScheduled.Should().BeFalse();
        outlook.Year.Should().Be(512);
        outlook.TermStart.Should().Be(new DateTime(2026, 9, 9, 7, 15, 0, DateTimeKind.Utc));
        outlook.TermEnd.Should().Be(outlook.TermStart + TimeSpan.FromHours(124));
    }

    [Test]
    public async Task LostElection_SchedulesTheCycleAfter()
    {
        clock.Now = At(2027, 1, 11, 8);

        var outlook = await Schedule().GetOutlook();

        outlook.Status.Should().Be(DerpyStatus.Scheduled);
        outlook.Year.Should().Be(560);
    }

    [Test]
    public async Task ElectionLag_KeepsTheTermPendingInsteadOfJumpingToTheNextCycle()
    {
        clock.Now = At(2027, 1, 11, 7, 0);
        var schedule = Schedule();
        (await schedule.GetOutlook()).Status.Should().Be(DerpyStatus.Scheduled);
        clock.Now = At(2027, 1, 11, 7, 20);
        var pending = await schedule.GetOutlook();
        currentMayor = "Derpy";
        history = [(536, "Derpy")];
        clock.Now = At(2027, 1, 11, 7, 21);
        var settled = await schedule.GetOutlook();

        pending.Year.Should().Be(536, "the mayor service still named the old mayor: the term is pending, not lost");
        pending.Status.Should().Be(DerpyStatus.Scheduled);
        settled.Status.Should().Be(DerpyStatus.InOffice);
        settled.Year.Should().Be(536);
    }

    private class CountingContext : SynchronizationContext
    {
        public int Posted;
        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref Posted);
            base.Post(d, state);
        }
    }

    /// <summary>
    /// Regression: a background load of the known mayor ran next to the requested refresh. The service skips a refresh while
    /// another one runs, so depending on the timing the old mayor was reported.
    /// </summary>
    [Test]
    public async Task ElectionLag_NoBackgroundLoadRunsNextToTheRequestedRefresh()
    {
        clock.Now = At(2027, 1, 11, 7, 0);
        var schedule = Schedule();
        await schedule.GetOutlook();
        currentMayor = "Derpy";
        clock.Now = At(2027, 1, 11, 7, 16);
        var context = new CountingContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        Task<DerpyOutlook> outlook;
        try
        {
            outlook = schedule.GetOutlook();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        (await outlook).Status.Should().Be(DerpyStatus.InOffice);
        context.Posted.Should().Be(0, "every background load starts with a post to the caller's context");
    }

    [Test]
    public async Task AfterTheElectionLag_ADerpyTermThatNeverStartedIsLost()
    {
        clock.Now = At(2027, 1, 11, 7, 30);

        var outlook = await Schedule().GetOutlook();

        outlook.Year.Should().Be(560);
        outlook.Status.Should().Be(DerpyStatus.Scheduled);
    }

    [Test]
    public async Task EverythingDown_IsUnknown()
    {
        mayorApi.Setup(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ThrowsAsync(new Exception("down"));
        electionApi.Setup(a => a.ElectionPeriodRangeGetAsync(It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ThrowsAsync(new Exception("down"));

        var outlook = await Schedule().GetOutlook();

        outlook.Status.Should().Be(DerpyStatus.Unknown);
        outlook.IsScheduled.Should().BeFalse();
    }

    [Test]
    public async Task HangingMayorService_DoesNotBlockLongerThanTheCap()
    {
        var hang = new TaskCompletionSource<CoflnetSkyMayorModelsModelCandidate>();
        mayorApi.Setup(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).Returns(hang.Task);
        electionApi.Setup(a => a.ElectionPeriodRangeGetAsync(It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<List<CoflnetSkyMayorModelsModelElectionPeriod>>().Task);
        var started = DateTime.UtcNow;

        var outlook = await Schedule(TimeSpan.FromMilliseconds(100)).GetOutlook();

        outlook.Status.Should().Be(DerpyStatus.Unknown);
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(1.5));
    }

    /// <summary>A second load right after the first could fail and block every retry until the election lag is over.</summary>
    [Test]
    public async Task FirstCallDuringTheElectionLag_LoadsTheMayorOnce()
    {
        clock.Now = At(2027, 1, 11, 7, 21);

        await Schedule().GetOutlook();

        mayorApi.Verify(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task MayorLoadedJustBeforeTheTermStart_IsReadAgain()
    {
        clock.Now = new DateTimeOffset(DerpyCalendar.TermStart(536) - TimeSpan.FromSeconds(5), TimeSpan.Zero);
        var schedule = Schedule();
        await schedule.GetOutlook();
        currentMayor = "Derpy";
        clock.Now += TimeSpan.FromSeconds(10);

        (await schedule.GetOutlook()).Status.Should().Be(DerpyStatus.InOffice);
    }

    /// <summary>The hourly refresh finishes while the election history still loads: its result must not be loaded a second time.</summary>
    [Test]
    public async Task MayorRefreshedWhileTheHistoryLoads_IsNotLoadedAgain()
    {
        clock.Now = At(2027, 1, 11, 6, 0);
        var mayors = Mayors();
        await mayors.GetCurrentMayorSnapshot();
        var mayor = new TaskCompletionSource<CoflnetSkyMayorModelsModelCandidate>();
        var periods = new TaskCompletionSource<List<CoflnetSkyMayorModelsModelElectionPeriod>>();
        mayorApi.Setup(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).Returns(mayor.Task);
        electionApi.Setup(a => a.ElectionPeriodRangeGetAsync(It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).Returns(periods.Task);
        clock.Now = At(2027, 1, 11, 7, 16);

        var outlook = Schedule(mayors: mayors).GetOutlook();
        mayor.SetResult(Candidate("Derpy"));
        periods.SetResult([]);

        (await outlook).Status.Should().Be(DerpyStatus.InOffice);
        mayorApi.Verify(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Exactly(2), "the first load and the hourly refresh");
    }

    /// <summary>Regression: right after an expected term start every caller waited its own cap for a mayor service that never answered.</summary>
    [Test]
    public async Task HangingMayorService_DuringTheElectionLag_IsWaitedForOnlyOnce()
    {
        mayorApi.Setup(a => a.MayorCurrentGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<CoflnetSkyMayorModelsModelCandidate>().Task);
        electionApi.Setup(a => a.ElectionPeriodRangeGetAsync(It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<List<CoflnetSkyMayorModelsModelElectionPeriod>>().Task);
        clock.Now = At(2027, 1, 11, 7, 16);
        var schedule = Schedule(TimeSpan.FromMilliseconds(100));
        await schedule.GetOutlook();
        clock.Now += TimeSpan.FromSeconds(1);

        schedule.GetOutlook().IsCompleted.Should().BeTrue("the cap of the first load is over");
    }

    [Test]
    public async Task SlowHistoryOnly_StillAnswersWithTheDefaultPhase()
    {
        electionApi.Setup(a => a.ElectionPeriodRangeGetAsync(It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<List<CoflnetSkyMayorModelsModelElectionPeriod>>().Task);

        var outlook = await Schedule(TimeSpan.FromMilliseconds(100)).GetOutlook();

        outlook.Status.Should().Be(DerpyStatus.Scheduled);
        outlook.Year.Should().Be(536);
    }

    [Test]
    public async Task StaleData_IsServedWhileTheRefreshHangs()
    {
        var schedule = Schedule(TimeSpan.FromMilliseconds(100));
        await schedule.GetOutlook();
        electionApi.Setup(a => a.ElectionPeriodRangeGetAsync(It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<List<CoflnetSkyMayorModelsModelElectionPeriod>>().Task);
        clock.Now += TimeSpan.FromHours(7);

        var started = DateTime.UtcNow;
        var outlook = await schedule.GetOutlook();

        outlook.Year.Should().Be(536);
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(1));
    }
}
