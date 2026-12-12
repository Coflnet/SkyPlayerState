using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The shard hunting tools as required items, with their in-game names and where to get them. Item tags are verified
/// against NotEnoughUpdates-REPO; the tier order lives in <see cref="GearOwnership.TierLadders"/>, so a better lasso,
/// net, Huntrap or black hole counts as owned.
/// </summary>
internal static class HuntingGear
{
    private const string ReasonCatch = "Catch the critter";

    /// <summary>The cheapest lasso; the later tiers are upgrades of it.</summary>
    public static RequiredItem Lasso(string reason = ReasonCatch) => new()
    {
        ItemTag = "ABYSMAL_LASSO",
        Name = "Abysmal Lasso",
        Reason = reason + "; a better lasso works too",
        Source = new ItemSource { Text = "Craft it from Vinesap or buy it from Auryon" }
    };

    public static RequiredItem BasicNet(string reason = ReasonCatch) => new()
    {
        ItemTag = "BASIC_FISHING_NET",
        Name = "Basic Fishing Net",
        Reason = reason + "; a better net works too",
        Source = new ItemSource { Text = "Craft it from Sea Lumies" }
    };

    public static RequiredItem MediumNet(string reason = ReasonCatch) => new()
    {
        ItemTag = "MEDIUM_FISHING_NET",
        Name = "Medium Fishing Net",
        Reason = reason + "; a better net works too",
        Source = new ItemSource { Text = "Craft it from a Basic Fishing Net, Enchanted Sea Lumies, Flexbone and Sturdy Bone" }
    };

    /// <summary>A Huntrap is placed on the ground, so a player who set one up no longer carries it.</summary>
    public static RequiredItem SmallHuntrap(string reason = "Catch shards while you are away") => new()
    {
        ItemTag = "RETIA_BASICA",
        Name = "Small Huntrap",
        Reason = reason + "; a better Huntrap works too",
        Placeable = true,
        Source = new ItemSource { Text = "Craft it from Tender Wood and Enchanted Fig Logs" }
    };

    public static RequiredItem SmallBlackHole(string reason = "Capture the weakened mob") => new()
    {
        ItemTag = "SMALL_POCKET_BLACK_HOLE",
        Name = "Small Pocket Black Hole",
        Reason = reason
    };

    public static RequiredItem Huntaxe(string reason = "Huntaxe to weaken the mob") => new()
    {
        ItemTag = "VENATOR_GENESIS",
        Name = "Worn Huntaxe - Genesis",
        Reason = reason
    };

    public static RequiredItem SkyMartVacuum(string reason) => new()
    {
        ItemTag = "SKYMART_VACUUM",
        Name = "SkyMart Vacuum",
        Reason = reason,
        Source = new ItemSource
        {
            Text = "Claim the free quest vacuum from Pesthunter Phillip at Garden level V, or buy one at SkyMart for 5,000 coins",
            Click = "/warp garden",
            ShopPrice = 5_000
        }
    };

    public static List<RequiredItem> LassoOnly() => [Lasso()];
}
