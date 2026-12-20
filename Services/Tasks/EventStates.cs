using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Whether an event (see <see cref="EventOnlyLoot.Sets"/>) runs at one point in time.
/// </summary>
/// <param name="Key">The event's stable key (<see cref="EventLootSet.Key"/>)</param>
/// <param name="Name">Display name</param>
/// <param name="Active">True only when the event plainly runs; an uncertain one (mayor unknown, a Foxy extra event that may
/// be scheduled) is not active</param>
/// <param name="Known">False when it could not be decided (see <see cref="Active"/>)</param>
/// <param name="EndsAt">When the running event ends, null when not active or unknown</param>
/// <param name="NextStartAt">When an event that does not run starts again, null when unknown</param>
public sealed record EventState(string Key, string Name, bool Active, bool Known, DateTime? EndsAt, DateTime? NextStartAt)
{
    internal static EventState Of(EventLootSet set, DateTime utc, MayorSnapshot mayor)
    {
        var availability = set.Window.Check(utc, mayor);
        var active = IsPlainlyRunning(availability);
        var known = active || !availability.Available;
        return new EventState(set.Key, set.Name, active, known,
            active ? set.Window.RunEndsAt(utc, mayor) : null,
            active ? null : availability.NextAvailableAt);
    }

    /// <summary>Available without a note: <see cref="SkyblockEvent.Check"/> notes every uncertain case.</summary>
    internal static bool IsPlainlyRunning(TaskAvailability availability) => availability.Available && availability.Note == null;
}

/// <summary>The state of every event at one point in time, see <see cref="EventState"/>.</summary>
public sealed class EventStates
{
    private readonly Dictionary<string, EventState> byKey;

    private EventStates(Dictionary<string, EventState> byKey, DateTime asOf)
    {
        this.byKey = byKey;
        AsOf = asOf;
    }

    /// <summary>The moment the states were decided for (what <see cref="NextChangeAt"/> is measured from).</summary>
    public DateTime AsOf { get; }

    /// <summary>Every event of <see cref="EventOnlyLoot.Sets"/> at <paramref name="utc"/>; <paramref name="mayor"/> null when unknown.</summary>
    public static EventStates At(DateTime utc, MayorSnapshot mayor)
        => new(EventOnlyLoot.Sets.ToDictionary(s => s.Key, s => EventState.Of(s, utc, mayor), StringComparer.OrdinalIgnoreCase), utc);

    public IReadOnlyCollection<EventState> All => byKey.Values;

    /// <summary>The state of the event with <paramref name="key"/>, null for an unknown key.</summary>
    public EventState Get(string key) => key != null ? byKey.GetValueOrDefault(key) : null;

    /// <summary>
    /// Changes whenever an event starts, ends or becomes uncertain: caches of results that depend on the states key on it,
    /// so an ended event is never served from a cache.
    /// </summary>
    public string Fingerprint => "active:" + Keys(s => s.Active) + ";unknown:" + Keys(s => !s.Known)
        + (Storm.Available ? ";thunderstorm" : "");

    // Weather gates a task without adding an event loot bonus.
    private TaskAvailability Storm => SkyblockEvents.SpiderThunderstorm.Check(AsOf, null);

    private string Keys(Func<EventState, bool> filter)
        => string.Join(",", byKey.Values.Where(filter).Select(s => s.Key).OrderBy(k => k, StringComparer.Ordinal));

    /// <summary>The next known moment an event starts or ends, null when none is known.</summary>
    public DateTime? NextChangeAt => byKey.Values.Select(s => s.Active ? s.EndsAt : s.NextStartAt)
        .Append(Storm.NextAvailableAt ?? SkyblockEvents.SpiderThunderstorm.RunEndsAt(AsOf, null)).Min();
}

/// <summary>
/// Which event bonuses an estimate counts (see <see cref="EventBonuses"/>): by default (<see cref="ActiveNow"/>) the ones of
/// the events running now, so a bonus is gone the moment its event ends.
/// </summary>
public sealed class EventInclusion
{
    private readonly string mode;
    private readonly HashSet<string> keys;

    private EventInclusion(string mode, HashSet<string> keys = null)
    {
        this.mode = mode;
        this.keys = keys ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public const string ActiveMode = "active";
    public const string AllMode = "all";
    public const string NoneMode = "none";

    public static readonly EventInclusion ActiveNow = new(ActiveMode);
    public static readonly EventInclusion All = new(AllMode);
    public static readonly EventInclusion None = new(NoneMode);

    /// <summary>Exactly the events with these keys, running or not.</summary>
    public static EventInclusion Only(IEnumerable<string> eventKeys)
        => new("only", new HashSet<string>(eventKeys, StringComparer.OrdinalIgnoreCase));

    public bool Includes(EventState state) => mode switch
    {
        ActiveMode => state.Active,
        AllMode => true,
        NoneMode => false,
        _ => keys.Contains(state.Key)
    };

    /// <summary>
    /// The one spelling of this inclusion as a query value: lowercase mode, or the sorted lowercase event keys joined by
    /// commas. The response cache keys on the raw query value, so only this spelling may reach a cached endpoint.
    /// </summary>
    public string CanonicalValue => mode == "only" ? string.Join(",", keys.Select(k => k.ToLowerInvariant()).OrderBy(k => k, StringComparer.Ordinal)) : mode;

    /// <summary>True for an absent value or exactly <see cref="CanonicalValue"/>.</summary>
    public bool IsCanonical(string value) => string.IsNullOrEmpty(value) || value == CanonicalValue;

    /// <summary>Distinguishes inclusions that may give different results, for cache keys.</summary>
    public string Fingerprint => mode == "only" ? "only:" + string.Join(",", keys.OrderBy(k => k, StringComparer.Ordinal)) : mode;

    /// <summary>
    /// Parses a query value: empty or "active" (the default), "all", "none", or a comma separated list of event keys
    /// (<see cref="EventOnlyLoot.Sets"/>). Null for a value with an unknown key.
    /// </summary>
    public static EventInclusion Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Equals(ActiveMode, StringComparison.OrdinalIgnoreCase))
            return ActiveNow;
        if (value.Equals(AllMode, StringComparison.OrdinalIgnoreCase))
            return All;
        if (value.Equals(NoneMode, StringComparison.OrdinalIgnoreCase))
            return None;
        var requested = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (requested.Any(k => EventOnlyLoot.ByKey(k) == null))
            return null;
        return Only(requested.Select(k => EventOnlyLoot.ByKey(k).Key));
    }
}

/// <summary>The event states an estimate was made at and which of the bonuses it counts.</summary>
public sealed record EventSelection(EventStates States, EventInclusion Inclusion)
{
    public bool Includes(EventState state) => state != null && Inclusion.Includes(state);

    /// <summary>Cache key part: inclusion and states.</summary>
    public string Fingerprint => Inclusion.Fingerprint + "|" + States.Fingerprint;
}

/// <summary>
/// The current time and the mayor of the running term, for deciding which events run (<see cref="EventStates"/>).
/// <see cref="CurrentMayorService"/> refreshes hourly and serves its last mayor meanwhile, so after a term change it still
/// names the old mayor and their perks (a Mining Fiesta) for up to an hour: a snapshot loaded in an earlier term counts as
/// unknown here (<see cref="ForTermAt"/>), which ends perk events with the term, and a refresh is requested.
/// </summary>
public class SkyblockEventClock
{
    private static readonly TimeSpan MayorReadTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RefreshRequestInterval = TimeSpan.FromSeconds(15);
    /// <summary>How long after a term change the mayor service may still name the previous mayor (see DerpySchedule.ElectionLag).</summary>
    internal static readonly TimeSpan TermChangeLag = TimeSpan.FromMinutes(10);
    private readonly CurrentMayorService mayors;
    private readonly TimeProvider time;
    private long lastRefreshRequestTicks;

    public SkyblockEventClock(CurrentMayorService mayors = null, TimeProvider time = null)
    {
        this.mayors = mayors;
        this.time = time ?? TimeProvider.System;
    }

    public DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>The event states now, from the mayor of the running term (null mayor when unknown).</summary>
    public async Task<EventStates> Current(CancellationToken cancellationToken = default)
        => EventStates.At(Now, await CurrentMayor(cancellationToken));

    /// <summary>The mayor of the running term, null when it can not be loaded in time or is from an earlier term.</summary>
    public async Task<MayorSnapshot> CurrentMayor(CancellationToken cancellationToken = default)
    {
        if (mayors == null)
            return null;
        try
        {
            return ForTermAt(await mayors.GetCurrentMayorSnapshot().WaitAsync(MayorReadTimeout, cancellationToken), Now);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// <paramref name="mayor"/>, or null when it was loaded before the term running at <paramref name="now"/> started (or
    /// within <see cref="TermChangeLag"/> after it); then a reload is requested.
    /// </summary>
    public MayorSnapshot ForTermAt(MayorSnapshot mayor, DateTime now)
    {
        if (!IsFromEarlierTerm(mayor, now))
            return mayor;
        RequestRefresh(now);
        return null;
    }

    /// <summary>
    /// True when <paramref name="mayor"/> was loaded before the running term started, or within <see cref="TermChangeLag"/>
    /// after a term start without naming a different mayor than before (the service may still have named the old one).
    /// </summary>
    internal static bool IsFromEarlierTerm(MayorSnapshot mayor, DateTime now)
    {
        if (mayor?.LoadedAt is not { } loadedAt)
            return false;
        if (SkyblockCalendar.MayorTermOf(loadedAt) < SkyblockCalendar.MayorTermOf(now))
            return true;
        var inLag = SkyblockCalendar.MayorTermOf(loadedAt - TermChangeLag) < SkyblockCalendar.MayorTermOf(loadedAt);
        return inLag && !mayor.ChangedFromPrevious;
    }

    /// <summary>
    /// The mayor of the running term from what the service has loaded so far, never waiting (null when none is loaded, from an
    /// earlier term, or in the lag after a term change): for paths that run per period, where an unknown mayor just makes
    /// the event window uncertain.
    /// </summary>
    public MayorSnapshot LoadedMayor() => mayors == null ? null : ForTermAt(mayors.PeekCurrentMayor(), Now);

    private void RequestRefresh(DateTime now)
    {
        var last = Interlocked.Read(ref lastRefreshRequestTicks);
        if (now.Ticks - last < RefreshRequestInterval.Ticks)
            return;
        if (Interlocked.CompareExchange(ref lastRefreshRequestTicks, now.Ticks, last) == last)
            mayors?.RequestRefresh();
    }
}
