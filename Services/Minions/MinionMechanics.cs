using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>An extra product an upgrade adds next to the minion's own ones, in items per harvest.</summary>
public record ExtraProduct(string Tag, double PerHarvest);

/// <summary>
/// The minion mechanics the fill model rests on, in one place. None of it comes from an API: values marked
/// "to verify" are from the wiki or observation and are shown to the player as estimates (confidence), never as facts.
/// </summary>
public static class MinionMechanics
{
    /// <summary>Items one storage slot holds.</summary>
    public const int StackSize = 64;
    /// <summary>Whether "Time Between Actions" in the minion lore already includes the fuel speed. Confirmed: Redstone IX with an Enchanted Lava Bucket shows 16.8 s = 21 s / 1.25.</summary>
    public static readonly bool LoreIncludesFuelSpeed = true;
    /// <summary>Whether the lore delay includes upgrade speed. Confirmed in game: 10.3 s without a Minion Expander, 10 s with it.</summary>
    public static readonly bool LoreIncludesUpgradeSpeed = true;
    /// <summary>Slots a second product takes before the first product's stack is full: one half slot of slack per additional product. To verify.</summary>
    public const double PartialSlotSlack = 0.5;
    /// <summary>Actions of one harvest: place a block, break it. To verify per minion.</summary>
    public const double DefaultActionsPerHarvest = 2;
    /// <summary>Items per harvest assumed for a minion type minion_data.json does not know. To verify.</summary>
    public const double UnknownTypePerTime = 1;
    /// <summary>Resource multiplier while Derpy is mayor (TURBO MINIONS, not shown in the lore). To verify.</summary>
    public const double DerpyOutputMult = 2;
    /// <summary>Skill exp multiplier while Derpy is mayor. To verify.</summary>
    public const double DerpyXpMult = 1.5;
    /// <summary>
    /// Share of the pet exp a pet of another skill gets from collecting minions. Confirmed in game (2026-12-07): 64 Enchanted Ice
    /// gave a Rock (Mining) +9,408 and a Rat (Combat) +3,136.
    /// </summary>
    public const double NonMatchingPetExpShare = 1.0 / 3;
    /// <summary>
    /// Pet exp of the matching pet per point of the item's MINION_STORAGE skill exp. Calibrated from one measurement, not derived:
    /// 147 pet exp per Enchanted Ice (MINION_STORAGE mining exp 80) gives 1.8375, which presumably includes the player's own skill and
    /// pet exp multipliers, so it is the measuring player's value; other players may differ. Measured without Derpy.
    /// </summary>
    public const double PetExpPerSkillExp = 147.0 / 80;
    /// <summary>Whether collecting minions earns the Derpy exp bonus too (the user reports it does). To verify.</summary>
    public static readonly bool DerpyBoostsMinionXp = true;
    /// <summary>How long before a minion fills the reminder is due.</summary>
    public static readonly TimeSpan ReminderLead = TimeSpan.FromMinutes(15);
    /// <summary>Minions filling within this time are collected in the same trip.</summary>
    public static readonly TimeSpan BatchHorizon = TimeSpan.FromHours(2);
    /// <summary>How long before the Derpy term ends the final collect is due.</summary>
    public static readonly TimeSpan EndLead = TimeSpan.FromMinutes(30);

    private static readonly Dictionary<string, double> ActionsPerHarvestByType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SNOW"] = 1,
    };

    /// <summary>Multipliers of the resources per harvest. Inferno fuels are not modelled (INFERNO_FUEL_BLOCK is a crafting ingredient). To verify.</summary>
    private static readonly Dictionary<string, double> OutputMults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CHEESE_FUEL"] = 2, ["CATALYST"] = 3, ["HYPER_CATALYST"] = 4,
    };

    /// <summary>
    /// Speed boosts in percent of fuels and upgrades. Only used when the lore delay is missing. To verify. Type-agnostic: the fuel table
    /// of SkyApi (<c>MinionSetupData</c>) has the same values plus the +5 % of Everburning Flame in Combat minions.
    /// </summary>
    private static readonly Dictionary<string, double> SpeedBoostsPercent = new(StringComparer.OrdinalIgnoreCase)
    {
        ["COAL"] = 5, ["ENCHANTED_COAL"] = 10, ["ENCHANTED_CHARCOAL"] = 20, ["SOLAR_PANEL"] = 25, ["ENCHANTED_LAVA_BUCKET"] = 25,
        ["MAGMA_BUCKET"] = 30, ["PLASMA_BUCKET"] = 35, ["EVERBURNING_FLAME"] = 35, ["HAMSTER_WHEEL"] = 50, ["FOUL_FLESH"] = 90,
        ["FLYCATCHER_UPGRADE"] = 20, ["MINION_EXPANDER"] = 5,
    };

    private static readonly Dictionary<string, ExtraProduct> ExtraProducts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DIAMOND_SPREADING"] = new("DIAMOND", 0.1),
    };

    /// <summary>
    /// Products the plain Compactor folds into a block, with the items per block (the vanilla storage blocks). Products not listed
    /// (cobblestone, logs, pumpkin, ...) have no block form and are not compacted: an unknown product errs towards no compaction,
    /// which shows the reminder earlier. To verify in game.
    /// </summary>
    private static readonly Dictionary<string, int> BlockForms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["COAL"] = 9, ["IRON_INGOT"] = 9, ["GOLD_INGOT"] = 9, ["DIAMOND"] = 9, ["EMERALD"] = 9, ["REDSTONE"] = 9, ["INK_SACK:4"] = 9,
        ["SLIME_BALL"] = 9, ["MELON"] = 9, ["WHEAT"] = 9,
        ["SNOW_BALL"] = 4, ["CLAY_BALL"] = 4, ["QUARTZ"] = 4, ["GLOWSTONE_DUST"] = 4,
    };
    /// <summary>Items one Super Compactor 3000 step turns into one enchanted item. To verify.</summary>
    public const double SuperCompactorRatio = 160;

    public static double ActionsPerHarvest(string type)
        => ActionsPerHarvestByType.TryGetValue(type, out var actions) ? actions : DefaultActionsPerHarvest;

    public static double OutputMult(string? fuel)
        => fuel != null && OutputMults.TryGetValue(fuel, out var mult) ? mult : 1;

    /// <summary>The speed boost of a fuel or upgrade as a fraction (0.25 for 25 %), 0 when the item boosts nothing.</summary>
    public static double SpeedBoost(string? tag)
        => tag != null && SpeedBoostsPercent.TryGetValue(tag, out var percent) ? percent / 100 : 0;

    public static double SpeedBoostOf(string? fuel, IEnumerable<string> upgrades, bool includeFuel, bool includeUpgrades)
        => (includeFuel ? SpeedBoost(fuel) : 0) + (includeUpgrades ? upgrades.Sum(SpeedBoost) : 0);

    /// <summary>Products the upgrades add on top of the minion's own.</summary>
    public static IEnumerable<ExtraProduct> ExtraProductsOf(IEnumerable<string> upgrades)
        => upgrades.Select(u => ExtraProducts.GetValueOrDefault(u)).OfType<ExtraProduct>();

    /// <summary>
    /// How many items of <paramref name="productTag"/> the upgrades fold into one stored item: 1 without a compactor or when
    /// the product has no compacted form. A null tag (unknown product) never compacts.
    /// </summary>
    public static double CompactRatio(IReadOnlyCollection<string> upgrades, string? productTag)
    {
        if (productTag == null)
            return 1;
        if (upgrades.Contains("SUPER_COMPACTOR_3000") && EnchantedForms.CompactedFormsOf(productTag).Any())
            return SuperCompactorRatio;
        if (!upgrades.Contains("COMPACTOR"))
            return 1;
        return BlockForms.GetValueOrDefault(productTag, 1);
    }

    /// <summary>
    /// Slots that stay filled with raw items a compactor has not folded yet: up to ratio - 1 items (159 for a Super Compactor 3000,
    /// 3 slots). A full minion holds them next to its compacted items, so they are not usable for the compacted output.
    /// Conservative: the minion may still take up to two slots of raw items after this. Zero without a compactor or a compactable product.
    /// </summary>
    public static int CompactorResidueSlots(IReadOnlyCollection<string> upgrades, IEnumerable<string?> productTags)
    {
        var ratio = productTags.Select(t => CompactRatio(upgrades, t)).DefaultIfEmpty(1).Max();
        return ratio <= 1 ? 0 : (int)Math.Ceiling((ratio - 1) / StackSize);
    }
}
