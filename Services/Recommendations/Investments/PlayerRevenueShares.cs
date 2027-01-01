using System;
using System.Collections.Generic;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tasks.Gear;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// How the player's own revenue of a task splits into what drives it (<see cref="RevenueShares"/>), from the drop list of their
/// <see cref="TaskEstimate"/>: with a personal estimate (<c>Source == "personal"</c>) the list is built from the player's own
/// counts, otherwise from the stat bucket's or global ones, so the shares are per player exactly when the rate is.
/// Positive drops of the rare pool (<see cref="TaskDropRate.RareKind"/>) or of the binding's rare drop tags are rare, its fixed
/// drop tags fixed, other positive drops bulk, and cost rows (consumed items such as bait) a throughput cost.
/// Unitemized coins are not listed in the drops and are assumed to split like the itemized ones. Without drops everything is assumed to scale with the bulk
/// (<see cref="RevenueShares.Unknown"/>).
/// </summary>
public static class PlayerRevenueShares
{
    public static RevenueShares From(TaskEstimate? estimate, IReadOnlyCollection<string>? rareDropTags,
        IReadOnlyCollection<string>? fixedDropTags = null)
    {
        if (estimate?.Drops is not { Count: > 0 } drops)
            return RevenueShares.Unknown;
        var rareTags = new HashSet<string>(rareDropTags ?? [], StringComparer.OrdinalIgnoreCase);
        var fixedTags = new HashSet<string>(fixedDropTags ?? [], StringComparer.OrdinalIgnoreCase);
        double bulk = 0, rare = 0, costs = 0, fixedItems = 0;
        foreach (var drop in drops)
        {
            var value = drop.ContributionPerHour;
            if (!double.IsFinite(value))
                continue;
            if (fixedTags.Contains(drop.ItemTag ?? ""))
                fixedItems += value;
            else if (value < 0)
                costs -= value;
            else if (drop.Kind == TaskDropRate.RareKind || rareTags.Contains(drop.ItemTag ?? ""))
                rare += value;
            else
                bulk += value;
        }
        return RevenueShares.FromComponents(bulk, rare, 0, 0, 0, costs, fixedItems);
    }
}
