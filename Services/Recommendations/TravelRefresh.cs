using System.Linq;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Rechecks the travel steps ("Warp to", "Go to", marked with <see cref="GuideStep.Travel"/>) of a focus against the
/// player's location at read time. A plan is built minutes before it is read, so the statuses it holds can be from
/// before the player arrived.
/// </summary>
public static class TravelRefresh
{
    /// <summary>
    /// The item with current travel statuses; the same instance when nothing changed. A changed item is a copy, the
    /// plan's own item (shared with the plan cache) is never modified.
    /// </summary>
    public static Recommendation Refresh(Recommendation item, RecommendationContext ctx)
    {
        if (item?.Steps == null || !item.Steps.Any(s => s.Travel != null))
            return item;
        var steps = item.Steps.Select(s => Recheck(s, ctx)).ToList();
        if (steps.Zip(item.Steps).All(pair => ReferenceEquals(pair.First, pair.Second)))
            return item;
        var copy = item.ShallowCopy();
        copy.Steps = steps;
        copy.OnClick = TravelStep.NextClick(steps, item.OnClick);
        return copy;
    }

    private static GuideStep Recheck(GuideStep step, RecommendationContext ctx)
    {
        if (step.Travel == null)
            return step;
        var status = StatusNow(step, ctx);
        return status == step.Status ? step : step.WithStatus(status);
    }

    private static string StatusNow(GuideStep step, RecommendationContext ctx)
    {
        if (IsThere(step.Travel, ctx))
            return GuideStepStatus.Done;
        if (step.Status != GuideStepStatus.Done)
            return step.Status;
        // status is hashed (every change is a push): a step done stays so while the player is on the same island, so
        // walking over a zone edge does not flip it back and forth
        return TravelStep.IsOnOtherIsland(step.Travel.Island, ctx) ? GuideStepStatus.Todo : GuideStepStatus.Done;
    }

    private static bool IsThere(StepTravel travel, RecommendationContext ctx)
    {
        if (travel.ZoneOnly)
            return TravelCoverage.IsInAnyZone(travel.Zones, ctx);
        return TravelStep.IsThere(new TravelDestination(travel.Island, null, null, travel.Zones), ctx);
    }
}
