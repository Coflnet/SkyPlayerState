using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

public class NetherrackMiningTask : BaseBlockMiningTask
{
    private static readonly BulkItemRule MiningVolume = new(
        new Dictionary<string, int> { ["NETHERRACK"] = 144_000, ["ENCHANTED_NETHERRACK"] = 900 },
        new HashSet<string>(FishingEvidence.Lava) { PseudoItems.BAZAAR_PURCHASE, PseudoItems.AUCTION_PURCHASE });

    protected override string MethodName => "Netherrack Mining";
    protected override HashSet<string> Locations => ["Crimson Isle"];
    protected override HashSet<string> ExcludedZones =>
        [.. SkyblockZones.ZonesOf("Crimson Isle").Where(zone => zone is not ("Crimson Isle" or "Stronghold" or "Crimson Fields"))];
    protected override string Where => "Stronghold";
    protected override HashSet<string> DetectionItems => ["NETHERRACK", "ENCHANTED_NETHERRACK"];
    // Bulk mining should beat the generic Crimson Isle Mobs fallback and yield to specific fishing and combat tasks.
    protected override bool Fallback => true;
    protected override BulkItemRule BulkClaim => MiningVolume;
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items) => true;

    // A conservative baseline below the 15.9k enchanted/h measured over 2.8 replay hours on Nov 27–29.
    // https://skyprogression.dev/guides/netherrack/ documents the route and higher rates with a maxed setup.
    // Each enchanted item uses 160 raw Netherrack: https://hypixelskyblock.minecraft.wiki/w/Netherrack#Usage
    protected override List<MethodDrop> FormulaDrops => [new("ENCHANTED_NETHERRACK", 12_000)];
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Netherrack";
    protected override string HowTo =>
        "Use /warp isle and mine Netherrack around the Stronghold, it is all over the Crimson Isle. Any pickaxe or drill works (Breaking Power 1), "
        + "but not one with Smelting Touch: smelted Nether Bricks do not count as Netherrack. Block Fortune and Mining Spread collect more per block. "
        + "At Netherrack Collection IV compact 160 Netherrack into Enchanted Netherrack and sell it on the Bazaar.";
}
