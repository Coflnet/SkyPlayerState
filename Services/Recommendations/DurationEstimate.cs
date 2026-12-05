using System;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>How long a recommendation keeps the player busy, travel (warp and walk) included.</summary>
public static class DurationEstimate
{
    /// <summary>
    /// Makes the minutes of <paramref name="item"/> one consistent range. A provider range wins over the kind default,
    /// one bound is copied to the other, a lone <see cref="ValueEstimate.ActiveMinutes"/> becomes min = max, and
    /// <see cref="ValueEstimate.ActiveMinutes"/> is always the midpoint of the range. Open-ended kinds keep everything
    /// null, and an item that is not due yet gets no duration: there is nothing to do until then.
    /// </summary>
    public static void ApplyKindDefaults(Recommendation item, RecommendationKindInfo kind, DateTime now)
    {
        if (item.DueAt > now)
            return;
        var range = ProviderRange(item.Value) ?? KindRange(kind);
        if (range == null)
            return;
        item.Value ??= new ValueEstimate();
        SetRange(item.Value, range.Value.Min, range.Value.Max);
    }

    private static (double Min, double Max)? ProviderRange(ValueEstimate value)
    {
        if (value == null)
            return null;
        var min = Finite(value.ActiveMinutesMin) ?? Finite(value.ActiveMinutesMax) ?? Finite(value.ActiveMinutes);
        var max = Finite(value.ActiveMinutesMax) ?? Finite(value.ActiveMinutesMin) ?? Finite(value.ActiveMinutes);
        if (min == null || max == null)
            return null;
        return (Math.Min(min.Value, max.Value), Math.Max(min.Value, max.Value));
    }

    private static (double Min, double Max)? KindRange(RecommendationKindInfo kind)
    {
        var min = Finite(kind?.DefaultActiveMinutesMin) ?? Finite(kind?.DefaultActiveMinutesMax);
        var max = Finite(kind?.DefaultActiveMinutesMax) ?? Finite(kind?.DefaultActiveMinutesMin);
        if (min == null || max == null)
            return null;
        return (Math.Min(min.Value, max.Value), Math.Max(min.Value, max.Value));
    }

    private static double? Finite(double? value) => value is { } v && double.IsFinite(v) ? v : null;

    private static void SetRange(ValueEstimate value, double min, double max)
    {
        value.ActiveMinutesMin = min;
        value.ActiveMinutesMax = max;
        value.ActiveMinutes = (min + max) / 2;
    }

    /// <summary>
    /// Sets the minutes of an item covering <paramref name="remaining"/> items: per item time scaled by the count plus
    /// the travel once, rounded to whole minutes with a minimum of 1. Other value fields stay untouched. A
    /// non-finite input leaves the minutes unknown.
    /// </summary>
    public static void ApplyItemsRange(Recommendation item, int remaining, double minPerItem, double maxPerItem, double travelMin, double travelMax)
    {
        if (!AllFinite(minPerItem, maxPerItem, travelMin, travelMax))
            return;
        var count = Math.Max(remaining, 0);
        var min = WholeMinutes(count * minPerItem + travelMin);
        var max = Math.Max(min, WholeMinutes(count * maxPerItem + travelMax));
        item.Value ??= new ValueEstimate();
        SetRange(item.Value, min, max);
    }

    private static bool AllFinite(params double[] values) => values.All(double.IsFinite);

    private static double WholeMinutes(double minutes) => Math.Max(1, Math.Round(minutes, MidpointRounding.AwayFromZero));
}
