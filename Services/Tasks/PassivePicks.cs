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

    private static readonly string[] NotBazaar = ["craft", "npc", "bits", "copper", "mote"];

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
    /// <summary>Items the market sells per day; bounds how many units are worth crafting at once.</summary>
    public double VolumePerDay { get; set; }
    public List<MaterialNeed> Ingredients { get; set; } = [];
}

/// <summary>The Kat upgrade the task is based on: what to buy, where, and the materials Kat takes.</summary>
public class KatPick
{
    public string ItemTag { get; set; }
    public string Rarity { get; set; }
    /// <summary>The auction the estimate was priced from (uuid, may be dashed).</summary>
    public string OriginAuction { get; set; }
    public List<MaterialNeed> Materials { get; set; } = [];
}
