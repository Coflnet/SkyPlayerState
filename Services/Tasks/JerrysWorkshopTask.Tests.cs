using System;
using System.Collections.Generic;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class JerrysWorkshopTaskTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly TaskClassifier Classifier = new(Registry);
    private static readonly Dictionary<string, double> Prices = new()
    {
        ["BLUE_ICE_HUNK"] = 170324, ["ICE_HUNK"] = 1572, ["VOLCANIC_ROCK"] = 319761,
        ["WHITE_GIFT"] = 869, ["GREEN_GIFT"] = 2802, ["RED_GIFT"] = 17955,
        ["ENCHANTED_ICE"] = 242, ["ENCHANTED_SNOW_BLOCK"] = 573, ["ENCHANTED_PACKED_ICE"] = 14370,
        ["ENCHANTMENT_PROSPERITY_1"] = 266177, ["ICE_BAIT"] = 5,
        ["GLACIAL_FRAGMENT"] = 95521, ["PACKED_ICE"] = 11.3, ["FROZEN_BAIT"] = 23618,
        ["GLOWY_CHUM_BAIT"] = 861, ["GLACIAL_TALISMAN"] = 137199
    };

    [TestCase("Hot Springs")]
    [TestCase("Jerry Pond")]
    [TestCase("Reflective Pond")]
    [TestCase("Sunken Jerry Pond")]
    public void WinterLootWithoutOrdinaryFish_IsWinterFishing(string zone)
        => NameAt(zone, new() { ["ICE_HUNK"] = 50, ["WHITE_GIFT"] = 40, ["GREEN_GIFT"] = 20 })
            .Should().Be("Winter Fishing");

    [Test]
    public void SharedGiftsAndIceDoNotProveFishing()
        => NameAt("Jerry Pond", new() { ["WHITE_GIFT"] = 20, ["GREEN_GIFT"] = 1, ["ICE"] = 32 })
            .Should().NotBe("Winter Fishing");

    [Test]
    public void IncidentalNightSquidShardsDoNotDisqualifyWinterFishing()
    {
        var catches = new Dictionary<string, int> { ["RAW_FISH"] = 543, ["SHARD_NIGHT_SQUID"] = 5 };

        NameAt("Jerry Pond", catches).Should().NotBe("Winter Fishing");
        NameAt("Jerry Pond", new(catches) { ["ICE_HUNK"] = 80, ["WHITE_GIFT"] = 223 }).Should().Be("Winter Fishing");
    }

    [Test]
    public void PurchasedHunksDoNotProveFishing()
        => NameAt("Hot Springs", new() { ["BLUE_ICE_HUNK"] = 64, [PseudoItems.BAZAAR_PURCHASE] = 10_500_000 })
            .Should().Be("Bazaar Purchases");

    [Test]
    public void AStrayWinterCatchDoesNotClaimACaveMiningSession()
        => NameAt("Sunken Jerry Pond", new() { ["GLACIAL_FRAGMENT"] = 2, ["ICE_BAIT"] = 112, ["ICE_HUNK"] = 3 })
            .Should().NotBe("Winter Fishing");

    [Test]
    public void EventClaimNeedsRocksAndGifts()
    {
        const string zone = "Jerry's Workshop";
        NameAt(zone, new() { ["VOLCANIC_ROCK"] = 5, ["WHITE_GIFT"] = 40, ["RED_GIFT"] = 20 })
            .Should().Be("Defend Jerry's Workshop");
        NameAt(zone, new() { ["WHITE_GIFT"] = 40, ["RED_GIFT"] = 20 })
            .Should().NotBe("Defend Jerry's Workshop");
        NameAt(zone, new() { ["VOLCANIC_ROCK"] = 5 })
            .Should().NotBe("Defend Jerry's Workshop");
    }

    [Test]
    public void EventGuardRejectsMixedAndPurchasedGains()
    {
        const string zone = "Jerry's Workshop";
        var items = new Dictionary<string, int> { ["VOLCANIC_ROCK"] = 5, ["WHITE_GIFT"] = 40 };
        NameAt(zone, new(items) { ["ICE_HUNK"] = 60 }).Should().Be("Winter Fishing");
        NameAt(zone, new(items) { [PseudoItems.BAZAAR_PURCHASE] = 500_000 }).Should().Be("Bazaar Purchases");
        NameAt(zone, new(items) { ["GLACIAL_FRAGMENT"] = 15 }).Should().NotBe("Defend Jerry's Workshop");
        NameAt(zone, new(items) { ["VOLCANIC_ROCK"] = 30 }).Should().NotBe("Defend Jerry's Workshop");
        NameAt("Glacial Cave", new(items) { ["GLACIAL_FRAGMENT"] = 15 }).Should().Be("Glacial Cave");
    }

    [TestCase("RUNE_ICE")]
    [TestCase("POTION_fishing_xp_boost")]
    [TestCase("WINTER_DISC")]
    public void OpenedGiftLootDoesNotProveAStandaloneBattleClaim(string openedLoot)
    {
        var gains = new Dictionary<string, int> { ["VOLCANIC_ROCK"] = 5, ["WHITE_GIFT"] = 40, [openedLoot] = 1 };

        NameAt("Jerry's Workshop", gains).Should().NotBe("Defend Jerry's Workshop");
        TaskPeriodFolder.FilterOwnedItems(gains, new DefendJerrysWorkshopTask())
            .Should().BeEquivalentTo(new Dictionary<string, int> { ["VOLCANIC_ROCK"] = 5, ["WHITE_GIFT"] = 40 });
    }

    [Test]
    public void DefenseWaveCountsTheTimeBeforeTheGiftPilePaysOut()
    {
        var start = new DateTime(2026, 11, 29, 15, 30, 0, DateTimeKind.Utc);
        new DefendJerrysWorkshopTask().EffectiveDuration(new() { StartTime = start, EndTime = start.AddMinutes(1) })
            .Should().Be(TimeSpan.FromMinutes(12));
    }

    [Test]
    public void DecemberWorkshopAccessDoesNotExtendTheBattle()
    {
        var start = SkyblockCalendar.NextStartOf(SkyblockCalendar.Day(SkyblockCalendar.LateWinter, 24),
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        var task = new DefendJerrysWorkshopTask();

        SkyblockEvents.JerrysWorkshop.IsRunningAt(start.AddMinutes(-1)).Should().BeTrue();
        task.RequiredEvent.Check(start.AddMinutes(-1), null).Available.Should().BeFalse();
        task.RequiredEvent.Check(start, null).Available.Should().BeTrue();
        task.RequiredEvent.Check(start.AddMinutes(59), null).Available.Should().BeTrue();
        task.RequiredEvent.Check(start.AddHours(1), null).Available.Should().BeFalse();
    }

    /// <summary>
    /// Regression: the battle used the extra event keyword "Jerry", so a Foxy term without loaded perks listed it as
    /// available all year, but Foxy's Extra Event never schedules the battle.
    /// </summary>
    [Test]
    public void FoxyWithUnknownPerksDoesNotListTheBattleOutsideItsDays()
    {
        var start = SkyblockCalendar.NextStartOf(SkyblockCalendar.Day(SkyblockCalendar.LateWinter, 24),
            new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        var foxy = MayorSnapshot.FromName("foxy");
        var task = new DefendJerrysWorkshopTask();

        task.RequiredEvent.Check(start - SkyblockCalendar.DayLength * 30, foxy).Available.Should().BeFalse();
        task.RequiredEvent.Check(start.AddMinutes(5), foxy).Available.Should().BeTrue();
    }

    [Test]
    public void OnlyTheBattleKeepsJustItsDeclaredGains()
    {
        var battle = new DefendJerrysWorkshopTask();

        battle.OwnsGain("WHITE_GIFT").Should().BeTrue();
        battle.OwnsGain("RUNE_ICE").Should().BeFalse();
        new WinterFishingTask().OwnsGain("RUNE_ICE").Should().BeTrue("other tasks keep incidental gains");
    }

    // Blue Ice Hunks are 15/h (pooled 16.2/h, median 9.7/h)
    [TestCase("Winter Fishing", 5_400_000, 5_900_000)]
    [TestCase("Glacial Cave", 5_700_000, 6_100_000)]
    [TestCase("Defend Jerry's Workshop", 6_900_000, 7_300_000)]
    public void SeedIsPlausibleAtSnapshotPricesAndPointsToJerry(string name, int min, int max)
    {
        var task = (MethodTask)Registry.GetByName(name);
        TaskEstimator.FormulaRate(task, Prices).Should().BeInRange(min, max);
        task.EffectiveWarpCommandForTest.Should().Be("/warp jerry");
    }

    private static string NameAt(string zone, Dictionary<string, int> gains)
        => Classifier.Classify(zone, gains, 10, prices: Prices)?.TaskName;
}
