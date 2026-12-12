using System.Diagnostics;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Activity source of the advisor's store spans (preference setup, prepare and read); subscribed in Startup.</summary>
public static class RecommendationTelemetry
{
    public const string SourceName = "Coflnet.Sky.UserState.Recommendations";
    public static readonly ActivitySource Source = new(SourceName);
}
