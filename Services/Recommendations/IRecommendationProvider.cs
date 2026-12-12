using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// One source of advice. Registered in <see cref="RecommendationProviderRegistry.ProviderTypes"/>; the engine knows
/// nothing about what a provider looks at.
/// </summary>
public interface IRecommendationProvider
{
    /// <summary>The kinds this provider emits; a kind belongs to exactly one provider.</summary>
    IReadOnlyList<RecommendationKindInfo> Kinds { get; }

    /// <summary>
    /// Recommendations for the player in <paramref name="ctx"/>. Missing or stale input yields a
    /// <see cref="RecommendationTypes.Scan"/> recommendation instead of a guess. Must cope with
    /// <see cref="RecommendationContext.Task"/> returning null (the focus scope builds no task parameters).
    /// </summary>
    Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct);
}
