using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Decides, centrally and once per request, whether the player owns the gear listed in
/// <see cref="MethodBreakdown.RequiredItems"/> and fills <see cref="RequiredItem.Owned"/>,
/// <see cref="MethodBreakdown.MissingItemsCost"/> and <see cref="MethodBreakdown.GearOwned"/>.
/// Purely additive: it never touches profit, sorting or accessibility.
/// </summary>
public static class GearOwnership
{
    /// <summary>
    /// Example melee weapons: the AOTD entries only name a typical starter weapon, anything at or above
    /// that tier does the job. Curated, so a miss means "unknown", never "missing".
    /// </summary>
    private static readonly HashSet<string> MeleeWeapons = new(StringComparer.Ordinal)
    {
        "ASPECT_OF_THE_DRAGON", "MIDAS_SWORD", "LIVID_DAGGER", "SHADOW_FURY", "GIANTS_SWORD", "REAPER_SCYTHE",
        "FLOWER_OF_TRUTH", "HYPERION", "SCYLLA", "ASTRAEA", "VALKYRIE"
    };

    /// <summary>Tags that name a concrete item but are satisfied by any of the group's members.</summary>
    private static readonly string[][] EquivalentGroups =
    [
        ["HYPERION", "SCYLLA", "ASTRAEA", "VALKYRIE"],
        // the spade tiers only make longer chains
        ["ANCESTRAL_SPADE", "ARCHAIC_SPADE", "DEIFIC_SPADE"],
        // any of the three baited traps hosts a Lunar Moth, the Mouse and Vermin Trap are made from the lower ones
        ["PEST_TRAP", "MOUSE_PEST_TRAP", "VERMIN_PEST_TRAP"],
    ];

    /// <summary>
    /// Tool lines where every later entry does the job of the earlier ones (a better lasso, net, Huntrap, black hole, vacuum or Huntaxe),
    /// ordered by rarity, tags verified against NotEnoughUpdates-REPO. One-directional, unlike <see cref="EquivalentGroups"/>.
    /// </summary>
    internal static readonly string[][] TierLadders =
    [
        ["ABYSMAL_LASSO", "VINERIP_LASSO", "ENTANGLER_LASSO", "EVERSTRETCH_LASSO"],
        ["BASIC_FISHING_NET", "MEDIUM_FISHING_NET", "TURBO_FISHING_NET", "GIGANTIC_FISHING_NET"],
        ["RETIA_BASICA", "RETIA_MELIORA", "RETIA_ROBUSTA", "RETIA_FORTA", "RETIA_SUPREMA"],
        ["SMALL_POCKET_BLACK_HOLE", "MEDIUM_POCKET_BLACK_HOLE", "LARGE_POCKET_BLACK_HOLE"],
        ["SKYMART_VACUUM", "SKYMART_TURBO_VACUUM", "SKYMART_HYPER_VACUUM", "INFINI_VACUUM", "INFINI_VACUUM_HOOVERIUS"],
        ["VENATOR_GENESIS", "SILVA_DOMINUS", "CURSUS_FERAE", "APEX_PRAEDATOR", "NEX_TITANUM"],
    ];

    /// <summary>
    /// Requirements that only stand for a Breaking Power (Mithril, Glacite): any drill in <see cref="BreakingPower"/>
    /// with at least that power satisfies them. One-directional on purpose - a Titanium Drill must never satisfy a
    /// gemstone drill requirement, which is about gemstone fortune, not breaking power.
    /// </summary>
    private static readonly HashSet<string> BreakingPowerRequirements = new(StringComparer.Ordinal)
    {
        "TITANIUM_DRILL_1", "TITANIUM_DRILL_2", "TITANIUM_DRILL_3", "TITANIUM_DRILL_4"
    };

    /// <summary>
    /// Breaking Power per mining tool, from NotEnoughUpdates-REPO items/&lt;TAG&gt;.json lore. PICKONIMBUS is left out
    /// on purpose: it breaks after a limited number of uses, so owning one does not mean a tool for the method.
    /// </summary>
    private static readonly Dictionary<string, int> BreakingPower = new(StringComparer.Ordinal)
    {
        ["TITANIUM_DRILL_1"] = 7, ["TITANIUM_DRILL_2"] = 8, ["TITANIUM_DRILL_3"] = 9, ["TITANIUM_DRILL_4"] = 9,
        ["GEMSTONE_DRILL_1"] = 7, ["GEMSTONE_DRILL_2"] = 8, ["GEMSTONE_DRILL_3"] = 9, ["GEMSTONE_DRILL_4"] = 9,
        ["GEMSTONE_GAUNTLET"] = 8, ["DIVAN_DRILL"] = 10,
    };

    /// <summary>Example entries: when none is owned this stays unknown (an unlisted equivalent may exist).</summary>
    private static readonly HashSet<string> ExampleOnly = new(StringComparer.Ordinal) { "ASPECT_OF_THE_DRAGON" };
    /// <summary>Worn armor is not part of the stored state (inventory is the 36 main slots only).</summary>
    private static readonly HashSet<string> WornGear = new(StringComparer.Ordinal) { "WITHER_CHESTPLATE", "POWER_WITHER_CHESTPLATE", "TERROR_CHESTPLATE", "AURORA_CHESTPLATE",
        "FINAL_DESTINATION_HELMET", "FINAL_DESTINATION_CHESTPLATE", "FINAL_DESTINATION_LEGGINGS", "FINAL_DESTINATION_BOOTS" };
    /// <summary>Bought per run, owning one says nothing about whether the method is unlocked.</summary>
    private static readonly HashSet<string> Consumables = new(StringComparer.Ordinal) { "KISMET_FEATHER", "SHARD_VIPER" };

    /// <summary>
    /// Collects every item tag the state holds: inventory, the hunting weapon and toolkit, pets
    /// (as <c>PET_&lt;TYPE&gt;</c>) and the given persisted storage containers (ender chest, backpacks).
    /// An upgraded item also counts as its base items (<paramref name="upgradeBases"/>, see <see cref="ItemUpgradeMap"/>); without the map only the starred prefix is known.
    /// Worn armor/equipment/pet are included once the "Stats &amp; Equipment" or "Loadouts" menu was seen (<see cref="ExtractedInfo.WornGearTags"/>),
    /// the currently worn armor, tool and offhand also from <see cref="ExtractedInfo.CurrentGear"/>. Not covered: wardrobe, accessory bag.
    /// </summary>
    public static HashSet<string> BuildOwnedTags(StateObject state, IEnumerable<IEnumerable<Item>> storage = null,
        IReadOnlyDictionary<string, HashSet<string>> upgradeBases = null)
    {
        var owned = new HashSet<string>(StringComparer.Ordinal);
        void AddAll(IEnumerable<Item> items)
        {
            if (items == null)
                return;
            foreach (var item in items)
                if (!string.IsNullOrEmpty(item?.Tag))
                    owned.Add(item.Tag);
        }
        var switched = ReceivedAtGuard.LastProfileSwitch(state);
        bool Current(string source) => (state?.DataReceivedAt?.GetValueOrDefault(source) ?? default) >= switched;
        if (Current(ReceivedAtGuard.Inventory))
            AddAll(state?.Inventory);
        // Legacy in-memory containers do not carry a profile ID.
        if (switched == default && state?.Storage != null)
            foreach (var container in state.Storage)
                AddAll(container);
        if (storage != null)
            foreach (var container in storage)
                AddAll(container);
        var info = state?.ExtractedInfo;
        if (Current(ReceivedAtGuard.Huntaxe) && info?.WeaponInHuntaxe?.Tag != null)
            owned.Add(info.WeaponInHuntaxe.Tag);
        if (Current(ReceivedAtGuard.HuntingToolkit))
            AddAll(info?.HuntingToolkitItems);
        foreach (var worn in (info?.WornGearTags ?? []).Concat(CurrentGearTags(info?.CurrentGear)))
        {
            owned.Add(worn);
            // a starred piece is the same item as the plain tag a task requires
            if (worn.StartsWith(StarredPrefix, StringComparison.Ordinal))
                owned.Add(worn[StarredPrefix.Length..]);
        }
        if (info?.Pets != null)
            foreach (var pet in info.Pets)
            {
                if (!string.IsNullOrWhiteSpace(pet?.Type))
                    owned.Add("PET_" + pet.Type.Trim().ToUpperInvariant().Replace(' ', '_'));
                if (!string.IsNullOrWhiteSpace(pet?.Tag))
                    owned.Add(pet.Tag);
            }
        ItemUpgradeMap.AddBases(owned, upgradeBases);
        return owned;
    }

    private const string StarredPrefix = "STARRED_";

    /// <summary>
    /// Worn armor, equipment and the hotbar tool (see GearSnapshotListener), plus the offhand item: the offhand is not in
    /// <see cref="StateObject.Inventory"/> (its 36 slots are main and hotbar).
    /// </summary>
    private static IEnumerable<string> CurrentGearTags(GearSnapshot gear)
    {
        if (gear == null)
            return [];
        var pieces = (gear.Slots?.Values ?? Enumerable.Empty<GearPiece>()).Append(gear.Offhand);
        return pieces.Where(p => !string.IsNullOrEmpty(p?.Tag)).Select(p => p.Tag);
    }

    /// <summary>Annotates a result's breakdown in place. No-op when it has no breakdown.</summary>
    public static void Annotate(TaskResult result, TaskParams parameters)
    {
        var breakdown = result?.Breakdown;
        if (breakdown == null)
            return;
        var required = breakdown.RequiredItems;
        foreach (var item in required ?? [])
            item.Owned = IsOwned(item, parameters?.OwnedItemTags, parameters?.OwnedItemsIncomplete ?? false);
        if (required == null || required.Count == 0)
        {
            breakdown.GearOwned = null;
            breakdown.MissingItemsCost = null;
            return;
        }
        var missing = required.Where(r => r.Owned == false).ToList();
        if (missing.Count > 0)
        {
            breakdown.GearOwned = false;
            breakdown.MissingItemsCost = missing.Sum(r => r.EstimatedPrice);
        }
        else if (required.All(r => r.Owned == true))
        {
            breakdown.GearOwned = true;
            breakdown.MissingItemsCost = 0;
        }
        else
        {
            breakdown.GearOwned = null;
            breakdown.MissingItemsCost = null;
        }
    }

    /// <summary>True/false when decidable from the state, null when not.</summary>
    public static bool? IsOwned(RequiredItem item, HashSet<string> owned, bool incomplete = false)
    {
        var tag = item?.ItemTag;
        if (owned == null || string.IsNullOrEmpty(tag) || tag == "SHARD_VIPER")
            return null;
        if (Satisfied(item, owned))
            return true;
        if (incomplete || ExampleOnly.Contains(tag) || WornGear.Contains(tag) || Consumables.Contains(tag)
            || tag.StartsWith("PET_", StringComparison.Ordinal) || item.Category != null)
            return null;
        return false;
    }

    private static bool Satisfied(RequiredItem item, HashSet<string> owned)
    {
        var tag = item.ItemTag;
        if (owned.Contains(tag))
            return true;
        if (item.Category == "HUNT_WEAPON"
            && GearLadders.Ladders["HUNT_WEAPON"].Any(owned.Contains))
            return true;
        if (ExampleOnly.Contains(tag) && MeleeWeapons.Any(owned.Contains))
            return true;
        if (EquivalentGroups.Any(g => g.Contains(tag) && g.Any(owned.Contains)))
            return true;
        if (HasBetterOnLadder(tag, owned))
            return true;
        return HasBreakingPowerFor(tag, owned) || HasHigherTier(tag, owned);
    }

    private static bool HasBetterOnLadder(string tag, HashSet<string> owned)
    {
        foreach (var ladder in TierLadders)
        {
            var index = Array.IndexOf(ladder, tag);
            if (index >= 0 && ladder.Skip(index + 1).Any(owned.Contains))
                return true;
        }
        return false;
    }

    private static bool HasBreakingPowerFor(string tag, HashSet<string> owned)
    {
        if (!BreakingPowerRequirements.Contains(tag))
            return false;
        var needed = BreakingPower[tag];
        return owned.Any(o => BreakingPower.TryGetValue(o, out var power) && power >= needed);
    }

    /// <summary>
    /// Tiered tools share a stem and end in a number (THEORETICAL_HOE_WHEAT_1 -&gt; _2/_3, TITANIUM_DRILL_1 -&gt;
    /// _2.., PUMPKIN_DICER -&gt; PUMPKIN_DICER_2): a higher tier of the same stem satisfies the requirement.
    /// </summary>
    private static bool HasHigherTier(string tag, HashSet<string> owned)
    {
        var stem = tag;
        var tier = 1;
        var cut = tag.LastIndexOf('_');
        if (cut > 0 && int.TryParse(tag.AsSpan(cut + 1), out var parsed))
        {
            stem = tag[..cut];
            tier = parsed;
        }
        foreach (var other in owned)
        {
            if (other.Length <= stem.Length + 1 || !other.StartsWith(stem + "_", StringComparison.Ordinal))
                continue;
            if (int.TryParse(other.AsSpan(stem.Length + 1), out var otherTier) && otherTier > tier)
                return true;
        }
        return false;
    }
}
