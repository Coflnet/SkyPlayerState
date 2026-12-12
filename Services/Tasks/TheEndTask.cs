using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

public class TheEndTask : IslandTask
{
    protected override string RegionName => "the end";
    protected override string Guide =>
        "Catch-all for The End. Use /warp end (needs Combat 12), kill Zealots and Endermen, fight the Ender Dragon or mine Ender Nodes, and sell the drops on the Bazaar.";
    protected override HashSet<string> locationNames => ["The End"];
}
