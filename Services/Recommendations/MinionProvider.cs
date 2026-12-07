using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Minions the advisor learned from opened menus. Until one is known it asks the player to open them; collect and
/// setup advice for tracked minions comes with later packages.
/// </summary>
public class MinionProvider : IRecommendationProvider
{
    public const string Kind = "minion_scan";

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Minions", Group = "Minions" },
    ];

    /// <summary>
    /// Decided from the state only (<see cref="Models.ExtractedInfo.MinionsSeenAt"/>): the advisor evaluation must not read
    /// side tables such as placed_minions, that would multiply into a read per evaluation.
    /// </summary>
    public Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        if (ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now) || MinionsKnown(ctx))
            return Task.FromResult<IReadOnlyList<Recommendation>>([]);
        return Task.FromResult<IReadOnlyList<Recommendation>>([Scan()]);
    }

    /// <summary>Known while the last menu is younger than the row TTL; after that the rows are gone and the scan is due again.</summary>
    private static bool MinionsKnown(RecommendationContext ctx)
    {
        if (ctx.ProfileId == Guid.Empty || ctx.Info?.MinionsSeenAt?.TryGetValue(ctx.ProfileId, out var seenAt) != true)
            return false;
        return seenAt > ctx.Now - CassandraPlacedMinionStore.Ttl;
    }

    private static Recommendation Scan() => new()
    {
        Kind = Kind, Id = $"{Kind}:scan", Type = RecommendationTypes.Scan, Title = "Open your minions", OnClick = TravelStep.PrivateIsland.WarpCommand,
        Summary = "The advisor learns your minions when you open each one, so it can later tell you when they are full.",
        DataState = DataStates.Missing,
        Steps = [new GuideStep { Text = "Open each of your minions once", Status = GuideStepStatus.Todo }]
    };
}
