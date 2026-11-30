using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

public class DeepCavernsTask : IslandTask
{
    protected override string RegionName => "deep caverns";
    protected override string Guide =>
        "Catch-all for the Deep Caverns. Use /warp deep and mine the ore of its reserves with a pickaxe (lapis, redstone, emerald, diamond, gold and obsidian), then sell the ore or its compacted form on the Bazaar.";
    protected override HashSet<string> locationNames =>
    [
        "Deep Caverns",
        "Diamond Reserve",
        "Emerald Reserve",
        "Gold Reserve",
        "Gunpowder Mines",
        "Lapis Quarry",
        "Obsidian Sanctuary",
        "Pigmen's Den",
        "Redstone Quarry",
        "Slimehill"
    ];
}
