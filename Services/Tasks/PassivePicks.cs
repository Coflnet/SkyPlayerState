using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>One ingredient or material and how many of it one craft or upgrade needs.</summary>
public class MaterialNeed
{
    public string ItemId { get; set; }
    public int Count { get; set; }
    /// <summary>Source of the ingredient as SkyCrafts reports it ("craft", "npc", "bits", "copper", "mote", or null/other for the Bazaar).</summary>
    public string Type { get; set; }
    /// <summary>In-game name from the item names api; null when unknown (callers fall back to the readable tag).</summary>
    public string Name { get; set; }
    /// <summary>Coins the <see cref="Count"/> items cost at current prices; 0 when unknown.</summary>
    public double Cost { get; set; }
    /// <summary>Coins one item costs; 0 when unknown.</summary>
    public double UnitCost => Count > 0 ? Cost / Count : 0;

    private static readonly string[] NotBazaar = ["craft", "npc", "bits", "copper", "mote"];
    private static readonly string[] NotCoins = ["bits", "copper", "mote"];

    /// <summary>The ingredient is paid for with coins (Bazaar, crafted or NPC, or coins themselves); not bits, copper or motes.</summary>
    public bool CostsCoins() => !string.IsNullOrEmpty(ItemId) && !NotCoins.Contains(Type?.ToLowerInvariant());

    /// <summary>The ingredient is the purse itself, never an inventory item.</summary>
    public bool IsCoins() => ItemId?.StartsWith("SKYBLOCK_COIN", System.StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// True when the player buys it on the Bazaar and it shows up in the inventory: not coins (the purse is no item)
    /// and not crafted, bought from an NPC or paid for with another currency.
    /// </summary>
    public bool IsBazaarItem()
        => !string.IsNullOrEmpty(ItemId)
            && !ItemId.StartsWith("SKYBLOCK_COIN", System.StringComparison.OrdinalIgnoreCase)
            && !NotBazaar.Contains(Type?.ToLowerInvariant());
}

/// <summary>
/// One item the Forge task suggests, machine readable (the text of the result only carries the best one).
/// The task lists several, best profit per hour first, so a provider can fill more slots than one item may absorb.
/// </summary>
public class ForgePick
{
    public string ItemId { get; set; }
    public string ItemName { get; set; }
    /// <summary>Seconds one craft takes (quick forge applied).</summary>
    public int DurationSeconds { get; set; }
    public double ProfitPerHour { get; set; }
    /// <summary>The Heart of the Mountain tier the recipe needs, 0 when none.</summary>
    public int RequiredHotMLevel { get; set; }
    /// <summary>
    /// Coins one craft earns before sell fees, as SkyCrafts counts it (rate times its duration of base seconds plus the
    /// 100 s overhead, at least 300 s), from the duration before quick forge shortened it. Null when unknown or when the
    /// rate was replaced by the daily volume fallback.
    /// </summary>
    public double? ProfitPerCraft { get; set; }
    /// <summary>Items the market sells per day; bounds how many units are worth crafting at once.</summary>
    public double VolumePerDay { get; set; }
    /// <summary>Coins one craft costs (all ingredients); 0 when unknown.</summary>
    public double CraftCost { get; set; }
    /// <summary>Coins the output sells for; 0 when unknown.</summary>
    public double SellPrice { get; set; }
    /// <summary>Longer-term median sell price of the output; 0 when unknown.</summary>
    public double MedianPrice { get; set; }
    /// <summary>"bazaar" or "auction", where the output is sold.</summary>
    public string SellsOn { get; set; }
    public List<MaterialNeed> Ingredients { get; set; } = [];
}

/// <summary>The Kat upgrade the task is based on: what to buy, where, and the materials Kat takes.</summary>
public class KatPick
{
    public string ItemTag { get; set; }
    public string Rarity { get; set; }
    /// <summary>The auction the estimate was priced from (uuid, may be dashed).</summary>
    public string OriginAuction { get; set; }
    /// <summary>Coins the pet costs on the auction house (the origin auction's price).</summary>
    public double PurchaseCost { get; set; }
    /// <summary>Coins all materials cost at current prices; each material's own share is in <see cref="Materials"/>.</summary>
    public double MaterialCost { get; set; }
    /// <summary>Coins Kat charges for the upgrade.</summary>
    public double UpgradeCost { get; set; }
    /// <summary>Profit of one upgrade on the value basis of the task (SkyCrafts' profit capped by the median price, times 0.97 for fee and risk).</summary>
    public double Profit { get; set; }
    /// <summary>Hours the upgrade takes (Kat's Favorite applied).</summary>
    public double Hours { get; set; }
    public List<MaterialNeed> Materials { get; set; } = [];
}
