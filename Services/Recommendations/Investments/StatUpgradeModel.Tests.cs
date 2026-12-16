using System.Collections.Generic;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Tasks.Gear;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.InvestmentFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The synthetic mining fixture bound to Coal Mining: block strength 600 and the default break tick factor 30, so a block takes
/// round(18000 / speed) ticks, at least 4, and 1 (instamine) above 60 × 600 = 36000 speed.
/// </summary>
public class StatUpgradeModelTests
{
    private const double Rate = 1_000_000;

    private static StatUpgradeModel Mining() => StatUpgradeModel.For(Profile(GearFixtures.Mining, CoalMining), RevenueShares.Unknown)!;

    private static Dictionary<string, double> AtSpeed(double speed) => new() { [Speed] = speed };

    [Test]
    public void NextBreakpoint_IsTheSmallestSpeedThatSavesATick()
    {
        var breakpoint = Mining().NextSpeedBreakpoint(AtSpeed(1000))!.Value;

        breakpoint.Stat.Should().Be(Speed);
        breakpoint.Target.Should().Be(1029, "18000 / 1028 rounds to 18 ticks, 18000 / 1029 to 17");
        breakpoint.Increase.Should().Be(29);
        (breakpoint.TicksNow, breakpoint.TicksThen).Should().Be((18, 17));
    }

    [Test]
    public void SpeedBetweenBreakpoints_IsWorthExactlyNothing()
    {
        var model = Mining();

        model.Gain(Rate, AtSpeed(1000), AtSpeed(1020)).Should().Be(0);
        model.Gain(Rate, AtSpeed(1000), AtSpeed(1028)).Should().Be(0, "one below the breakpoint still takes 18 ticks");
    }

    [Test]
    public void ReachingTheBreakpoint_IsWorthTheTickSaving()
        => Mining().Gain(Rate, AtSpeed(1000), AtSpeed(1029)).Should().BeApproximately(Rate * (18.0 / 17 - 1), 1e-6);

    [Test]
    public void AtTheTickFloor_TheNextBreakpointIsInstamining()
    {
        var breakpoint = Mining().NextSpeedBreakpoint(AtSpeed(5000))!.Value;

        breakpoint.Target.Should().Be(36001);
        (breakpoint.TicksNow, breakpoint.TicksThen).Should().Be((4, 1));
    }

    [Test]
    public void ACapOnAnotherStat_KeepsTheBreakpoint()
    {
        // regression: a missing cap entry was read as a cap of 0 and the breakpoint vanished
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        profile["statCaps"] = new System.Text.Json.Nodes.JsonObject { [Fortune] = 500 };
        var model = StatUpgradeModel.For(Profile(profile.ToJsonString(), CoalMining), RevenueShares.Unknown)!;

        model.NextSpeedBreakpoint(AtSpeed(1000))!.Value.Target.Should().Be(1029);
    }

    [Test]
    public void ASpeedCapBelowTheBreakpoint_HasNone()
    {
        var profile = GearFixtures.Mutable(GearFixtures.Mining);
        profile["statCaps"] = new System.Text.Json.Nodes.JsonObject { ["mining speed"] = 1010 };
        var model = StatUpgradeModel.For(Profile(profile.ToJsonString(), CoalMining), RevenueShares.Unknown)!;

        model.NextSpeedBreakpoint(AtSpeed(1000)).Should().BeNull();
    }

    [Test]
    public void Instamining_HasNoNextBreakpoint() => Mining().NextSpeedBreakpoint(AtSpeed(40_000)).Should().BeNull();

    [Test]
    public void UnknownSpeed_HasNoBreakpoint() => Mining().NextSpeedBreakpoint(new Dictionary<string, double>()).Should().BeNull();

    [Test]
    public void FortuneModel_ValuesFortune_AndHasNoSpeedBreakpoint()
    {
        var model = StatUpgradeModel.For(Profile(GearFixtures.Fortune, "Wheat Farming"), RevenueShares.Unknown)!;
        var current = new Dictionary<string, double> { ["Farming Fortune"] = 100 };
        var after = new Dictionary<string, double> { ["Farming Fortune"] = 200 };

        model.PrimaryStats.Should().Equal("Farming Fortune");
        model.Gain(Rate, current, after).Should().BeGreaterThan(0);
        model.NextSpeedBreakpoint(current).Should().BeNull();
    }

    [Test]
    public void FarmingCaps_ApplyToEachStatBeforeAddingCropFortune()
    {
        var profile = Profile(GearFixtures.Fortune, "Wheat Farming");
        var capped = profile.Profile with { StatCaps = new() { ["Farming Fortune"] = 150, ["Wheat Fortune"] = 60 } };
        var model = StatUpgradeModel.For(profile with { Profile = capped }, RevenueShares.Unknown)!;
        var current = new Dictionary<string, double> { ["Farming Fortune"] = 100, ["Wheat Fortune"] = 50 };
        var after = new Dictionary<string, double> { ["Farming Fortune"] = 200, ["Wheat Fortune"] = 75 };

        model.Gain(Rate, current, after).Should().BeApproximately(Rate * 60 / 250, 1);
    }

    [Test]
    public void FishingModel_NeedsBothStats_AndRespectsTheStatCap()
    {
        var model = StatUpgradeModel.For(Profile(GearFixtures.Fishing, "Water Fishing"), RevenueShares.Unknown)!;
        var current = new Dictionary<string, double> { ["Fishing Speed"] = 150, ["Sea Creature Chance"] = 20 };
        var after = new Dictionary<string, double> { ["Fishing Speed"] = 200, ["Sea Creature Chance"] = 20 };

        model.PrimaryStats.Should().BeEquivalentTo("Fishing Speed", "Sea Creature Chance");
        model.Gain(Rate, current, after).Should().Be(0, "fishing speed is capped at 150 in the fixture");
    }

    [Test]
    public void StatIndependentModels_AreNotModelled()
    {
        StatUpgradeModel.For(Profile(GearFixtures.RunTime, "F7"), RevenueShares.Unknown).Should().BeNull();
        StatUpgradeModel.For(Profile(GearFixtures.Fixed, "Diana"), RevenueShares.Unknown).Should().BeNull();
    }

    [Test]
    public void RareRevenue_ScalesWithTheTickSavingToo()
    {
        // all revenue rare; Magic Find (the fixture's rare stat) is unknown on both sides and cancels out
        var model = StatUpgradeModel.For(Profile(GearFixtures.Mining, CoalMining), new RevenueShares(0, 1, 0, true))!;

        model.Gain(Rate, AtSpeed(1000), AtSpeed(1029)).Should().BeApproximately(Rate * (18.0 / 17 - 1), 1e-6,
            "rare drops come per block too, so they scale with the tick saving");
    }
}
