using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.InvestmentFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class CurrentStatResolverTests
{
    private static readonly Guid ProfileId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private static StateObject WithBaseStats(StateObject state, DateTime? at = null, Guid? profile = null)
    {
        state.ExtractedInfo.CurrentProfileId = ProfileId;
        state.ExtractedInfo.BaseStats = new BaseStatsReading
        {
            Stats = new() { [Speed] = 500, [Fortune] = 50, ["Damage"] = 300 },
            At = at ?? Now.AddDays(-1),
            ProfileId = profile ?? ProfileId
        };
        state.ExtractedInfo.CurrentGear = Armor(OldArmor, new() { [Speed] = 100 }).WithDrill();
        return state;
    }

    private static StatReading? Resolve(StateObject state, string task = CoalMining) => CurrentStatResolver.Resolve(Context(state, null), task);

    [Test]
    public void NothingKnown_IsNull_NeverZeros() => Resolve(RecommendationFixtures.State()).Should().BeNull();

    [Test]
    public void TabStats_WhileDoingTheTask_AreUsed_NarrowedToTheCategory()
    {
        var live = Stats(1200);
        live["Damage"] = 999;
        var reading = Resolve(Doing(CoalMining, live))!;

        reading.Source.Should().Be(CurrentStatResolver.Tab);
        reading.Stats.Should().ContainKey(Speed).WhoseValue.Should().Be(1200);
        reading.Stats.Should().NotContainKey("Damage", "combat stats do not drive mining");
        reading.SeenAt.Should().Be(Now.AddMinutes(-2));
    }

    [Test]
    public void TabStats_OfAnotherTask_AreIgnored()
        => Resolve(Doing("Wheat Farming", Stats(1200))).Should().BeNull("the tab shows the held tool of the other task");

    [Test]
    public void OldTabStats_AreIgnored()
    {
        var state = Doing(CoalMining, Stats(1200));
        state.ExtractedInfo.LiveStatsAt = Now - CurrentStatResolver.TabMaxAge - TimeSpan.FromMinutes(1);

        Resolve(state).Should().BeNull();
    }

    [Test]
    public void BaseStatsPlusGear_AreUsedWithoutTabStats()
    {
        var reading = Resolve(WithBaseStats(RecommendationFixtures.State()))!;

        reading.Source.Should().Be(CurrentStatResolver.BaseGear);
        reading.Stats[Speed].Should().Be(1200, "500 base, 100 from the helmet and 600 from the drill");
        reading.Stats[Fortune].Should().Be(70, "50 base and 20 from the drill");
        reading.SeenAt.Should().Be(Now.AddDays(-1), "the older of the stats read and the armor read");
    }

    [Test]
    public void ReturningToTheSameProfileKeepsItsBaseStatsWithRefreshedGear()
    {
        var state = WithBaseStats(RecommendationFixtures.State());
        state.DataReceivedAt[Services.ReceivedAtGuard.ProfileSwitch] = Now.AddHours(-2);
        Resolve(state)!.Source.Should().Be(CurrentStatResolver.BaseGear);
        state.DataReceivedAt[Services.ReceivedAtGuard.ProfileSwitch] = Now.AddMinutes(-20);
        Resolve(state).Should().BeNull("the gear now predates the switch");
    }

    [Test]
    public void BaseStats_OfAnotherProfile_AreIgnored()
        => Resolve(WithBaseStats(RecommendationFixtures.State(), profile: Guid.NewGuid())).Should().BeNull();

    [Test]
    public void OldBaseStats_AreIgnored()
        => Resolve(WithBaseStats(RecommendationFixtures.State(), at: Now - CurrentStatResolver.BaseMaxAge - TimeSpan.FromHours(1)))
            .Should().BeNull();

    [Test]
    public void BaseStats_WithoutKnownArmor_AreIgnored()
    {
        var state = WithBaseStats(RecommendationFixtures.State());
        state.ExtractedInfo.CurrentGear = new GearSnapshot();

        Resolve(state).Should().BeNull("the armor's stats would be missing");
    }

    [Test]
    public void BaseStats_WithoutTheTasksTool_AreIgnored()
    {
        // regression: base + armor without the drill gave a far too low speed, and every upgrade looked better than it is
        var state = WithBaseStats(RecommendationFixtures.State());
        state.ExtractedInfo.CurrentGear!.ToolCandidates = [];

        Resolve(state).Should().BeNull();
    }

    [Test]
    public void BaseStats_WithAPetDroppedAsTooOld_AreIgnored()
    {
        var state = WithBaseStats(RecommendationFixtures.State());
        state.ExtractedInfo.CurrentGear!.Pet = new GearPet { Type = "SCATHA", Tier = "LEGENDARY", Level = 100 };
        state.ExtractedInfo.CurrentGear.PetAt = Now.AddDays(-1);

        Resolve(state).Should().BeNull("the pet's stats were taken off the base");
    }

    [Test]
    public void ATabReadingWithoutARequiredStat_FallsBackToTheBaseStats()
    {
        var state = WithBaseStats(Doing(CoalMining, new() { [Fortune] = 300 }));

        CurrentStatResolver.Resolve(Context(state, null), CoalMining, [Speed])!.Source.Should().Be(CurrentStatResolver.BaseGear);
        CurrentStatResolver.Resolve(Context(state, null), CoalMining)!.Source.Should().Be(CurrentStatResolver.Tab);
    }

    [TestCase(true, CurrentStatResolver.Tab)]
    [TestCase(false, CurrentStatResolver.BaseGear)]
    public void ReadingsThatCoverAllRequiredAndPreferredStatsTakePrecedence(bool tabHasPreferred, string expectedSource)
    {
        var live = new Dictionary<string, double> { [Speed] = 1200 };
        if (tabHasPreferred)
            live[Fortune] = 100;
        var state = WithBaseStats(Doing(CoalMining, live));

        CurrentStatResolver.Resolve(Context(state, null), CoalMining, [Speed], [Fortune])!.Source.Should().Be(expectedSource);
    }

    [Test]
    public void PartialPreferredCoverageKeepsTheTabReading()
    {
        var state = WithBaseStats(Doing(CoalMining, new() { [Speed] = 1200 }));

        CurrentStatResolver.Resolve(Context(state, null), CoalMining, [Speed], [Fortune, GemFortune])!.Source
            .Should().Be(CurrentStatResolver.Tab);
    }

    [Test]
    public void PreferredCoverageCannotDisplaceRequiredCoverage()
    {
        var state = WithBaseStats(Doing(CoalMining, new() { [Speed] = 1200, [GemFortune] = 10 }));

        CurrentStatResolver.Resolve(Context(state, null), CoalMining, [Speed, GemFortune], [Fortune])!.Source
            .Should().Be(CurrentStatResolver.Tab);
    }

    [Test]
    public void ReadingsFromBeforeTheFirstLogin_AreIgnored()
    {
        var state = WithBaseStats(Doing(CoalMining, Stats(1200)));
        state.AuthenticatedSince = Now.AddMinutes(-1);

        Resolve(state).Should().BeNull("an anonymous session may have written them");
    }
}
