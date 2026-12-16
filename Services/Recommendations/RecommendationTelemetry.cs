using System.Collections.Generic;
using System.Diagnostics;
using Coflnet.Sky.PlayerState.Services.Gear;
using Prometheus;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Activity source of the advisor's store spans (preference setup, prepare and read); subscribed in Startup.</summary>
public static class RecommendationTelemetry
{
    public const string SourceName = "Coflnet.Sky.UserState.Recommendations";
    public static readonly ActivitySource Source = new(SourceName);

    internal static readonly Histogram ProviderDuration = Metrics.CreateHistogram(
        "sky_playerstate_advisor_provider_duration_seconds", "Advisor provider evaluations by provider and outcome.",
        new HistogramConfiguration { LabelNames = ["provider", "outcome"], Buckets = Histogram.ExponentialBuckets(0.005, 2, 14) });
    internal static readonly Counter FocusStatus = Metrics.CreateCounter(
        "sky_playerstate_advisor_focus_snapshots_total", "Advisor focus snapshots built by trigger and status.",
        new CounterConfiguration { LabelNames = ["trigger", "status"] });

    internal static readonly Histogram FarmingFortune = Metrics.CreateHistogram(
        "sky_playerstate_advisor_farming_fortune", "Universal Farming Fortune per evaluated farming target.",
        new HistogramConfiguration { Buckets = Histogram.LinearBuckets(0, 100, 21) });
    internal static readonly Histogram CropFortune = Metrics.CreateHistogram(
        "sky_playerstate_advisor_farming_crop_fortune", "Measured crop fortune when available.",
        new HistogramConfiguration { LabelNames = ["crop"], Buckets = Histogram.LinearBuckets(0, 50, 21) });
    internal static readonly Counter FarmingEvaluations = Metrics.CreateCounter(
        "sky_playerstate_advisor_farming_evaluations_total", "Farming targets evaluated by crop reading availability.",
        new CounterConfiguration { LabelNames = ["crop_reading"] });
    internal static readonly Counter FarmingSetups = Metrics.CreateCounter(
        "sky_playerstate_advisor_farming_setups_total", "Farming setup outcomes before ranking and suppression.",
        new CounterConfiguration { LabelNames = ["tier", "outcome"] });
    internal static readonly Histogram FarmingGain = Metrics.CreateHistogram(
        "sky_playerstate_advisor_farming_gain_coins_per_hour", "Known projected farming setup gains in coins per hour.",
        new HistogramConfiguration { Buckets = Histogram.ExponentialBuckets(10_000, 2, 13) });
    internal static readonly Histogram FarmingGainRatio = Metrics.CreateHistogram(
        "sky_playerstate_advisor_farming_gain_ratio", "Known projected gain divided by the current task rate.",
        new HistogramConfiguration { Buckets = [0.01, 0.025, 0.05, 0.1, 0.2, 0.3, 0.5, 0.75, 1, 2, 5] });

    internal static void ObserveFarmingReading(FarmingCrops.Crop crop, IReadOnlyDictionary<string, double> current)
    {
        FarmingFortune.Observe(current["Farming Fortune"]);
        var present = current.TryGetValue(crop.FortuneStat, out var measured);
        FarmingEvaluations.WithLabels(present ? "present" : "missing").Inc();
        if (present)
            CropFortune.WithLabels(crop.Task).Observe(measured);
    }

    internal static void ObserveFarmingSetup(string tier, InvestmentOption? option, double rate)
    {
        var outcome = option == null ? "skipped" : option.DeltaCoinsPerHour == null ? "unknown_gain" : "known_gain";
        FarmingSetups.WithLabels(tier, outcome).Inc();
        if (option?.DeltaCoinsPerHour is not { } gain)
            return;
        FarmingGain.Observe(gain);
        FarmingGainRatio.Observe(gain / rate);
    }
}
