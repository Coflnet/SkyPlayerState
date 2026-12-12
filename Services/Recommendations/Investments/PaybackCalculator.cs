using System;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Both payback figures of one investment, null when unknown.</summary>
/// <param name="Hours">(cost − resale) ÷ gain, in active hours of the task; the full payback while the resale value is unknown.</param>
/// <param name="HoursFull">cost ÷ gain, in active hours of the task.</param>
/// <param name="CalendarDays"><paramref name="Hours"/> turned into calendar days at the player's active hours per week on the task.</param>
public sealed record Payback(double? Hours, double? HoursFull, double? CalendarDays)
{
    public static readonly Payback None = new(null, null, null);
}

/// <summary>
/// The one payback formula every investment source uses (plan "Stage 2 model"). The gain is per ACTIVE hour of the task it
/// improves, so the payback is in active hours; <c>activeHoursPerWeek</c> (see <see cref="ActiveHours.PerWeek"/>) turns it into
/// calendar days: days = hours ÷ activeHoursPerWeek × 7. A gain that is unknown, zero or negative never pays back (null, never
/// 0 or a negative time), and an unknown cost gives no payback either. A resale value at or above the cost pays back at once.
/// </summary>
public static class PaybackCalculator
{
    public static Payback Of(InvestmentOption option) =>
        Of(option.Cost + option.OpportunityCost, option.ResaleValue, option.DeltaCoinsPerHour, option.ActiveHoursPerWeek);

    public static Payback Of(double? cost, double? resaleValue, double? gainPerActiveHour, double? activeHoursPerWeek)
    {
        if (cost is not { } c || !double.IsFinite(c) || c < 0)
            return Payback.None;
        if (gainPerActiveHour is not { } gain || !double.IsFinite(gain) || gain <= 0)
            return Payback.None;
        var full = c / gain;
        var hours = NetCost(c, resaleValue) / gain;
        return new Payback(hours, full, CalendarDays(hours, activeHoursPerWeek));
    }

    private static double NetCost(double cost, double? resaleValue)
        => resaleValue is { } resale && double.IsFinite(resale) && resale > 0 ? Math.Max(0, cost - resale) : cost;

    private static double? CalendarDays(double activeHours, double? activeHoursPerWeek)
    {
        if (activeHoursPerWeek is not { } perWeek || !double.IsFinite(perWeek) || perWeek <= 0)
            return null;
        return activeHours / perWeek * 7;
    }
}

/// <summary>How many hours a week the player spends on a task, from the activity history behind the personal estimate.</summary>
public static class ActiveHours
{
    /// <summary>Half-life of <see cref="TaskEstimate.PersonalTrackedMinutes"/> (TaskPeriodFolder and TaskEstimator decay by 0.5 per 7 days).</summary>
    public const double HalfLifeDays = 7;

    /// <summary>
    /// <see cref="TaskEstimate.PersonalTrackedMinutes"/> is the player's time on the task, each minute weighted 0.5^(age/7 days).
    /// At a steady h hours per week (h/7 per day) that sum settles at ∫ h/7 · 0.5^(t/T) dt = h/7 · T/ln 2 hours (T the half-life
    /// in days), so h = minutes ÷ 60 × ln 2 × 7/T; with T = 7 days that is minutes ÷ 60 × ln 2.
    /// It lags a change of habit by about a week and underestimates a player who only just started. Null without tracked time.
    /// </summary>
    public static double? PerWeek(TaskEstimate estimate)
    {
        var minutes = estimate?.PersonalTrackedMinutes ?? 0;
        if (!double.IsFinite(minutes) || minutes <= 0)
            return null;
        return minutes / 60 * Math.Log(2) * (7 / HalfLifeDays);
    }
}
