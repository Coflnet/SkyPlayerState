using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

public class SpookyCandyTask : MethodTask
{
    protected override string MethodName => "Spooky Festival Candy Farming";
    protected override string Category => "Combat";
    // The Spider's Den island also covers Arachne's Burrow. Keeper farmers there get the same candy and chest loot.
    protected override HashSet<string> Locations => ["Graveyard", "Wilderness", "Obsidian Sanctuary", "The Barn"];
    protected override string Where => "Graveyard";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Spooky_Festival";
    public override SkyblockEvent RequiredEvent => SkyblockEvents.SpookyCandy;
    protected override string HowTo =>
        "Only during the Spooky Festival, Autumn 29 to 31 (three SkyBlock days). Use /warp hub and go to the Graveyard; the Wilderness and Obsidian Sanctuary work too. "
        + "Every mob you kill has a 10% chance to drop Green Candy, one in ten of those turns into Purple Candy. Spooky Mobs spawn at night and drop more. "
        + "A killed mob can leave a Trick or Treat Chest: open it, three in four are treats with candy, pumpkins and other loot, a trick spawns a Spooky Mob to fight. "
        + "Spooky or Bat Person Armor, a Candy Talisman and the Candied reforge raise the candy chance. Sell the candy and chest loot on the Bazaar.";

    // Candy also drops during ordinary slayers and fishing. Require candy AND chest loot, and yield to other methods.
    protected override HashSet<string> DetectionItems => ["PUMPKIN", "ENCHANTED_PUMPKIN", "ECTOPLASM", "PUMPKIN_GUTS", "PUMPKIN_BOMB"];
    protected override HashSet<string> EvidenceItems => ["GREEN_CANDY", "PURPLE_CANDY"];
    protected override bool Fallback => true;
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items) =>
        items.GetValueOrDefault("GREEN_CANDY") <= 0 && items.GetValueOrDefault("PURPLE_CANDY") <= 0
        || items.Any(kv => kv.Value > 0 && (PseudoItems.IsPurchase(kv.Key) || kv.Key is "SPOOKY_SHARD" or "WOLF_TOOTH" or "REVENANT_FLESH"
            || FishingEvidence.Water.Contains(kv.Key) || SpookyFishingEvidence.Exclusive.Contains(kv.Key)));

    // https://hypixelskyblock.minecraft.wiki/w/Spooky_Festival and https://hypixelskyblock.minecraft.wiki/w/Trick_or_Treat_Chest
    // Medians/h in 11 purchase-, fishing- and Horseman-free festival sessions >=3 min with green candy and chest loot
    // (9 players, Nov 27–29): 524 green, 80 purple, 851 pumpkins and 13 bombs. Rare chest rolls stay unseeded.
    protected override List<MethodDrop> FormulaDrops =>
        [new("GREEN_CANDY", 520), new("PURPLE_CANDY", 80), new("PUMPKIN", 850), new("PUMPKIN_BOMB", 13)];
}
