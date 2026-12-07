using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Reminds the player of unused minion slots, read from the "Minions: placed/max" tab widget. State only: a reading of the
/// current profile that is at most <see cref="MaxReadingAge"/> old, no store read.
/// </summary>
public class MinionPlaceProvider : IRecommendationProvider
{
    public const string Kind = "minion_place";
    public const string FreeSlotsId = Kind + ":free_slots";
    public static readonly TimeSpan MaxReadingAge = TimeSpan.FromDays(7);
    /// <summary>The command listing the most profitable minions to place.</summary>
    public const string MinionCommand = "/cofl minion";

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Minion slots", Group = "Minions" },
    ];

    public Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<Recommendation>>(Build(ctx));

    private IReadOnlyList<Recommendation> Build(RecommendationContext ctx)
    {
        if (ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now) || ctx.ProfileId == Guid.Empty)
            return [];
        if (ctx.Info?.MinionCounts?.TryGetValue(ctx.ProfileId, out var reading) != true || ctx.Now - reading.SeenAt > MaxReadingAge)
            return [];
        var free = reading.Max - reading.Placed;
        return free < 1 ? [] : [FreeSlots(free, reading.Max)];
    }

    private static Recommendation FreeSlots(int free, int max) => new()
    {
        Kind = Kind, Id = FreeSlotsId, Type = RecommendationTypes.Housekeeping,
        Title = free == 1 ? "1 free minion slot" : $"{free} free minion slots",
        Summary = $"{max - free} of {max} minion slots are in use.",
        OnClick = MinionCommand, DataState = DataStates.Fresh,
        Steps = [new GuideStep { Text = "Place a minion on your island", Status = GuideStepStatus.Todo }]
    };
}
