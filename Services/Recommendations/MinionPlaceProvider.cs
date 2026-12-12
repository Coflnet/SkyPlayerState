using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Api.Client.Model;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Reminds the player of unused minion slots read from the "Minions: placed/max" tab widget and shows a pick when a recent market ranking is available.
/// </summary>
public class MinionPlaceProvider(IMinionPlacementRanking ranking) : IRecommendationProvider
{
    public const string Kind = "minion_place";
    public const string FreeSlotsId = Kind + ":free_slots";
    public static readonly TimeSpan MaxReadingAge = TimeSpan.FromDays(7);
    /// <summary>The command listing the most profitable minions to place.</summary>
    public const string MinionCommand = "/cofl minion";
    private const string PlaceMinion = "Place a minion on your island";

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Minion slots", Group = "Minions" },
    ];

    public async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        var reading = AvailableSlots(ctx);
        if (reading == null || ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now))
            return [];
        var limit = PlacementBudget(ctx);
        var rankingResult = limit <= 0 || ctx.PreferencesDegraded || ctx.Preferences.ItemSuppression(Kind, FreeSlotsId, ctx.Now) != null
            ? default : await ranking.Best(limit, ctx.Now);
        return [FreeSlots(reading.Max - reading.Placed, reading.Max, rankingResult.Pick, rankingResult.Pending)];
    }

    // A scoreboard can arrive just before the join. Do not replace a potentially
    // smaller balance with the assumed budget until a current reading confirms it.
    private static long PlacementBudget(RecommendationContext ctx)
        => ctx.Purse == null && ctx.State?.DataReceivedAt?.ContainsKey(ReceivedAtGuard.Purse) == true
            ? 0 : PassiveBudget.Limit(ctx);

    private static Models.MinionCountReading? AvailableSlots(RecommendationContext ctx)
    {
        var reading = ctx.Info?.MinionCounts?.GetValueOrDefault(ctx.ProfileId);
        return ctx.ProfileId != Guid.Empty && reading != null && reading.Placed < reading.Max
            && ctx.Now - reading.SeenAt <= MaxReadingAge && !ctx.IsStale(reading.SeenAt) ? reading : null;
    }

    internal static Recommendation? Recheck(Recommendation item, RecommendationContext ctx)
    {
        if (item.Id != FreeSlotsId)
            return item;
        var reading = AvailableSlots(ctx);
        if (reading == null)
            return null;
        // A persisted focus lacks the pick metadata. Keep only the current slot reminder in that case.
        if (item.IsSlim || item.MinionSetup is { } pick && pick.Placed == reading.Placed
            && pick.Max == reading.Max && pick.Cost <= PlacementBudget(ctx))
            return item;
        return FreeSlots(reading.Max - reading.Placed, reading.Max, null);
    }

    private static string SlotsInUse(int placed, int max) => $"{placed} of {max} minion slots are in use.";

    private static Recommendation FreeSlots(int free, int max, MinionRanking? pick, bool pending = false)
    {
        var summary = SlotsInUse(max - free, max);
        var step = PlaceMinion;
        if (pick != null)
        {
            var name = $"{pick.Name} tier {pick.Tier}";
            var cost = $"{PassiveBudget.Coins(pick.SetupCost)} coins to craft";
            if (pick.UnpricedIngredients?.Count != 0)
                cost = $"at least {cost} (some ingredients are unpriced)";
            summary += $" {name} earns an estimated {PassiveBudget.Coins(pick.CoinsPerDay / 24)} coins/h for {cost}. Assumes collection every {MinionSetupCache.AwayHours:0} h and sell offer or NPC prices.";
            step = $"Place a {name} on your island";
        }
        return new Recommendation
        {
            Kind = Kind, Id = FreeSlotsId, Type = RecommendationTypes.Housekeeping,
            Title = free == 1 ? "1 free minion slot" : $"{free} free minion slots",
            Summary = summary, OnClick = MinionCommand, DataState = DataStates.Fresh, MinionSetup = (max - free, max, pick?.SetupCost ?? 0, pending),
            Steps = [new GuideStep { Text = step, Status = GuideStepStatus.Todo }]
        };
    }
}
