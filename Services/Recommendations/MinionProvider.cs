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
public class MinionProvider(IPlacedMinionCache cache) : IRecommendationProvider
{
    public const string Kind = "minion_scan";

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Minions", Group = "Minions" },
    ];

    /// <summary>
    /// Decided from the state only (<see cref="Models.ExtractedInfo.MinionsSeenAt"/>): the advisor evaluation must not read
    /// side tables such as placed_minions, that would multiply into a read per evaluation. The one exception is an open scan
    /// pass (a few minutes), which lists the minions still to open from <see cref="IPlacedMinionCache"/> (cached per profile).
    /// </summary>
    public async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        if (ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now))
            return [];
        var active = MinionScans.Active(ctx.Info, ctx.ProfileId, ctx.Now);
        if (active == null)
            return MinionsKnown(ctx) ? [] : [Scan(null)];
        if (active.Refresh)
            return [];
        var scan = Scan(active);
        scan.Positions = await MinionScanPositions.StillToOpen(cache, ctx);
        return [scan];
    }

    /// <summary>
    /// The scan step with its progress. Title, summary and text stay free of the count: the count lives in
    /// <see cref="GuideStep.Done"/> and <see cref="GuideStep.Total"/> (which the focus hash covers), the display shows it.
    /// </summary>
    internal static GuideStep ProgressStep(string text, ActiveMinionScan? scan) => new()
    {
        Text = text, Status = scan is { Opened: > 0 } ? GuideStepStatus.Doing : GuideStepStatus.Todo,
        Done = scan?.Opened, Total = scan?.Total
    };

    /// <summary>Known while the last menu is younger than the row TTL; after that the rows are gone and the scan is due again.</summary>
    private static bool MinionsKnown(RecommendationContext ctx)
    {
        if (ctx.ProfileId == Guid.Empty || ctx.Info?.MinionsSeenAt?.TryGetValue(ctx.ProfileId, out var seenAt) != true)
            return false;
        return seenAt > ctx.Now - CassandraPlacedMinionStore.Ttl;
    }

    private static Recommendation Scan(ActiveMinionScan? scan) => new()
    {
        Kind = Kind, Id = $"{Kind}:scan", Type = RecommendationTypes.Scan, Title = "Open your minions", OnClick = TravelStep.PrivateIsland.WarpCommand,
        Summary = "The advisor learns your minions when you open each one, so it can later tell you when they are full.",
        DataState = DataStates.Missing,
        Steps = [ProgressStep("Open each of your minions once", scan)]
    };
}
