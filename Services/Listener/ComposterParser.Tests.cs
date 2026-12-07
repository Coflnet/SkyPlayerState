#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class ComposterParserTests
{
    private static readonly DateTime Seen = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>One of the three real samples of the production MenuSample store in <paramref name="file"/>, as a 90 slot view.</summary>
    public static List<Item> Sample(string file, int index)
    {
        var sample = JArray.Parse(File.ReadAllText($"Mock/{file}.json"))[index];
        var items = Enumerable.Repeat<Item>(null, sample["totalSlots"].Value<int>()).ToList();
        foreach (var entry in sample["items"])
            items[entry["slot"].Value<int>()] = new Item
            {
                Tag = entry["tag"].Type == JTokenType.Null ? null : entry["tag"].Value<string>(),
                ItemName = entry["name"].Value<string>(),
                Description = entry["description"].Value<string>()
            };
        return items;
    }

    [Test]
    public void MainMenu_HalfFilledSample_ReadsAmountsCapsAndCosts()
    {
        var composter = new Composter();

        ComposterParser.ApplyMenu(composter, Sample("composter", 0), Seen).Should().BeTrue();

        // "925.8/250k" organic matter, "154,600/280k" fuel, one compost needs 3,920 and 1,960, 73 compost to pick up
        (composter.MatterStored, composter.MatterCap, composter.FuelStored, composter.FuelCap).Should().Be((925, 250_000, 154_600, 280_000));
        (composter.MatterPerCompost, composter.FuelPerCompost, composter.LastCompostToClaim).Should().Be((3920, 1960, 73));
        composter.SeenAt.Should().Be(Seen);
    }

    [Test]
    public void MainMenu_FreshComposterSample_ReadsTheBaseCosts()
    {
        var composter = new Composter();

        ComposterParser.ApplyMenu(composter, Sample("composter", 1), Seen);

        (composter.MatterStored, composter.MatterCap, composter.FuelStored, composter.FuelCap).Should().Be((3928, 40_000, 10_000, 100_000));
        (composter.MatterPerCompost, composter.FuelPerCompost, composter.LastCompostToClaim).Should().Be((4000, 2000, 1));
    }

    [Test]
    public void MainMenu_FuelShortSample_ReadsGroupedNumbers()
    {
        var composter = new Composter();

        ComposterParser.ApplyMenu(composter, Sample("composter", 2), Seen);

        (composter.MatterStored, composter.MatterCap, composter.FuelStored, composter.FuelCap).Should().Be((315_360, 340_000, 1_592, 220_000));
        (composter.MatterPerCompost, composter.FuelPerCompost, composter.LastCompostToClaim).Should().Be((3520, 1760, 2162));
    }

    [Test]
    public void MainMenu_RunningSample_ReadsCompostAvailableAndTheNextCompostCountdown()
    {
        var composter = new Composter();

        ComposterParser.ApplyMenu(composter, Sample("composterRunning", 0), Seen).Should().BeTrue();

        // "Compost Available: 7", "Next Compost: 00:10:00" (production sample 2026-12-07)
        composter.LastCompostToClaim.Should().Be(7);
        composter.NextCompostAt.Should().Be(Seen.AddMinutes(10), "the countdown is added to the read time");
    }

    [Test]
    public void MainMenu_WithoutTheNextCompostLine_ClearsAnOlderTimer()
    {
        var composter = new Composter { NextCompostAt = Seen.AddMinutes(3) };

        ComposterParser.ApplyMenu(composter, Sample("composter", 0), Seen); // not running: only "Compost Available"

        composter.NextCompostAt.Should().Be(default(DateTime));
    }

    [TestCase("Next Compost: §a01:02:03", 3723)]
    [TestCase("Next Compost: §a00:00:09", 9)]
    [TestCase("Next Compost: soon", 0)]
    public void ReadNextCompost_ParsesTheHourMinuteSecondCountdown(string line, int seconds)
    {
        var item = new Item { ItemName = "Collect Compost", Description = "§7Compost Available: §a3\n§7" + line };

        var at = ComposterParser.ReadNextCompost(item, Seen);

        at.Should().Be(seconds == 0 ? default : Seen.AddSeconds(seconds));
    }

    [Test]
    public void ReadNextCompost_CountsFromTheGivenBaseTime_SoAClockSkewMovesBothTogether()
    {
        var item = new Item { Description = "§7Next Compost: §a00:10:00" };
        var skewed = Seen.AddHours(5);

        (ComposterParser.ReadNextCompost(item, skewed) - skewed).Should().Be(TimeSpan.FromMinutes(10));
    }

    [Test]
    public void MainMenu_WithoutTheMeters_ChangesNothing()
    {
        var composter = new Composter { MatterStored = 5, SeenAt = Seen.AddDays(-1) };
        var items = Sample("composter", 0);
        items[46] = null;

        ComposterParser.ApplyMenu(composter, items, Seen).Should().BeFalse();

        (composter.MatterStored, composter.SeenAt).Should().Be((5, Seen.AddDays(-1)));
    }

    [Test]
    public void MainMenu_WithoutOptionalLines_KeepsTheCostsAndClearsTheWaitingCompost()
    {
        var composter = new Composter { MatterPerCompost = 3920, FuelPerCompost = 1960, LastCompostToClaim = 9 };
        var items = Sample("composter", 0);
        items[13] = null;
        items[46].Description = "§2§l§m §f§l§m                   §e925.8§6/§e250k";
        items[52].Description = "§2§l§m §f§l§m                   §e1,592§6/§e220k";

        ComposterParser.ApplyMenu(composter, items, Seen).Should().BeTrue();

        (composter.MatterPerCompost, composter.FuelPerCompost, composter.LastCompostToClaim).Should().Be((3920, 1960, 0));
        composter.FuelStored.Should().Be(1592);
    }

    [Test]
    public void Upgrades_MaxedSample_ReadsTheCurrentLevelNotTheNextTier()
    {
        var composter = new Composter();

        ComposterParser.ApplyUpgrades(composter, Sample("composterUpgrades", 0), Seen).Should().BeTrue();

        // "Organic Matter Cap XIX" shows 610,000 now and "Next Tier: 640,000"
        (composter.SpeedPercentIncrease, composter.MultiDropChance, composter.FuelCap, composter.MatterCap, composter.CostReductionPercent)
            .Should().Be((500, 75, 850_000, 610_000, 25));
        composter.UpgradesSeenAt.Should().Be(Seen);
    }

    [Test]
    public void Upgrades_UnupgradedSample_ReadsZeros()
    {
        var composter = new Composter { SpeedPercentIncrease = 40 };

        ComposterParser.ApplyUpgrades(composter, Sample("composterUpgrades", 1), Seen);

        (composter.SpeedPercentIncrease, composter.MultiDropChance, composter.FuelCap, composter.MatterCap, composter.CostReductionPercent)
            .Should().Be((0, 0, 100_000, 40_000, 0));
    }

    [Test]
    public void Upgrades_LowLevelSample()
    {
        var composter = new Composter();

        ComposterParser.ApplyUpgrades(composter, Sample("composterUpgrades", 2), Seen);

        (composter.SpeedPercentIncrease, composter.MultiDropChance, composter.FuelCap, composter.MatterCap, composter.CostReductionPercent)
            .Should().Be((20, 9, 160_000, 130_000, 1));
    }

    [Test]
    public void Upgrades_MissingLines_AreSkipped_AndNothingReadIsFalse()
    {
        var composter = new Composter { MultiDropChance = 3 };
        var items = Sample("composterUpgrades", 0);
        items[20] = null;
        items[21] = null;

        ComposterParser.ApplyUpgrades(composter, items, Seen).Should().BeTrue();
        composter.MultiDropChance.Should().Be(3, "its line was missing");
        composter.CostReductionPercent.Should().Be(25);
        composter.UpgradesSeenAt.Should().Be(default, "the speed line was missing, so the run time is still unknown");

        ComposterParser.ApplyUpgrades(new Composter(), Sample("composter", 0), Seen).Should().BeFalse("the main menu holds no upgrade lines");
    }

    [Test]
    public void Upgrades_WithoutTheSpeedLine_DoNotCountAsRead()
    {
        var composter = new Composter();
        var items = Sample("composterUpgrades", 0);
        items[20] = new Item { ItemName = "Composter Boost", Description = "renamed" };

        ComposterParser.ApplyUpgrades(composter, items, Seen).Should().BeTrue();

        composter.UpgradesSeenAt.Should().Be(default);
        composter.CostReductionPercent.Should().Be(25);
    }

    [Test]
    public void MainMenu_AfterTheUpgrades_LeavesTheCapsToThem()
    {
        var composter = new Composter();
        ComposterParser.ApplyUpgrades(composter, Sample("composterUpgrades", 0), Seen);

        ComposterParser.ApplyMenu(composter, Sample("composter", 0), Seen.AddMinutes(1));

        (composter.MatterCap, composter.FuelCap).Should().Be((610_000, 850_000));
        composter.MatterStored.Should().Be(925);
    }

    [TestCase("925.8", 925.8)]
    [TestCase("154,600", 154_600)]
    [TestCase("250k", 250_000)]
    [TestCase("1.5M", 1_500_000)]
    [TestCase(" 3,928.1 ", 3928.1)]
    public void ParseAmount_ReadsGroupedDecimalAndSuffixedNumbers(string text, double expected)
        => ComposterParser.ParseAmount(text).Should().Be(expected);

    [TestCase("")]
    [TestCase(",")]
    [TestCase(null)]
    [TestCase("abc")]
    public void ParseAmount_RejectsOtherText(string text) => ComposterParser.ParseAmount(text).Should().BeNull();
}
