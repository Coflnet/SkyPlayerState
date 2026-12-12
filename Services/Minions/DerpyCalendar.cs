using System;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>The time a mayor is in office.</summary>
public record DerpyTerm(DateTime Start, DateTime End)
{
    public bool Contains(DateTime t) => t >= Start && t < End;
}

/// <summary>
/// The SkyBlock year calendar of mayor terms. The term of year Y starts at <see cref="TermAnchor"/> + Y * 124 h (the same
/// instant the mayor service uses: its year start minus 0.75 h). Derpy won year 512 (2026-09-09 07:15 UTC) and, on the
/// observed 24 year pattern, is in office again in 536 (2027-01-11 07:15 UTC).
/// </summary>
public static class DerpyCalendar
{
    public static readonly DateTime TermAnchor = new(2019, 6, 12, 23, 15, 0, DateTimeKind.Utc);
    public static readonly TimeSpan SkyBlockYear = TimeSpan.FromHours(124);
    public const int DerpyCycle = 24, DefaultPhase = 8;

    public static int YearAt(DateTime t) => (int)Math.Floor((t - TermAnchor) / SkyBlockYear);

    public static DateTime TermStart(int year) => TermAnchor + year * SkyBlockYear;

    public static DerpyTerm TermOf(int year) => new(TermStart(year), TermStart(year + 1));

    /// <summary>The first year after the current one whose number is <paramref name="phase"/> modulo the cycle.</summary>
    public static int NextDerpyYear(DateTime now, int phase)
    {
        var year = YearAt(now) + 1;
        return year + ((phase - year % DerpyCycle) % DerpyCycle + DerpyCycle) % DerpyCycle;
    }
}
