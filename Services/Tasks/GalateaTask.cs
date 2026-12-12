using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

// Galatea is an archipelago of two separate islands, Moonglade (default, /warp galatea) and
// Torrhus (tab Area: "Torrhus Canyon") - see SkyblockZones.cs for the verified zone split. All
// three trackers below only ever listed Moonglade zones (none of Torrhus's - Critter Safari
// Entrance, Miria's Hut, Torrhus Heights, Torrhus/Spring zones), so despite the generic "galatea"
// RegionName/naming they are already Moonglade-only and need no splitting; Where/Island/Warp/Wiki
// resolve correctly to "Moonglade" (via locationNames.FirstOrDefault() -> SkyblockZones.IslandOf)
// once the zone map itself is correct. No general tracker exists yet for Torrhus specifically.
public class GalateaDivingTask : IslandTask
{
    protected override string RegionName => "galatea";
    protected override string Guide =>
        "Catch-all for the underwater zones of Moonglade on Galatea, like Driptoad Delve, Murkwater Depths and Squid Cave. Use /warp galatea (needs Foraging 12), dive down and net or fish up what lives there, then sell the shards and drops on the Bazaar. The specific Galatea methods track the same time more precisely.";
    // the Agatha/Starlyn contest is filled by this and handed in minutes later
    protected override LateRewardSpec LateReward => GalateaContestRewards.Moonglade;
    protected override HashSet<string> locationNames =>
    [
        "Driptoad Delve",
        "Ancient Ruins",
        "Dive-Ember Pass",
        "Drowned Reliquary",
        "Kelpwoven Tunnels",
        "Murkwater Depths",
        "Murkwater Shallows",
        "Reefguard Pass",
        "Squid Cave"
    ];
}
public class GalateaFishingTask : IslandTask
{
    protected override string RegionName => "galatea";
    protected override string Guide =>
        "Catch-all for fishing at Driptoad Delve on Moonglade (Galatea). Use /warp galatea (needs Foraging 12), fish with a water rod and sell the catches on the Bazaar. Galatea Fishing has the full method.";
    // the Agatha/Starlyn contest is filled by this and handed in minutes later
    protected override LateRewardSpec LateReward => GalateaContestRewards.Moonglade;
    protected override HashSet<string> locationNames =>
    [
        "Driptoad Delve"
    ];
}
public class GalateaTask : IslandTask
{
    protected override string RegionName => "galatea";
    protected override string Guide =>
        "Catch-all for time on Moonglade (Galatea) that no specific method claims: cutting Fig and Mangrove trees, hunting critters and fishing. Use /warp galatea (needs Foraging 12) and sell what you collect on the Bazaar.";
    protected override HashSet<string> locationNames =>
    [
        "Ancient Ruins",
        "Evergreen Plateau",
        "Fusion House",
        "Murkwater Outpost",
        "North Wetlands",
        "North Reaches",
        "Red House",
        "Moonglade Marsh",
        "Murkwater Loch", // down but outside of water
        "Reefguard Pass",
        "Side-Ember Way",
        "South Reaches",
        "South Wetlands",
        "Stride-Ember Fissure",
        "Tangleburg",
        "Tangleburg Bank",
        "Tangleburg's Path",
        "Tomb Floodway",
        "Tranquil Pass",
        "Tranquility Sanctum",
        "Verdant Summit",
        "West Reaches",
        "Wyrmgrove Tomb"
    ];
}
