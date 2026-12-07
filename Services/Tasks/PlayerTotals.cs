using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Per player seconds and coin value of an aggregate (<see cref="TaskBucketAggregateRow.PlayerSeconds"/>,
/// <see cref="TaskBucketAggregateRow.PlayerCoins"/>), keyed by player uuid. A folded period adds its weighted seconds and
/// its observed value, the same coin value the aggregate gains from it: its common items at fold prices (observed costs
/// such as chest costs included, after the winsor cap), plus its residual and rare coins, all ramp weighted. So the player
/// values add up to the aggregate's own fold time value of the periods they cover. They exclude the formula costs
/// (<see cref="MethodTask.ScaledFormulaCost"/>, subtracted only when a rate is read; they cancel out of the
/// <see cref="TopPlayersRate"/> offset) and the promoted undeclared coins (kept in their own per player capped pool, see
/// <see cref="UndeclaredPool"/>). Rows written before the maps existed have none: their players simply have no per player data.
/// </summary>
public static class PlayerTotals
{
    /// <summary>Adds one period of <paramref name="player"/> to the maps.</summary>
    public static void Add(Dictionary<string, double> seconds, Dictionary<string, double> coins, string player,
        double wSeconds, double value)
    {
        seconds[player] = seconds.GetValueOrDefault(player) + wSeconds;
        coins[player] = coins.GetValueOrDefault(player) + value;
    }

    /// <summary>Adds every entry of <paramref name="source"/> times <paramref name="weight"/> to <paramref name="target"/>; a null source adds nothing.</summary>
    public static void AddInto(Dictionary<string, double> target, Dictionary<string, double> source, double weight = 1)
    {
        if (source == null)
            return;
        foreach (var (player, value) in source)
            target[player] = target.GetValueOrDefault(player) + value * weight;
    }

    /// <summary>A new map with the entries of both, added up; either may be null (a row from before the maps existed).</summary>
    public static Dictionary<string, double> Sum(Dictionary<string, double> a, Dictionary<string, double> b)
    {
        var result = new Dictionary<string, double>();
        AddInto(result, a);
        AddInto(result, b);
        return result;
    }
}
