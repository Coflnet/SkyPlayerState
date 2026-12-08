using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Island tracker of the Deep Caverns. SkyBlock 0.28 "Mining Remastered" (2026-12-08) rebuilt them into four layers (Lapis
/// Quarry, Redstone Caverns with the Piglin's Den, Slimehill, Diamond Reserve) and moved the entry from Mining V to finishing
/// the Golemforge Chapters (items API: MINING_2_PORTAL requires CHAPTER_TIER golemforge 3). Old zone names that are still
/// reported (Pigmen's Den, Gunpowder Mines, Obsidian Sanctuary) stay listed.
/// </summary>
public class DeepCavernsTask : IslandTask
{
    protected override string RegionName => "deep caverns";
    protected override string Guide =>
        "Catch-all for the Deep Caverns, which open once you finish the Golemforge Chapters (Chapter III). Use /warp deep and "
        + "mine the ore of its layers with a pickaxe (lapis in the Lapis Quarry, redstone in the Redstone Caverns, emerald in "
        + "Slimehill, diamond in the Diamond Reserve), then sell the ore or its compacted form on the Bazaar.";
    protected override HashSet<string> locationNames =>
    [
        "Deep Caverns",
        "Diamond Reserve",
        "Emerald Reserve",
        "Gold Reserve",
        "Gunpowder Mines",
        "Lapis Quarry",
        "Obsidian Sanctuary",
        "Piglin's Den",
        "Pigmen's Den",
        "Redstone Caverns",
        "Redstone Quarry",
        "Slimehill"
    ];
}
