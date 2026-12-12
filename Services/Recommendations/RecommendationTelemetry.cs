using System.Diagnostics;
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
}
