using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

public class GoldMineTask : IslandTask
{
    protected override string RegionName => "gold mine";
    protected override string Guide =>
        "Catch-all for the Gold Mine. Use /warp gold and mine the iron and gold ore with a pickaxe, then sell the ore, or its compacted form, on the Bazaar. It is a starter mine, bigger earners open at the Dwarven Mines.";
    protected override HashSet<string> locationNames =>
    [
        "Gold Mine"
    ];
}
