using System;
using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

public class JerryTask : IslandTask
{
    protected override string RegionName => "jerry";
    protected override string Guide =>
        "Catch-all for Jerry's Workshop, the Winter Island, which is open during Late Winter and all of real-world December. Use /warp jerry, fish at the ponds, mine Frozen Treasure in the Glacial Cave or join Defend Jerry's Workshop, and sell the gifts and loot on the Bazaar.";
    protected override HashSet<string> locationNames =>
    [
        "Jerry's Workshop",
        "Jerry Pond",
        "Sunken Jerry Pond",
        "Reflective Pond",
        "Mount Jerry",
        "Glacial Cave",
        "Hot Springs",
        "Gary's Shack",
        "Terry's Shack"
    ];

    /// <summary>The island opens for all of Late Winter and throughout real-world December, see <see cref="SkyblockEvents.JerrysWorkshop"/>.</summary>
    public override bool IsPossibleAt(DateTime time) => SkyblockEvents.JerrysWorkshop.IsRunningAt(time);
}
