using System;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Tasks;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

public enum DerpyStatus
{
    /// <summary>Nothing is known (the mayor service is down and nothing was cached).</summary>
    Unknown,
    /// <summary>The next Derpy term is predicted from the 24 year pattern; the ballot is not open yet.</summary>
    Scheduled,
    /// <summary>The ballot is open and Derpy leads it.</summary>
    Leading,
    /// <summary>The ballot is open and somebody else leads it.</summary>
    Trailing,
    /// <summary>Derpy is the current mayor.</summary>
    InOffice
}

/// <summary>The Derpy term the outlook is about: the running one when in office, else the next predicted one.</summary>
public record DerpyOutlook(DerpyStatus Status, int Year, DateTime TermStart, DateTime TermEnd)
{
    public static readonly DerpyOutlook Unknown = new(DerpyStatus.Unknown, 0, DateTime.MinValue, DateTime.MinValue);
    /// <summary>Derpy is expected to take office: predicted, leading or trailing.</summary>
    public bool IsScheduled => Status is DerpyStatus.Scheduled or DerpyStatus.Leading or DerpyStatus.Trailing;
    public DerpyTerm Term => new(TermStart, TermEnd);
}

public interface IDerpySchedule
{
    /// <summary>When Derpy is or will be mayor. Never blocks for long: stale data is served while it refreshes.</summary>
    Task<DerpyOutlook> GetOutlook();
}

/// <summary>
/// Predicts Derpy's terms from the calendar (<see cref="DerpyCalendar"/>) and the mayor service: the phase of the 24 year
/// cycle from the election history, the current mayor from <see cref="CurrentMayorService"/> and, while a ballot is open, the leader.
/// Every source is cached stale-while-revalidate, the first load is capped, so the advisor never waits for the mayor service.
/// </summary>
public class DerpySchedule : IDerpySchedule
{
    public const string DerpyName = "derpy";
    /// <summary>How long before a term the ballot is open (to verify: the election closes about 3.75 days before the term).</summary>
    public static readonly TimeSpan BallotLead = TimeSpan.FromHours(93);
    public static readonly TimeSpan FirstLoadCap = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HistoryLookback = TimeSpan.FromDays(130);
    /// <summary>How long after an expected term start the mayor service may still name the previous mayor.</summary>
    private static readonly TimeSpan RefreshRequestInterval = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan ElectionLag = TimeSpan.FromMinutes(10);
    private readonly CurrentMayorService mayors;
    private readonly TimeProvider time;
    private DateTime lastRefreshRequest = DateTime.MinValue;
    private readonly StaleWhileRevalidate<MayorSnapshot?> firstMayor;
    private readonly StaleWhileRevalidate<int?> phase;
    private readonly StaleWhileRevalidate<string?> ballotLeader;

    public DerpySchedule(Mayor.Client.Api.IMayorApi mayorApi, Mayor.Client.Api.IElectionPeriodsApi electionApi, CurrentMayorService mayors,
        ILogger<DerpySchedule> logger, TimeProvider? time = null, TimeSpan? firstLoadCap = null)
    {
        this.mayors = mayors;
        this.time = time ?? TimeProvider.System;
        var cap = firstLoadCap ?? FirstLoadCap;
        void Log(Exception e) => logger.LogWarning(e, "could not load the Derpy schedule data");
        firstMayor = new(() => mayors.GetCurrentMayorSnapshot()!, TimeSpan.FromMinutes(1), cap, this.time, onError: Log);
        phase = new(() => LoadPhase(electionApi), TimeSpan.FromHours(6), cap, this.time, onError: Log);
        ballotLeader = new(() => LoadBallotLeader(mayorApi), TimeSpan.FromMinutes(20), cap, this.time, onError: Log);
    }

    public async Task<DerpyOutlook> GetOutlook()
    {
        var now = time.GetUtcNow().UtcDateTime;
        var phaseTask = phase.Get();
        var mayorTask = KnownMayor();
        var knownPhase = await phaseTask;
        var cyclePhase = knownPhase ?? DerpyCalendar.DefaultPhase;
        var justStarted = ExpectedYearStartedJustNow(now, cyclePhase);
        var mayor = await mayorTask;
        if (justStarted != null)
            mayor = RefreshedMayor(now, DerpyCalendar.TermStart(justStarted.Value));
        if (mayor == null && knownPhase == null)
            return DerpyOutlook.Unknown;
        if (IsDerpy(mayor?.Name) && IsDerpyYear(now, knownPhase))
            return Outlook(DerpyStatus.InOffice, DerpyCalendar.YearAt(now));
        var year = justStarted ?? DerpyCalendar.NextDerpyYear(now, cyclePhase);
        return Outlook(await StatusBeforeTerm(now, year), year);
    }

    /// <summary>
    /// The expected Derpy year while it started less than <see cref="ElectionLag"/> ago: the mayor service may still name the
    /// previous mayor, so the term is reported as pending (not lost) until it names Derpy.
    /// </summary>
    private static int? ExpectedYearStartedJustNow(DateTime now, int cyclePhase)
    {
        var year = DerpyCalendar.YearAt(now);
        var started = year % DerpyCalendar.DerpyCycle == cyclePhase && now < DerpyCalendar.TermStart(year) + ElectionLag;
        return started ? year : null;
    }

    /// <summary>
    /// The mayor the service already knows (it refreshes itself), else its capped first load. No load may run next to
    /// <see cref="RefreshedMayor"/> once a mayor is known: the service skips a requested refresh while another one runs.
    /// </summary>
    private Task<MayorSnapshot?> KnownMayor()
        => mayors.PeekCurrentMayor() is { } known ? Task.FromResult<MayorSnapshot?>(known) : firstMayor.Get();

    /// <summary>
    /// The known mayor after requesting a refresh: at most every <see cref="RefreshRequestInterval"/>, none for a mayor that
    /// was just loaded in this term. Never waits for the service.
    /// </summary>
    private MayorSnapshot? RefreshedMayor(DateTime now, DateTime termStart)
    {
        var known = mayors.PeekCurrentMayor();
        var justLoaded = known?.LoadedAt >= termStart && now - known.LoadedAt < RefreshRequestInterval;
        if (justLoaded || now - lastRefreshRequest < RefreshRequestInterval)
            return known;
        lastRefreshRequest = now;
        mayors.RequestRefresh();
        return mayors.PeekCurrentMayor();
    }

    /// <summary>
    /// False once the known cycle says the running year is not Derpy's: the cached mayor (refreshed hourly) may still name him after
    /// his term ended. With an unknown phase the mayor service is trusted.
    /// </summary>
    private static bool IsDerpyYear(DateTime now, int? knownPhase)
        => knownPhase == null || DerpyCalendar.YearAt(now) % DerpyCalendar.DerpyCycle == knownPhase;

    private static bool IsDerpy(string? name) => string.Equals(name, DerpyName, StringComparison.OrdinalIgnoreCase);

    private static DerpyOutlook Outlook(DerpyStatus status, int year) => new(status, year, DerpyCalendar.TermStart(year), DerpyCalendar.TermStart(year + 1));

    private async Task<DerpyStatus> StatusBeforeTerm(DateTime now, int year)
    {
        if (now < DerpyCalendar.TermStart(year) - BallotLead)
            return DerpyStatus.Scheduled;
        var leader = await ballotLeader.Get();
        if (leader == null)
            return DerpyStatus.Scheduled;
        return IsDerpy(leader) ? DerpyStatus.Leading : DerpyStatus.Trailing;
    }

    /// <summary>The cycle phase: the year of the latest Derpy win in the last 130 days (one cycle is 124 days) modulo the cycle.</summary>
    private async Task<int?> LoadPhase(Mayor.Client.Api.IElectionPeriodsApi electionApi)
    {
        var now = time.GetUtcNow();
        var periods = await electionApi.ElectionPeriodRangeGetAsync((now - HistoryLookback).ToUnixTimeMilliseconds(), now.ToUnixTimeMilliseconds());
        var win = periods?.Where(p => p?.Winner != null && IsDerpy(p.Winner.Name)).OrderByDescending(p => p.Year).FirstOrDefault();
        return win == null ? null : (int)win.Year % DerpyCalendar.DerpyCycle;
    }

    private static async Task<string?> LoadBallotLeader(Mayor.Client.Api.IMayorApi mayorApi)
        => (await mayorApi.MayorNextGetAsync())?.Name;
}
