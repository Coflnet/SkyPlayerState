using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

public class DwarvenMinesTask : IslandTask
{
    protected override string RegionName => "dwarven mines";
    protected override HashSet<string> locationNames =>
    [
        "Aristocrat's Passage",
        "Barracks of Heroes",
        "CC Inc.",
        "Cliffside Veins",
        "Commission's Office",
        "Dwarven Tavern",
        "Dwarven Village",
        "Far Reserve",
        "First-Class Lounge",
        "Forge",
        "Forge Basin",
        "Gates to the Mines",
        "Grand Library",
        "Great Ice Wall",
        "Hanging Court",
        "Lava Springs",
        "Miner's Guild",
        "Palace Bridge",
        "Puzzler's Hideout",
        "Rampart's Quarry",
        "Royal Mines",
        "Royal Palace",
        "Royal Quarters",
        "The Great Forge",
        "The Lift",
        "The Mist",
        "Upper Mines"
    ];
}

public class DwarvenMinesMiningTask : IslandTask
{
    protected override string RegionName => "dwarven mines mining";
    protected override string Guide =>
        "Catch-all for mining in the Dwarven Mines (Cliffside Veins, Royal Mines, Rampart's Quarry, Upper Mines and The Mist). Use /warp mines (needs the Heart of the Mountain, unlocked by Deep Caverns Chapter IV), mine Mithril and Titanium with a drill or pickaxe and sell them on the Bazaar. Mithril Mining and the other specific methods track the same time more precisely.";
    protected override HashSet<string> locationNames =>
    [
        "Cliffside Veins",
        "Far Reserve",
        "Rampart's Quarry",
        "Royal Mines",
        "The Mist",
        "Upper Mines"
    ];
}
