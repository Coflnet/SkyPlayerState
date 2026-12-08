using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Island tracker of the Golemforge, the first mining island since SkyBlock 0.28 "Mining Remastered" (2026-12-08). It
/// replaced the Gold Mine (was GoldMineTask, registry name "GoldMine"): the Gold Mine is now one of its zones, next to the
/// Copper Mine, Iron Mine and Golemheart Mine (see <see cref="SkyblockZones"/>). Mining I opens it (skills API: "+Access to
/// Golemforge"), the Iron and Gold Mine unlock with Golemforge Chapters I and II (wiki Golemforge, 2026-12-08).
/// </summary>
public class GolemforgeTask : IslandTask
{
    protected override string RegionName => "golemforge";
    protected override string Guide =>
        "Catch-all for the Golemforge (Mining I). Use /warp golem and mine copper in the Copper Mine, iron in the Iron Mine and "
        + "gold in the Gold Mine (the Golemforge Chapters I and II unlock those two), or extract Golemheart Chambers in the "
        + "Golemheart Mine, then sell the ingots, or their compacted form, on the Bazaar. Finishing Chapter III opens the "
        + "Deep Caverns.";
    // the island key matches every zone of the island
    protected override HashSet<string> locationNames =>
    [
        "Golemforge"
    ];
}
