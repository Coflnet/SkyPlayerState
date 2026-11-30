using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

public class DefendJerrysWorkshopTask : MethodTask
{
    private static readonly HashSet<string> Gifts = ["WHITE_GIFT", "GREEN_GIFT", "RED_GIFT"];
    // Rewards inside gifts, distinct from the battle's unopened gifts and rocks.
    // https://hypixelskyblock.minecraft.wiki/w/Gifts
    private static readonly HashSet<string> OpenedGiftLoot =
    [
        "RUNE_ICE", "BATTLE_DISC", "WINTER_DISC", "SNOW_GENERATOR_1", "NEW_BOTTLE_OF_JYRRE",
        "GOLD_GIFT", "GIFT_THE_FISH", "BIG_XTREE", "PRESENTS", "SNOW_SUIT_HELMET", "SNOW_SUIT_CHESTPLATE",
        "SNOW_SUIT_LEGGINGS", "SNOW_SUIT_BOOTS"
    ];

    public override SkyblockEvent RequiredEvent => SkyblockEvents.SeasonOfJerry;
    protected override string MethodName => "Defend Jerry's Workshop";
    protected override string Category => "Event";
    protected override TaskType TaskType => TaskType.Limited;
    protected override HashSet<string> Locations => ["Jerry's Workshop", "Mount Jerry"];
    protected override string Where => "Mount Jerry";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Defend_Jerry%27s_Workshop";
    protected override HashSet<string> DetectionItems => ["VOLCANIC_ROCK"];
    protected override HashSet<string> EvidenceItems => Gifts;
    // A reward claim has rocks and gifts. Bulk rocks alone appeared outside the battle,
    // and fishers or miners who visit a gift pile mid-session keep their prior activity.
    protected override bool IsForeignPeriod(IReadOnlyDictionary<string, int> items)
        => items.GetValueOrDefault("VOLCANIC_ROCK") > 25
            || !Gifts.Any(tag => items.GetValueOrDefault(tag) > 0)
            || WinterFishingTask.WinterLoot.Any(tag => items.GetValueOrDefault(tag) > 0)
            || FishingEvidence.Water.Any(tag => items.GetValueOrDefault(tag) > 0)
            || GlacialCaveTask.TreasureLoot.Any(tag => items.GetValueOrDefault(tag) > 0)
            || items.Any(e => e.Value > 0 && (PseudoItems.IsPurchase(e.Key) || IsOpenedGiftLoot(e.Key)));

    // An already identified defense session can absorb a later opening fragment. Only its
    // unopened gifts and Volcanic Rocks are battle rewards.
    internal override bool OwnsGain(string tag) => DeclaresDrop(tag);

    private static bool IsOpenedGiftLoot(string tag)
        => OpenedGiftLoot.Contains(tag)
            || tag.StartsWith("POTION_", StringComparison.Ordinal) && tag.EndsWith("_xp_boost", StringComparison.Ordinal);
    protected override string HowTo =>
        "Only during the Defend Jerry's Workshop battle, one hour once a SkyBlock year from Late Winter 24. "
        + "Use /warp jerry and get Frosty the Snow Cannon from Frosty at the entrance (free the first time, 1,000 coins after). "
        + "Five waves of Magma Cubes come down Mount Jerry and attack the five gift piles in the village. Shoot snowballs at them with the cannon, only its snowballs hurt them; a Snow Suit gives unlimited ammo. "
        + "Pick up the power-ups around the village. After each wave walk to every surviving pile (green beams) for White, Green and Red Gifts and a Volcanic Rock, you only get gifts if you did enough damage. "
        + "Sell the gifts and rocks on the Bazaar.";
    protected override string ActionUnit => "waves";
    // Five waves in one scheduled hour: https://hypixelskyblock.minecraft.wiki/w/Season_of_Jerry
    protected override double ActionsPerHour => 5;
    // A gift-pile visit only records the claim. Count at least one wave of the five-wave hour.
    protected override TimeSpan MinimumPeriodDuration => TimeSpan.FromMinutes(12);
    // One rock per surviving pile, up to 5 per wave: https://hypixel.net/threads/6135988/
    // Gift types and wave claims: https://hypixelskyblock.minecraft.wiki/w/Defend_Jerry%27s_Workshop#Rewards
    // Rounded from the median 14 rocks and 157 white, 161 green and 100 red gifts among the 16 players
    // with at least 10 rocks in clean reward periods on 2026-11-29; actual gifts depend on gear and placement.
    protected override List<MethodDrop> FormulaDrops =>
        [new("VOLCANIC_ROCK", 15), new("WHITE_GIFT", 160), new("GREEN_GIFT", 160), new("RED_GIFT", 95)];
}
