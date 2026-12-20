using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Whether a task can be done right now. <see cref="Available"/> stays true when that could not be
/// determined (for example the mayor service is down): an uncertain task is never hidden, the note says why.
/// </summary>
/// <param name="Available">False only when the required event is known not to run</param>
/// <param name="Note">Why it is (or may not be) possible, null for a task that is plainly available</param>
/// <param name="NextAvailableAt">When it is possible again, null when it is possible now or that is unknown</param>
public record TaskAvailability(bool Available, string Note = null, DateTime? NextAvailableAt = null)
{
    public static readonly TaskAvailability Always = new(true);
}

/// <summary>
/// The current mayor (lowercase name, as <see cref="CurrentMayorService"/> stores it) and the names and descriptions of their
/// perks, plus the minister when known: the election's runner-up, who grants one perk of theirs for the same term.
/// </summary>
public record MayorSnapshot(string Name, IReadOnlyList<MayorPerk> Perks = null, MinisterSnapshot Minister = null)
{
    /// <summary>
    /// When <see cref="CurrentMayorService"/> loaded it, null when unknown (tests, hand built snapshots). The service refreshes
    /// hourly, so a snapshot loaded before a term change still names the old mayor for a while (see
    /// <see cref="SkyblockEventClock.ForTermAt"/>).
    /// </summary>
    public DateTime? LoadedAt { get; init; }

    /// <summary>
    /// True when the load that produced it named a different mayor than the one before: a mayor that differs from the previous
    /// term's is the new term's, however soon after the term change it was loaded.
    /// </summary>
    public bool ChangedFromPrevious { get; init; }

    /// <summary>Null when the mayor is unknown, perks unknown for a known name.</summary>
    public static MayorSnapshot FromName(string name) => name == null ? null : new MayorSnapshot(name);

    /// <summary>Whether the mayor or the minister grants <paramref name="perkName"/>.</summary>
    public bool HasPerk(string perkName) =>
        (Perks?.Any(p => IsPerk(p, perkName)) ?? false) || IsPerk(Minister?.Perk, perkName);

    private static bool IsPerk(MayorPerk perk, string perkName) =>
        perk != null && string.Equals(perk.Name, perkName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the mayor or the minister grants <paramref name="perkName"/> with <paramref name="text"/> in its description.</summary>
    public bool HasPerkMentioning(string perkName, string text) =>
        (Perks?.Any(p => IsPerkMentioning(p, perkName, text)) ?? false) || IsPerkMentioning(Minister?.Perk, perkName, text);

    /// <summary>
    /// Whether Foxy's Extra Event perk may schedule an extra <paramref name="eventKeyword"/> event: granted by the mayor or the
    /// minister, or a Foxy term whose perks are unknown (don't hide on uncertainty).
    /// </summary>
    public bool MayScheduleExtraEvent(string eventKeyword) =>
        Name == "foxy" && Perks == null || HasPerkMentioning(ExtraEventPerk, eventKeyword);

    public const string ExtraEventPerk = "Extra Event";

    private static bool IsPerkMentioning(MayorPerk perk, string perkName, string text) =>
        IsPerk(perk, perkName) && (perk.Description?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>The name with a capital first letter, for notes.</summary>
    public string DisplayName => string.IsNullOrEmpty(Name) ? Name : char.ToUpperInvariant(Name[0]) + Name[1..];
}

public record MayorPerk(string Name, string Description);

/// <summary>The minister (lowercase name) and the one perk they grant.</summary>
public record MinisterSnapshot(string Name, MayorPerk Perk);

/// <summary>
/// A SkyBlock event or mayor perk a task can only be done during (see <see cref="MethodTask.RequiredEvent"/>).
/// </summary>
public abstract class SkyblockEvent
{
    /// <summary>Display name, e.g. "Spooky Festival".</summary>
    public abstract string Name { get; }

    /// <summary>Availability at <paramref name="utcNow"/>; <paramref name="mayor"/> is null when the mayor is unknown.</summary>
    public abstract TaskAvailability Check(DateTime utcNow, MayorSnapshot mayor);

    /// <summary>
    /// When the run going on at <paramref name="utcNow"/> ends, assuming <see cref="Check"/> says it runs; null when that is
    /// not known.
    /// </summary>
    public virtual DateTime? RunEndsAt(DateTime utcNow, MayorSnapshot mayor) => null;
}

/// <summary>The SkyBlock events tasks declare as <see cref="MethodTask.RequiredEvent"/>.</summary>
public static class SkyblockEvents
{
    /// <summary>
    /// Diana's Mythological Ritual perk. The election API marks it minister: false today, so normally only a Diana term has
    /// it, or Jerry's Perkpocalypse while it rotates to Diana (not visible in the mayor data); a minister granting it counts
    /// as well, should Hypixel ever make it a minister perk.
    /// </summary>
    public static readonly SkyblockEvent MythologicalRitual = new MythologicalRitualEvent();

    /// <summary>
    /// Spooky sea creatures bite while the Fear Mongerer is in the Hub, Autumn 26 to Late Autumn 3 (the Spooky Festival is
    /// Autumn 29-31). Foxy's Extra Event perk can schedule another one at a time the mayor data does not show.
    /// </summary>
    public static readonly CalendarEvent SpookyFestival = new("Spooky Festival",
        SkyblockCalendar.Day(SkyblockCalendar.Autumn, 26), SkyblockCalendar.Day(SkyblockCalendar.LateAutumn, 3),
        "the Spooky Festival, while the Fear Mongerer is in the Hub (Autumn 26 to Late Autumn 3)",
        extraEventKeyword: "Spooky");

    // Land mobs drop festival candy only on Autumn 29–31. Spooky fishing has a longer window.
    public static readonly CalendarEvent SpookyCandy = new("Spooky Festival",
        SkyblockCalendar.Day(SkyblockCalendar.Autumn, 29), SkyblockCalendar.Day(SkyblockCalendar.Autumn, 31),
        "the Spooky Festival (Autumn 29–31)", extraEventKeyword: "Spooky");

    /// <summary>Jerry's Workshop opens for all of Late Winter and throughout real-world December.</summary>
    public static readonly CalendarEvent JerrysWorkshop = new("Jerry's Workshop",
        SkyblockCalendar.Day(SkyblockCalendar.LateWinter, 1), SkyblockCalendar.Day(SkyblockCalendar.LateWinter, 31),
        "the Season of Jerry, while Jerry's Workshop is open (all of Late Winter and real-world December)",
        realMonthOpen: 12);

    // https://hypixelskyblock.minecraft.wiki/w/Season_of_Jerry
    // No extra event keyword: Foxy's Extra Event perk schedules a Mining Fiesta, Fishing Festival or Spooky Festival, never
    // this battle, so a Foxy term must not list it outside the calendar days.
    public static readonly CalendarEvent SeasonOfJerry = new("Season of Jerry",
        SkyblockCalendar.Day(SkyblockCalendar.LateWinter, 24), SkyblockCalendar.Day(SkyblockCalendar.LateWinter, 26),
        "the Season of Jerry battle (Late Winter 24 to 26)");

    /// <summary>
    /// Marina's Fishing Festival perk (sharks), the first 3 days of each SkyBlock month, granted by the mayor or the minister.
    /// When the minister could not be loaded, only the calendar decides outside the mayor's perks.
    /// </summary>
    public static readonly SkyblockEvent FishingFestival = new FishingFestivalEvent();

    /// <summary>
    /// Cole's Mining Fiesta perk, granted by the mayor or the minister. Fiestas last Cole's whole term now (no calendar
    /// window). No task requires it: it only marks the loot of <see cref="EventOnlyLoot"/> as event drops.
    /// </summary>
    public static readonly SkyblockEvent MiningFiesta = new MiningFiestaEvent();
    public static readonly SkyblockEvent SpiderThunderstorm = new SpiderThunderstormEvent();
}

// The first storm starts 40 minutes after the SkyBlock epoch, then every third hour.
// https://mat9369.github.io/skyblock-rain-timer/
internal sealed class SpiderThunderstormEvent : SkyblockEvent
{
    public override string Name => "Spider's Den Thunderstorm";

    public override TaskAvailability Check(DateTime utcNow, MayorSnapshot mayor)
    {
        var start = Start(utcNow);
        return utcNow >= start ? TaskAvailability.Always
            : new TaskAvailability(false, "Toxic Rain Slimes only spawn during a thunderstorm in the Spider's Den.", start);
    }

    public override DateTime? RunEndsAt(DateTime utcNow, MayorSnapshot mayor) => Start(utcNow).AddMinutes(20);

    private static DateTime Start(DateTime now)
    {
        var start = now.Date.AddHours(now.Hour / 3 * 3).AddMinutes(35);
        return now >= start.AddMinutes(20) ? start.AddHours(3) : start;
    }
}

/// <summary>
/// The SkyBlock calendar: a year is 124 real hours of 12 months with 31 days of 20 minutes each,
/// year 1 started on 2019-06-11 17:55 UTC (same epoch as Coflnet.Sky.Core.Constants.SkyblockYear).
/// </summary>
public static class SkyblockCalendar
{
    public static readonly DateTime Epoch = new(2019, 6, 11, 17, 55, 0, DateTimeKind.Utc);
    public static readonly TimeSpan DayLength = TimeSpan.FromMinutes(20);
    public const int DaysPerMonth = 31;
    public const int DaysPerYear = 12 * DaysPerMonth;
    public static readonly TimeSpan YearLength = DayLength * DaysPerYear;

    // zero based month indices, Early Spring is 0
    public const int Months = 12;
    public const int LateSpring = 2;
    public const int Autumn = 7;
    public const int LateAutumn = 8;
    public const int LateWinter = 11;

    /// <summary>Zero based day of the year of a (zero based) month and its 1 based day.</summary>
    public static int Day(int month, int dayOfMonth) => month * DaysPerMonth + dayOfMonth - 1;

    /// <summary>Zero based day of the SkyBlock year at <paramref name="utc"/> (0 = Early Spring 1).</summary>
    public static int DayOfYear(DateTime utc)
    {
        var days = (long)Math.Floor((utc - Epoch) / DayLength);
        return (int)(((days % DaysPerYear) + DaysPerYear) % DaysPerYear);
    }

    /// <summary>
    /// The day a new mayor takes office, Late Spring 27 (the term anchor of <see cref="Services.DerpyCalendar"/> is this day of
    /// year 1). Mayor and minister perks end with the term.
    /// </summary>
    public static readonly int MayorTermStartDay = Day(LateSpring, 27);

    /// <summary>When the mayor term running at <paramref name="utc"/> ends (the next term starts).</summary>
    public static DateTime MayorTermEnd(DateTime utc)
    {
        var next = NextStartOf(MayorTermStartDay, utc);
        return next > utc ? next : next + YearLength;
    }

    /// <summary>Number of the mayor term running at <paramref name="utc"/>, increasing by one per term.</summary>
    public static long MayorTermOf(DateTime utc) => (long)Math.Floor((utc - Epoch - DayLength * MayorTermStartDay) / YearLength);

    /// <summary>The next real time at or after <paramref name="utc"/> on which day <paramref name="dayOfYear"/> starts.</summary>
    public static DateTime NextStartOf(int dayOfYear, DateTime utc)
    {
        var years = Math.Floor((utc - Epoch) / YearLength);
        var start = Epoch + YearLength * years + DayLength * dayOfYear;
        return start >= utc ? start : start + YearLength;
    }
}

/// <summary>An event on fixed days of every SkyBlock year (inclusive day range), optionally also open for a real month.</summary>
public class CalendarEvent : SkyblockEvent
{
    private readonly int firstDay;
    private readonly int lastDay;
    private readonly string window;
    private readonly int? realMonthOpen;
    private readonly string extraEventKeyword;

    public CalendarEvent(string name, int firstDay, int lastDay, string window,
        int? realMonthOpen = null, string extraEventKeyword = null)
    {
        Name = name;
        this.firstDay = firstDay;
        this.lastDay = lastDay;
        this.window = window;
        this.realMonthOpen = realMonthOpen;
        this.extraEventKeyword = extraEventKeyword;
    }

    public override string Name { get; }

    /// <summary>True while the event runs (ignores extra events a mayor perk schedules).</summary>
    public bool IsRunningAt(DateTime utc) => realMonthOpen == utc.Month || IsCalendarDay(utc);

    private bool IsCalendarDay(DateTime utc)
    {
        var day = SkyblockCalendar.DayOfYear(utc);
        return day >= firstDay && day <= lastDay;
    }

    /// <summary>The start of the day after the last calendar day, or the end of the real month it is open for.</summary>
    public override DateTime? RunEndsAt(DateTime utcNow, MayorSnapshot mayor)
    {
        if (IsCalendarDay(utcNow))
            return SkyblockCalendar.NextStartOf((lastDay + 1) % SkyblockCalendar.DaysPerYear, utcNow);
        if (realMonthOpen == utcNow.Month)
            return new DateTime(utcNow.Year, utcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
        return null;
    }

    public override TaskAvailability Check(DateTime utcNow, MayorSnapshot mayor)
    {
        if (IsRunningAt(utcNow))
            return TaskAvailability.Always;
        if (MayorMaySchedule(mayor))
            return new TaskAvailability(true,
                $"Only possible during {window}. Foxy's Extra Event perk schedules an extra {Name} this year, check the in-game calendar.");
        // no relative time in the note: it is cached on the web, clients render NextAvailableAt themselves
        return new TaskAvailability(false, $"Only possible during {window}.", NextStart(utcNow));
    }

    private bool MayorMaySchedule(MayorSnapshot mayor)
        => extraEventKeyword != null && mayor?.Name != null && mayor.MayScheduleExtraEvent(extraEventKeyword);

    private DateTime NextStart(DateTime utc)
    {
        var next = SkyblockCalendar.NextStartOf(firstDay, utc);
        if (realMonthOpen is not int month)
            return next;
        var realStart = new DateTime(utc.Year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        if (realStart < utc)
            realStart = realStart.AddYears(1);
        return realStart < next ? realStart : next;
    }
}

/// <summary>Diana's Mythological Ritual perk, see <see cref="SkyblockEvents.MythologicalRitual"/>.</summary>
public class MythologicalRitualEvent : SkyblockEvent
{
    public const string PerkName = "Mythological Ritual";

    public override string Name => PerkName;

    public override TaskAvailability Check(DateTime utcNow, MayorSnapshot mayor)
    {
        if (mayor?.Name == null)
            return new TaskAvailability(true,
                "Needs Mayor Diana's Mythological Ritual perk. The current mayor could not be checked.");
        if (mayor.Name == "diana" || mayor.HasPerk(PerkName))
            return TaskAvailability.Always;
        if (mayor.Name == "jerry")
            return new TaskAvailability(true,
                "Needs Mayor Diana's Mythological Ritual perk: only possible while Jerry's Perkpocalypse grants Diana's perks.");
        return new TaskAvailability(false,
            $"Needs Mayor Diana's Mythological Ritual perk (current mayor: {mayor.DisplayName}). Possible again once Diana wins an election.");
    }
}

/// <summary>Marina's Fishing Festival perk, see <see cref="SkyblockEvents.FishingFestival"/>.</summary>
public class FishingFestivalEvent : SkyblockEvent
{
    public const string PerkName = "Fishing Festival";
    public const int FestivalDays = 3;
    private const string Window = "the Fishing Festival, the first 3 days of each SkyBlock month while Marina's Fishing Festival perk is active (as mayor or minister)";

    public override string Name => PerkName;

    public override TaskAvailability Check(DateTime utcNow, MayorSnapshot mayor)
    {
        var perkActive = mayor != null && (mayor.HasPerk(PerkName) || mayor.Name == "marina" && mayor.Perks == null);
        if (IsFestivalDay(utcNow))
            return perkActive ? TaskAvailability.Always : FestivalDayWithoutPerk(mayor);
        if (mayor?.Name == null)
            return new TaskAvailability(true, $"Only possible during {Window}. The current mayor could not be checked.");
        if (mayor.MayScheduleExtraEvent(PerkName))
            return FoxyExtraEvent;
        // without the perk on the mayor the next month only has a festival if the minister grants it
        return new TaskAvailability(false, $"Only possible during {Window}.", perkActive ? NextMonthStart(utcNow) : null);
    }

    private static readonly TaskAvailability FoxyExtraEvent = new(true,
        $"Only possible during {Window}. Foxy's Extra Event perk schedules an extra Fishing Festival this year, check the in-game calendar.");

    private static TaskAvailability FestivalDayWithoutPerk(MayorSnapshot mayor)
    {
        if (mayor?.Name == null)
            return new TaskAvailability(true, $"Only possible during {Window}. The current mayor could not be checked.");
        if (mayor.MayScheduleExtraEvent(PerkName))
            return FoxyExtraEvent;
        // neither the mayor nor the known minister grants the perk, so no festival runs this month
        if (mayor.Minister != null)
            return new TaskAvailability(false, $"Only possible during {Window}.");
        return new TaskAvailability(true,
            $"Only possible during {Window}. The current mayor does not have the perk, it only runs if Marina is the minister (not checked).");
    }

    public static bool IsFestivalDay(DateTime utc) => SkyblockCalendar.DayOfYear(utc) % SkyblockCalendar.DaysPerMonth < FestivalDays;

    /// <summary>The end of the festival days, or of the mayor term granting the perk when that comes first.</summary>
    public override DateTime? RunEndsAt(DateTime utcNow, MayorSnapshot mayor)
    {
        if (!IsFestivalDay(utcNow))
            return null;
        var monthStart = SkyblockCalendar.DayOfYear(utcNow) / SkyblockCalendar.DaysPerMonth * SkyblockCalendar.DaysPerMonth;
        var festivalEnd = SkyblockCalendar.NextStartOf(monthStart + FestivalDays, utcNow);
        var termEnd = SkyblockCalendar.MayorTermEnd(utcNow);
        return festivalEnd < termEnd ? festivalEnd : termEnd;
    }

    private static DateTime NextMonthStart(DateTime utc)
    {
        var month = SkyblockCalendar.DayOfYear(utc) / SkyblockCalendar.DaysPerMonth;
        return SkyblockCalendar.NextStartOf((month + 1) % SkyblockCalendar.Months * SkyblockCalendar.DaysPerMonth, utc);
    }
}

/// <summary>Cole's Mining Fiesta perk, see <see cref="SkyblockEvents.MiningFiesta"/>.</summary>
public class MiningFiestaEvent : SkyblockEvent
{
    public const string PerkName = "Mining Fiesta";
    private const string Window = "the Mining Fiesta, while Cole's Mining Fiesta perk is active (as mayor or minister)";

    public override string Name => PerkName;

    public override TaskAvailability Check(DateTime utcNow, MayorSnapshot mayor)
    {
        if (mayor?.Name == null)
            return new TaskAvailability(true, $"Only possible during {Window}. The current mayor could not be checked.");
        if (mayor.HasPerk(PerkName) || mayor.Name == "cole" && mayor.Perks == null)
            return TaskAvailability.Always;
        if (mayor.MayScheduleExtraEvent(PerkName))
            return new TaskAvailability(true,
                $"Only possible during {Window}. Foxy's Extra Event perk schedules an extra Mining Fiesta this year, check the in-game calendar.");
        return new TaskAvailability(false, $"Only possible during {Window}.");
    }

    /// <summary>A Fiesta lasts the term of the mayor or minister granting it.</summary>
    public override DateTime? RunEndsAt(DateTime utcNow, MayorSnapshot mayor) => SkyblockCalendar.MayorTermEnd(utcNow);
}
