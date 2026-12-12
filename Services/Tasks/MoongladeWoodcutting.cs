using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Tree-heavy Moonglade periods belong to Fig/Mangrove Foraging, not to the shard hunts that happen next to the trees
/// (Dreadwing, Invisibug, Mudworm, Birries, Coralot). Live 2026-12: tree loot was 66/39/31/24/12% of those tasks' value.
/// Used as <c>BulkYield</c>: a period over a threshold is never attributed to the hunt.
/// Thresholds are about half of the Fig/Mangrove Foraging medians (704 Tender Wood/h, ~490 Vinesap/h) so that a hunter
/// who fells a few trees keeps the hunt. Figstone (~6/h) and Mangcore (~10/h) are not in the rule: their thresholds
/// of 4 and 5 per hour are crossed by a single item of a 10 minute period (the rule rates short periods as 10 minutes),
/// so one lucky drop turned a hunt into foraging, and Mangrove Foraging does not detect Mangcore, so the period
/// ended up unclassified. The logs, Tender Wood and Vinesap carry the volume signal on their own.
/// </summary>
internal static class MoongladeWoodcutting
{
    public static readonly BulkItemRule Rule = new(new Dictionary<string, int>
    {
        ["FIG_LOG"] = 9600, ["ENCHANTED_FIG_LOG"] = 60,
        ["MANGROVE_LOG"] = 9600, ["ENCHANTED_MANGROVE_LOG"] = 60,
        ["TENDER_WOOD"] = 350, ["VINESAP"] = 250
    });
}
