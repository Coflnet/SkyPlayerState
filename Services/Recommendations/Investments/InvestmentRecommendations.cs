using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Turns investment options into <see cref="RecommendationTypes.Investment"/> recommendations: both payback figures from the one
/// <see cref="PaybackCalculator"/>, the gain as coins per active hour of the task, buy steps for the items, and
/// <see cref="Recommendation.Affordable"/> false (marked, not hidden) when the known purse is below the cost. The best
/// <see cref="MaxItems"/> by payback are kept (unknown payback last, then by gain).
/// </summary>
public static class InvestmentRecommendations
{
    public const int MaxItems = 6;

    public static List<Recommendation> From(IEnumerable<InvestmentOption> options, string kind, RecommendationContext ctx,
        IReadOnlySet<string> bazaarTags)
        => InvestmentRanking.TakeVisible(options, kind, ctx, MaxItems).Select(o => ToRecommendation(o, kind, ctx, bazaarTags)).ToList();

    private static Recommendation ToRecommendation(InvestmentOption option, string kind, RecommendationContext ctx, IReadOnlySet<string> bazaarTags)
    {
        var payback = PaybackCalculator.Of(option);
        var steps = Steps(option.Items ?? [], bazaarTags);
        if (option.UnlockSteps != null)
            steps.InsertRange(0, option.UnlockSteps);
        return new Recommendation
        {
            Kind = kind,
            Id = option.Id,
            Type = RecommendationTypes.Investment,
            Title = option.Title,
            Summary = Summary(option, payback),
            OnClick = steps.FirstOrDefault()?.OnClick,
            TaskName = option.TaskName,
            Value = ValueOf(option, payback),
            Steps = steps,
            RequiredItems = option.Items,
            Affordable = Affordable(option.Cost, ctx.Purse),
            DataState = option.DataSeenAt is { } seenAt ? ctx.DataStateOf(seenAt) : DataStates.Undated,
            DataSeenAt = option.DataSeenAt
        };
    }

    private static ValueEstimate ValueOf(InvestmentOption option, Payback payback) => new()
    {
        CoinsPerHour = option.DeltaCoinsPerHour,
        RateBasis = "active_hour",
        ActiveMinutes = option.HoursToAcquire * 60,
        UpfrontCost = NothingToBuy(option) ? 0 : option.Cost,
        ResaleValue = option.ResaleValue,
        PaybackHours = payback.Hours,
        PaybackHoursFull = payback.HoursFull,
        PaybackDays = payback.CalendarDays,
        Confidence = option.Confidence,
        Basis = option.Basis
    };

    /// <summary>Advice without a purchase (a speed breakpoint): free, unlike an unpriced item whose cost is unknown.</summary>
    private static bool NothingToBuy(InvestmentOption option) => option.Cost == null && option.StatDelta is { Count: > 0 } && option.Items is not { Count: > 0 };

    /// <summary>False when the known purse is below the known cost; null when either is unknown.</summary>
    internal static bool? Affordable(double? cost, long? purse) => cost == null || purse == null ? null : cost <= purse;

    /// <summary>One buy step per distinct item, Bazaar items with a /bz click, the rest with an auction search.</summary>
    private static List<GuideStep> Steps(List<Tasks.RequiredItem> items, IReadOnlySet<string> bazaarTags)
        => items.GroupBy(i => i.ItemTag, StringComparer.Ordinal).Select(g => BuyStep(g.First(), g.Count(), bazaarTags)).ToList();

    private static GuideStep BuyStep(Tasks.RequiredItem item, int count, IReadOnlySet<string> bazaarTags)
    {
        if (item.Source is { } source)
            return new GuideStep { Text = $"Get {item.Name}: {source.Text}", OnClick = source.Click, Status = GuideStepStatus.Todo };
        var onBazaar = bazaarTags.Contains(item.ItemTag);
        var price = item.EstimatedPrice > 0 ? $" (~{PassiveBudget.Coins(item.EstimatedPrice * count)})" : "";
        return new GuideStep
        {
            Text = $"Buy {(count > 1 ? $"{count}× " : "")}{item.Name}{price}",
            OnClick = onBazaar ? $"/bz {item.Name}" : $"/ahs {item.Name}",
            Status = GuideStepStatus.Todo,
            Purchase = new StepPurchase
            {
                Tag = item.ItemTag, Name = item.Name, Amount = count,
                Market = onBazaar ? PurchaseMarkets.Bazaar : PurchaseMarkets.AuctionHouse
            }
        };
    }

    private static string Summary(InvestmentOption option, Payback payback)
    {
        var gain = option.DeltaCoinsPerHour is { } coins
            ? $"+{PassiveBudget.Coins(coins)}/h while doing {option.TaskName}."
            : "Gain unknown.";
        return $"{option.Summary} {gain} {PaybackText(option, payback)}".Trim();
    }

    /// <summary>"Costs ~45M, pays back after 144 h of Mithril Mining (about 21 days at your ~7 h a week)."</summary>
    internal static string PaybackText(InvestmentOption option, Payback payback)
    {
        if (option.Cost == null)
            return NothingToBuy(option) ? "" : "Cost unknown.";
        if (option.Cost <= 0 && option.OpportunityCost == 0)
            return "You already have what it needs.";
        var text = option.Cost == 0 ? "No coin purchase needed" : $"Costs ~{PassiveBudget.Coins(option.Cost.Value)}";
        if (payback.Hours is not { } hours)
            return text + ".";
        if (option.ResaleValue is { } resale && resale > 0 && payback.HoursFull is { } full)
        {
            var net = hours == 0 ? "immediately" : $"after {Hours(hours)}";
            text += $". Full payback takes {Hours(full)} of {option.TaskName}. "
                + $"With estimated resale of ~{PassiveBudget.Coins(resale)}, it pays back {net}";
        }
        else
        {
            text += $", pays back after {Hours(hours)} of {option.TaskName}";
        }
        if (hours > 0 && payback.CalendarDays is { } days && option.ActiveHoursPerWeek is { } perWeek)
            text += $" (about {Days(days)} at your ~{perWeek.ToString("0.#", CultureInfo.InvariantCulture)} h a week)";
        return text + ".";
    }

    internal static string Hours(double hours) => hours < 1
        ? $"{Math.Max(1, Math.Round(hours * 60))} min"
        : $"{hours.ToString(hours < 10 ? "0.#" : "0", CultureInfo.InvariantCulture)} h";

    private static string Days(double days) => days < 1.5 ? "a day" : $"{Math.Round(days).ToString(CultureInfo.InvariantCulture)} days";
}
