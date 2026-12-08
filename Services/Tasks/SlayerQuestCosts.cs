using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Coins Maddox charges to start a slayer quest, per slayer (the keys of <see cref="SlayerRequirements"/>) and tier.
/// Source: the boss pages of https://hypixelskyblock.minecraft.wiki/w/Slayer (2026-12-08): Revenant Horror, Tarantula
/// Broodfather, Sven Packmaster, Voidgloom Seraph and Inferno Demonlord. Sven Tier V is listed on the wiki with the Alpha
/// network's values (100,000), like the other Tier V bosses. The Vampire slayer costs Motes, not coins, so it has none.
/// Not modelled: Slayer Level VII's "Cheaper Slayer Quests" (-4%) and other personal discounts.
/// </summary>
public static class SlayerQuestCosts
{
    /// <summary>Aatrox's perk "Starting Slayer quests is half price" (https://hypixelskyblock.minecraft.wiki/w/Aatrox).</summary>
    public const string HalfPricePerk = "SLASHED Pricing";

    private static readonly long[] Standard = [2_000, 7_500, 20_000, 50_000, 100_000];
    private static readonly long[] Blaze = [10_000, 25_000, 60_000, 150_000];

    private static readonly Dictionary<string, long[]> ByTier = new()
    {
        ["zombie"] = Standard,
        ["spider"] = Standard,
        ["wolf"] = Standard,
        ["enderman"] = Standard[..4],
        ["blaze"] = Blaze,
    };

    /// <summary>
    /// Coins a quest of <paramref name="slayer"/> at <paramref name="tier"/> costs under <paramref name="mayor"/> (null when the
    /// mayor is unknown: full price), null when the quest has no coin price (unknown slayer or tier, Vampire).
    /// </summary>
    public static long? Of(string? slayer, int tier, MayorSnapshot? mayor)
    {
        if (slayer == null || !ByTier.TryGetValue(slayer, out var prices) || tier < 1 || tier > prices.Length)
            return null;
        var price = prices[tier - 1];
        return IsHalfPrice(mayor) ? price / 2 : price;
    }

    /// <summary>True while the mayor or the minister grants <see cref="HalfPricePerk"/>.</summary>
    public static bool IsHalfPrice(MayorSnapshot? mayor) => mayor?.HasPerk(HalfPricePerk) ?? false;
}
