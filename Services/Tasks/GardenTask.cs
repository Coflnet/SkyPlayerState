using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

public class GardenTask : IslandTask
{
    protected override string RegionName => "the garden";
    protected override string Guide =>
        "Catch-all for the Garden (needs SkyBlock level 5). Use /warp garden, farm crops on your plots, vacuum pests, deliver items to visitors or run the Composter, and sell the output on the Bazaar.";
    // SkyblockZones.Canonical collapses every renamed plot ("Plot - 8", "Plot - Left Farm 2", ...) to the single
    // "Plot" zone and the pest count suffix to "The Garden", so those are the only two zones that ever occur.
    protected override HashSet<string> locationNames => ["The Garden", "Plot"];
}
