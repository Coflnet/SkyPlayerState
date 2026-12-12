using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

public class KeyGuardianTask : MethodTask
{
    private const int KillsPerHour = 30;
    private const int FlawedAmethystPerKill = 32;

    protected override string MethodName => "Key Guardian";
    protected override string Category => "Mob Farming";
    protected override string ActionUnit => "kills";
    protected override double ActionsPerHour => KillsPerHour;
    protected override HashSet<string> Locations => ["Jungle"];
    protected override HashSet<string> DetectionItems => ["JUNGLE_KEY"];

    // Odawa also sells Jungle Keys. Pair keys with their guaranteed gems and allow for some gains
    // ending in adjacent periods. The Nov 27–29 data includes a clean 6-key, 192-Flawed session
    // previously labeled Thyst Mining. Large amounts of loose gems, sludge, or stone per key indicate mining.
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items)
    {
        var keys = (long)items.GetValueOrDefault("JUNGLE_KEY");
        var flawed = items.GetValueOrDefault("FLAWED_AMETHYST_GEM");
        return items.GetValueOrDefault(PseudoItems.BAZAAR_PURCHASE) > 0 || items.GetValueOrDefault(PseudoItems.AUCTION_PURCHASE) > 0
            || flawed < keys * (FlawedAmethystPerKill / 2) || flawed > keys * (FlawedAmethystPerKill * 2)
            || items.GetValueOrDefault("ROUGH_AMETHYST_GEM") > keys * 80
            || items.GetValueOrDefault("SLUDGE_JUICE") > keys * 5
            || items.GetValueOrDefault("HARD_STONE") > keys * 50
            || items.GetValueOrDefault("ENCHANTED_HARD_STONE") > 1;
    }

    // One key and 32 Flawed Amethyst per kill. Single tower with a 90–120s respawn; budget two minutes per kill.
    // https://hypixelskyblock.minecraft.wiki/w/Key_Guardian#Drops
    protected override List<MethodDrop> FormulaDrops =>
        [new("JUNGLE_KEY", KillsPerHour), new("FLAWED_AMETHYST_GEM", KillsPerHour * FlawedAmethystPerKill)];

    protected override string Where => "Jungle";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Key_Guardian";
    protected override string HowTo =>
        "Use /warp crystals (the Crystal Hollows need Mining 12 and Heart of the Mountain 4) and go to the Jungle. The Key Guardian lives in one of the two granite towers there. "
        + "It spawns again 90 to 120 seconds after a kill, but only while a player keeps moving inside the tower, so keep walking in it. "
        + "Kill it for a Jungle Key and 32 Flawed Amethyst Gemstones. Sell both on the Bazaar.";
}
