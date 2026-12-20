using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.Core;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// The minion mechanics the fill model rests on, in one place. None of it comes from an API: values marked
/// "to verify" are from the wiki or observation and are shown to the player as estimates (confidence), never as facts.
/// </summary>
public static class MinionMechanics
{
    /// <summary>Items one storage slot holds.</summary>
    public const int StackSize = 64;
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

    /// <summary>Default for products whose first enchanted form takes 160 raw items.</summary>
    public const double SuperCompactorRatio = 160;

    public static double OutputMult(string? fuel) => MinionSetupData.Fuel(fuel)?.OutputMultiplier ?? 1;

    public static double SpeedBoost(string? tag, string type = "")
        => MinionSetupData.Fuel(tag)?.SpeedFor(type) ?? MinionSetupData.Upgrade(tag)?.SpeedBoost ?? 0;

    /// <summary>
    /// How many items of <paramref name="productTag"/> the upgrades fold into one stored item: 1 without a compactor or when
    /// the product has no compacted form. A null tag (unknown product) never compacts.
    /// </summary>
    public static double CompactRatio(IReadOnlyCollection<string> upgrades, string? productTag)
    {
        if (productTag == null)
            return 1;
        if ((upgrades.Contains("SUPER_COMPACTOR_3000") || upgrades.Contains("DWARVEN_COMPACTOR"))
            && EnchantedForms.CompactedFormsOf(productTag).Any())
            return productTag switch
            {
                "HARD_STONE" or "RED_ROSE" => 576,
                "SNOW_BALL" => 640,
                "CRUDE_GABAGOOL" => 192,
                "INK_SACK" or "PRISMARINE_SHARD" or "PRISMARINE_CRYSTALS" => 80,
                "SPONGE" => 40,
                "ENDER_PEARL" => 20,
                "GHAST_TEAR" => 5,
                "EGG" => 144,
                _ => SuperCompactorRatio
            };
        if (!upgrades.Contains("COMPACTOR"))
            return 1;
        return MinionSetupData.BlockForms.GetValueOrDefault(productTag, 1);
    }
}
