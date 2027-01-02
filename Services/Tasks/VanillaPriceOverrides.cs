using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Price override blacklist (user decision 2026-12-08): vanilla blocks whose market price must not value a task.
/// They are not bazaar products, so only a few odd auction listings price them (Cobblestone Mining showed
/// <c>DIAMOND_ORE</c> at 20,000 each, 74% of the task), while nobody pays more than the NPC for them. They are valued
/// at their NPC sell price from SkyItems (<see cref="NpcSellPrices"/>), or at the fallback below while it is missing.
/// <para>
/// Seed (live <c>/api/tasks</c> drop lists 2026-12-08, NPC prices from the Hypixel items resource): every vanilla ore
/// block, since silk touch drops each of them and none is on the bazaar (only Diamond Ore shows up today, the others
/// would be priced the same way the day they do), and <c>STICK</c> (foraging drop priced at 216 off the auction
/// house, NPC 0.25). Keep the list to vanilla items that have no market of their own; a SkyBlock item with a real
/// auction market does not belong here.
/// </para>
/// </summary>
public static class VanillaPriceOverrides
{
    /// <summary>Blacklisted tag and its fallback NPC sell price (Hypixel items resource, 2026-12-08).</summary>
    public static readonly IReadOnlyDictionary<string, double> FallbackNpcPrices = new Dictionary<string, double>
    {
        ["DIAMOND_ORE"] = 10,
        ["EMERALD_ORE"] = 8,
        ["REDSTONE_ORE"] = 6,
        ["QUARTZ_ORE"] = 6,
        ["LAPIS_ORE"] = 5,
        ["IRON_ORE"] = 3,
        ["GOLD_ORE"] = 3,
        ["COAL_ORE"] = 2,
        ["STICK"] = 0.25,
        // decorations with the name of a crop: counts stored before CollectionListener.TagsByName told them apart are crops
        // (BUILDER_CACTUS had a single auction at 110,000). NPC prices: Hypixel items resource, 2027-01-01
        ["BUILDER_CACTUS"] = 10,
        ["BUILDER_BROWN_MUSHROOM"] = 10,
        // vanilla food: worth its NPC price (Hypixel items resource, 2027-01-02), not a single auction
        ["BREAD"] = 3,
    };

    public static bool IsBlacklisted(string? tag) => tag != null && FallbackNpcPrices.ContainsKey(tag);

    /// <summary>Replaces the price of every blacklisted tag with its NPC sell price (the live one when known).</summary>
    public static void Apply(Dictionary<string, double> prices, IReadOnlyDictionary<string, double>? npcSellPrices)
    {
        foreach (var (tag, fallback) in FallbackNpcPrices)
            prices[tag] = NpcPriceOf(tag, fallback, npcSellPrices);
    }

    private static double NpcPriceOf(string tag, double fallback, IReadOnlyDictionary<string, double>? npcSellPrices)
        => npcSellPrices != null && npcSellPrices.TryGetValue(tag, out var price) && price > 0 ? price : fallback;
}
