using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class MinionFillModelTests
{
    private static readonly DateTime Seen = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Redstone IX with the real lore of the production sample (16.8 s, 768 storage) and no items.</summary>
    private static PlacedMinion Redstone(double? lore = 16.8, string? fuel = "ENCHANTED_LAVA_BUCKET", string[]? upgrades = null,
        int unlocked = 12, MinionStack[]? storage = null, int tier = 9, string type = "REDSTONE", string? shipping = null) => new()
    {
        GeneratorTag = type + "_GENERATOR_" + tier, Type = type, Tier = tier, SecondsBetweenActions = lore, MaxStorage = 768,
        Fuel = fuel, Shipping = shipping, Upgrades = upgrades ?? [], Storage = storage ?? [], UnlockedSlots = unlocked, SeenAt = Seen
    };

    private static MinionStack[] Stacks(int slots) => Enumerable.Range(0, slots).Select(_ => new MinionStack("REDSTONE", 64)).ToArray();

    [Test]
    public void LoreDelay_IsUsedAsIs_BecauseItIncludesTheFuelSpeed()
    {
        var fill = MinionFillModel.Create(Redstone())!;

        // 4.5 redstone per harvest of 2 actions of 16.8 s, 64 per slot
        fill.SlotsPerSecond.Should().BeApproximately(4.5 / (16.8 * 2) / 64, 1e-12);
        fill.Confidence.Should().Be(RateConfidence.Normal);
    }

    [Test]
    public void WithoutLore_TheTierDelayIsDividedByTheFuelBoost()
    {
        var fromLore = MinionFillModel.Create(Redstone())!;
        var fallback = MinionFillModel.Create(Redstone(lore: null))!;

        fallback.SlotsPerSecond.Should().BeApproximately(fromLore.SlotsPerSecond, 1e-12, "tier IX 21 s / 1.25 = the lore's 16.8 s");
    }

    [Test]
    public void FallbackAddsUpgradeSpeed()
    {
        var plain = MinionFillModel.Create(Redstone(lore: null, fuel: null))!;
        var expander = MinionFillModel.Create(Redstone(lore: null, fuel: null, upgrades: ["MINION_EXPANDER"]))!;

        (expander.SlotsPerSecond / plain.SlotsPerSecond).Should().BeApproximately(1.05, 1e-9);
    }

    [Test]
    public void OutputMultiplyingFuel_MultipliesTheRate()
    {
        var plain = MinionFillModel.Create(Redstone(fuel: null))!;
        var catalyst = MinionFillModel.Create(Redstone(fuel: "CATALYST"))!;

        (catalyst.SlotsPerSecond / plain.SlotsPerSecond).Should().BeApproximately(3, 1e-9);
    }

    [Test]
    public void SuperCompactor_DividesTheSlotRateByItsRatio()
    {
        var plain = MinionFillModel.Create(Redstone())!;
        var compacting = MinionFillModel.Create(Redstone(upgrades: ["SUPER_COMPACTOR_3000"]))!;

        (plain.SlotsPerSecond / compacting.SlotsPerSecond).Should().BeApproximately(MinionMechanics.SuperCompactorRatio, 1e-6);
    }

    [Test]
    public void CompactorNeedsRoomToMakeTheFirstItem()
    {
        var minion = Redstone(type: "HARD_STONE", tier: 5, unlocked: 6, lore: 10, fuel: null, upgrades: ["SUPER_COMPACTOR_3000"]);
        var small = MinionFillModel.Create(minion)!;
        MinionFillModel.FullAt(small).Should().Be(Seen.AddMinutes(64));
        MinionFillModel.Create(minion with { UnlockedSlots = 9 })!.SlotsPerSecond.Should().Be(small.SlotsPerSecond);
        var expanded = MinionFillModel.Create(minion with
        {
            Chest = new PlacedMinion { UnlockedSlots = 6 },
            Storage = Enumerable.Repeat(new MinionStack("HARD_STONE", 64), 3).ToArray()
        })!;
        expanded.OccupiedSlots.Should().BeApproximately(3d / 576, 1e-6);
        (small.SlotsPerSecond / expanded.SlotsPerSecond).Should().BeApproximately(576, 1e-6);
    }

    [Test]
    public void SheepAndSoulflowBatchesCannotAllCompactInSixSlots()
    {
        var sheep = Redstone(type: "SHEEP", tier: 4, unlocked: 6, lore: 22, fuel: null,
            upgrades: ["SUPER_COMPACTOR_3000", "SOULFLOW_ENGINE"]);
        var fill = MinionFillModel.Create(sheep)!;
        MinionFillModel.FullAt(fill).Should().BeCloseTo(Seen.AddHours(3), TimeSpan.FromMinutes(20));
    }

    [Test]
    public void DualCompactorsUseSnowBlocksAsAnIntermediateStack()
    {
        var snow = Redstone(type: "SNOW", tier: 6, unlocked: 9, upgrades: ["COMPACTOR"]);
        var both = MinionFillModel.Create(snow with { Upgrades = ["COMPACTOR", "SUPER_COMPACTOR_3000"] })!;
        (MinionFillModel.Create(snow)!.SlotsPerSecond / both.SlotsPerSecond).Should().BeApproximately(160, 1e-6);
        both.CapacitySlots.Should().Be(5);
        var partial = MinionFillModel.Create(both.Minion with
        {
            Storage = [new("SNOW_BLOCK", 64), new("SNOW_BLOCK", 64), new("SNOW_BLOCK", 22)]
        })!;
        partial.OccupiedSlots.Should().BeApproximately(150d / 160 / 64, 1e-6);
    }

    [Test]
    public void RareHypergolicDropsDoNotDisableCompaction()
    {
        var inferno = Redstone(type: "INFERNO", tier: 10, unlocked: 15, fuel: "INFERNO_HYPERGOLIC_NETHER_STALK",
            upgrades: ["SUPER_COMPACTOR_3000", "DIAMOND_SPREADING"]);
        var compacted = MinionFillModel.Create(inferno)!;
        var raw = MinionFillModel.Create(inferno with { Upgrades = ["DIAMOND_SPREADING"] })!;
        compacted.SlotsPerSecond.Should().BeLessThan(raw.SlotsPerSecond / 100);
    }

    [Test]
    public void MissingTierDoesNotBorrowThePreviousTiersStats()
        => MinionFillModel.Create(Redstone(type: "SALMON", tier: 12, lore: null)).Should().BeNull();

    [TestCase("COMPACTOR", "COPPER_INGOT", 9)]
    [TestCase("SUPER_COMPACTOR_3000", "SNOW_BALL", 640)]
    [TestCase("SUPER_COMPACTOR_3000", "RED_ROSE", 576)]
    [TestCase("SUPER_COMPACTOR_3000", "RAW_SOULFLOW", 160)]
    [TestCase("COMPACTOR", "REDSTONE", 9)]
    [TestCase("COMPACTOR", "SNOW_BALL", 4)]
    [TestCase("COMPACTOR", "NOT_COMPACTABLE", 1)]
    [TestCase("COMPACTOR", "COBBLESTONE", 1)]
    [TestCase("COMPACTOR", "LOG_2:1", 1)]
    [TestCase("COMPACTOR", "PUMPKIN", 1)]
    [TestCase("COMPACTOR", "UNKNOWN_FUTURE_DROP", 1)]
    [TestCase("SUPER_COMPACTOR_3000", "LOG_2:1", 160)]
    [TestCase("SUPER_COMPACTOR_3000", "HARD_STONE", 576)]
    [TestCase("SUPER_COMPACTOR_3000", "CRUDE_GABAGOOL", 192)]
    [TestCase("SUPER_COMPACTOR_3000", "INK_SACK", 80)]
    [TestCase("SUPER_COMPACTOR_3000", "SPONGE", 40)]
    [TestCase("SUPER_COMPACTOR_3000", "NOT_COMPACTABLE", 1)]
    [TestCase("MINION_EXPANDER", "REDSTONE", 1)]
    public void CompactRatio_DependsOnTheUpgradeAndTheProduct(string upgrade, string product, double ratio)
        => MinionMechanics.CompactRatio([upgrade], product).Should().Be(ratio);

    [Test]
    public void DiamondSpreadingSharesExistingDiamondStacks()
    {
        var minion = Redstone(type: "DIAMOND", upgrades: ["DIAMOND_SPREADING", "SUPER_COMPACTOR_3000"],
            storage: [new MinionStack("DIAMOND", 64)]);
        var fill = MinionFillModel.Create(minion)!;
        fill.OccupiedSlots.Should().BeApproximately(1d / 160, 1e-6);
        fill.CapacitySlots.Should().Be(9);
    }

    [Test]
    public void SecondProduct_AddsItsRateAndCostsSlackOnTheCapacity()
    {
        var one = MinionFillModel.Create(Redstone())!;
        var spreading = MinionFillModel.Create(Redstone(upgrades: ["DIAMOND_SPREADING"]))!;

        spreading.CapacitySlots.Should().Be(one.CapacitySlots - MinionMechanics.PartialSlotSlack);
        spreading.SlotsPerSecond.Should().BeApproximately(one.SlotsPerSecond * 1.1, 1e-12);
    }

    [Test]
    public void TwoProductMinion_LosesHalfASlot()
    {
        var cow = MinionFillModel.Create(Redstone(type: "COW", fuel: null, lore: 20))!;

        cow.CapacitySlots.Should().Be(11.5, "12 slots less 0.5 for the second product");
    }

    [Test]
    public void AlreadyFullMinion_IsFullAtItsViewTime()
    {
        var fill = MinionFillModel.Create(Redstone(storage: Stacks(12)))!;

        MinionFillModel.FullAt(fill).Should().Be(Seen);
        MinionFillModel.OccupancyAt(fill, Seen.AddHours(1)).Should().Be(12);
    }

    [Test]
    public void FullAt_IsTheTimeTheRemainingSlotsTake()
    {
        var fill = MinionFillModel.Create(Redstone(storage: Stacks(6)))!;

        var expected = Seen.AddSeconds(6 / fill.SlotsPerSecond);

        MinionFillModel.FullAt(fill).Should().BeCloseTo(expected, TimeSpan.FromMilliseconds(1));
        MinionFillModel.OccupancyAt(fill, expected).Should().BeApproximately(12, 1e-6);
        MinionFillModel.OccupancyAt(fill, Seen.AddSeconds(3 / fill.SlotsPerSecond)).Should().BeApproximately(9, 1e-6);
    }

    [Test]
    public void DerpyTerm_DoublesTheRateInsideIt()
    {
        var fill = MinionFillModel.Create(Redstone(storage: Stacks(6)))!;
        var plainSeconds = 6 / fill.SlotsPerSecond;
        var term = new DerpyTerm(Seen.AddSeconds(plainSeconds / 4), Seen.AddDays(10));

        var full = MinionFillModel.FullAt(fill, term);

        // a quarter of the slots before the term, the rest at double speed
        (full - Seen).TotalSeconds.Should().BeApproximately(plainSeconds / 4 + plainSeconds * 0.75 / 2, 1e-3);
        MinionFillModel.OccupancyAt(fill, full, term).Should().BeApproximately(12, 1e-6);
    }

    [Test]
    public void TermEndingBeforeFull_OnlyDoublesTheTermPart()
    {
        var fill = MinionFillModel.Create(Redstone())!;
        var plainSeconds = 12 / fill.SlotsPerSecond;
        var term = new DerpyTerm(Seen, Seen.AddSeconds(plainSeconds / 4));

        var full = MinionFillModel.FullAt(fill, term);

        // the first quarter of the plain time fills half of what a quarter fills, then normal speed
        var filledInTerm = 2 * plainSeconds / 4 / plainSeconds * 12;
        var rest = (12 - filledInTerm) / fill.SlotsPerSecond;
        (full - Seen).TotalSeconds.Should().BeApproximately(plainSeconds / 4 + rest, 1e-3);
    }

    [Test]
    public void OccupiedSlots_SumsTheStackItemsInUnitsOfAFullStack()
        => MinionFillModel.OccupiedSlots(Redstone(storage: [new MinionStack("REDSTONE", 64), new MinionStack("DIAMOND", 32)])).Should().Be(1.5);

    [Test]
    public void UnknownType_FallsBackToOnePerHarvestWithLowConfidence()
    {
        var unknown = MinionFillModel.Create(Redstone(type: "UNKNOWN", lore: 18.9, tier: 7))!;

        unknown.Confidence.Should().Be(RateConfidence.Low);
        unknown.SlotsPerSecond.Should().BeApproximately(1 / (18.9 * 2) / 64, 1e-12);
    }

    [Test]
    public void LilyPadUsesItsVerifiedTierWhenTheLoreIsMissing()
    {
        var lily = Redstone(type: "LILY_PAD", tier: 7, lore: null, fuel: null, unlocked: 0) with { MaxStorage = null };
        var fill = MinionFillModel.Create(lily)!;
        fill.Confidence.Should().Be(RateConfidence.Normal);
        fill.CapacitySlots.Should().Be(9);
        fill.SlotsPerSecond.Should().BeApproximately(1 / (25.5 * 2) / 64, 1e-12);
    }

    [Test]
    public void NoDelayAndNoData_IsSkipped()
    {
        MinionFillModel.Create(Redstone(lore: null, type: "UNKNOWN", tier: 7)).Should().BeNull();
        MinionFillModel.Create(Redstone(lore: null, tier: 0)).Should().BeNull();
    }

    [Test]
    public void NoSlotsAndNoStorageKnown_FallsBackToTheTierStorage_ThenSkips()
    {
        var noSlots = Redstone(unlocked: 0) with { MaxStorage = null };
        MinionFillModel.Create(noSlots)!.CapacitySlots.Should().Be(12, "storage of tier IX is 768 items");

        MinionFillModel.Create(noSlots with { Type = "UNKNOWN", GeneratorTag = "UNKNOWN_GENERATOR_7" }).Should().BeNull();
    }

    [Test]
    public void MaxStorage_IsUsedWhenNoSlotsAreCounted()
        => MinionFillModel.Create(Redstone(unlocked: 0) with { MaxStorage = 576 })!.CapacitySlots.Should().Be(9);

    [Test]
    public void HopperMinion_SellsWhenFull()
        => MinionFillModel.Create(Redstone(shipping: "ENCHANTED_HOPPER"))!.SellsWhenFull.Should().BeTrue();

    [Test]
    public void SnowNeedsPlacementAndHarvest()
        => MinionFillModel.Create(Redstone(type: "SNOW", lore: 6.5, fuel: null))!.SlotsPerSecond
            .Should().BeApproximately(4d / 13 / 64, 1e-12);

    [TestCase("CHICKEN", "ENCHANTED_EGG", 3)]
    [TestCase("SHEEP", "ENCHANTED_SHEARS", 3)]
    [TestCase("COW", "CORRUPT_SOIL", 4)]
    [TestCase("IRON", "DWARVEN_COMPACTOR", 1d / 160)]
    [TestCase("GRAVEL", "FLINT_SHOVEL", 1)]
    public void UpgradeChangesStoredProducts(string type, string upgrade, double amount)
        => MinionFillModel.Create(Redstone(type: type, lore: 10, fuel: null, upgrades: [upgrade]))!.SlotsPerSecond
            .Should().BeApproximately(amount / 20 / 64, 1e-12);

    [Test]
    public void BerberisUsesWallTimeAndDoesNotApplyItsSpeedTwice()
    {
        var setup = Redstone(type: "POTATO", lore: 10, fuel: "CATALYST", upgrades: ["BERBERIS_FUEL_INJECTOR"]);
        MinionFillModel.Create(setup)!.SlotsPerSecond.Should().BeApproximately((9d / 20 + 1d / 300) / 64, 1e-12);
    }

    [Test]
    public void UnverifiedSlayerDropLowersConfidence()
        => MinionFillModel.Create(Redstone(type: "REVENANT", upgrades: ["SLAYER_PROMOTION"]))!.Confidence.Should().Be(RateConfidence.Low);
}
