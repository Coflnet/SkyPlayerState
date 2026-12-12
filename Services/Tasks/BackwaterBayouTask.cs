using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

public class BackwaterBayouTask : IslandTask
{
    protected override string RegionName => "backwater bayou";
    protected override string Guide =>
        "Catch-all for Backwater Bayou. Use /warp bayou (needs Fishing 5) and fish in the swamp water with a water rod; Bayou Fishing and Bayou Hotspot Fishing have the full methods. Sell the catches on the Bazaar.";
    protected override HashSet<string> locationNames =>
    [
        "Backwater Bayou"
    ];
}
