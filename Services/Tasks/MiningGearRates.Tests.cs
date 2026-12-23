using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services.Gear;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Regression (player report 2026-12-22): Amber Mining showed 47M/h "players with similar stats" to a miner who makes at most
/// 20M/h, the same as to the best geared ones. Gear, stats and the published model are the production values of that day.
/// </summary>
public class MiningGearRatesTests
{
    private const string Amber = "Amber Mining";
    private const double BucketRate = 47_000_000;
    private const double TypicalRate = 8_141_843;
    private static readonly Dictionary<string, double> Prices = new() { ["FINE_AMBER_GEM"] = 32_000 };

    private static readonly MeasuredTaskGear Model = new(Amber, GearModifierTable.MiningGem, DateTime.UtcNow, new GearScoreFormulaInfo(), null,
        new GearLateGame { ScoreFrom = 2000, CoinsPerHour = 54_788_040 }, new GearRateCurve
        {
            Points = [Point(10, 170, 5_387_209), Point(25, 430, 6_273_427), Point(50, 750, TypicalRate), Point(75, 1500, 15_941_850), Point(90, 2000, 15_941_850)]
        }, [], null, []);

    private static GearCurvePoint Point(int percentile, double score, double rate) => new() { ScorePercentile = percentile, Score = score, CoinsPerHour = rate };

    private static GearPiece Piece(string tag, string type, params (string Stat, double Value)[] stats)
        => new() { Tag = tag, ItemType = type, Stats = stats.ToDictionary(s => s.Stat, s => s.Value) };

    /// <summary>The reporting player: Divan armor, a Titanium Drill and an unused Gemstone Gauntlet (full marks in the bucket score).</summary>
    private static StateObject Miner(double extraFortunePerPiece = 0, string armor = "DIVAN")
    {
        var now = DateTime.UtcNow;
        var gear = new GearSnapshot
        {
            ArmorAt = now, ToolAt = now, PetAt = now,
            Pet = new GearPet { Type = "GLACITE_GOLEM", Tier = "LEGENDARY", Level = 100, Stats = new() { ["Mining Speed"] = 150, ["Mining Fortune"] = 10 } },
            ToolCandidates =
            [
                Piece("TITANIUM_DRILL_4", "DRILL", ("Breaking Power", 9), ("Mining Speed", 1860), ("Pristine", 4.5), ("Mining Fortune", 235), ("Gemstone Fortune", 50)),
                Piece("GEMSTONE_GAUNTLET", "GAUNTLET", ("Breaking Power", 8), ("Mining Speed", 800))
            ]
        };
        foreach (var slot in GearSnapshot.ArmorSlots)
            gear.Slots[slot] = armor == "DIVAN"
                ? Piece($"DIVAN_{slot.ToUpperInvariant()}", slot.ToUpperInvariant(), ("Mining Speed", 290), ("Pristine", 2), ("Mining Fortune", 156 + extraFortunePerPiece))
                : Piece($"{armor}_{slot.ToUpperInvariant()}", slot.ToUpperInvariant(), ("Strength", 40), ("Crit Damage", 30));
        var state = new StateObject { Inventory = [new Item { Tag = "GEMSTONE_GAUNTLET" }] };
        state.McInfo.Uuid = Guid.NewGuid();
        state.ExtractedInfo.CurrentGear = gear;
        state.ExtractedInfo.HeartOfTheMountain = new() { Tier = 7 };
        state.ExtractedInfo.PlayerStats = new() { ["Mining Speed"] = 7310, ["Mining Spread"] = 186 };
        return state;
    }

    private static async Task<TaskEstimate> Estimate(StateObject state, MiningGearRates rates, Dictionary<string, double>? prices = null, HashSet<string>? contributors = null, double spentPerHour = 0)
    {
        var registry = new TaskRegistry();
        var session = new Moq.Mock<global::Cassandra.ISession>().Object;
        var aggregates = new TaskAggregateService(session, NullLogger<TaskAggregateService>.Instance);
        const double hours = 10_000; // enough that the formula and the global tier do not matter
        var gems = hours * BucketRate / Prices["FINE_AMBER_GEM"];
        var counts = new Dictionary<string, double> { ["FINE_AMBER_GEM"] = gems };
        if (spentPerHour > 0)
            counts["UMBER_KEY"] = -spentPerHour * hours;
        aggregates.SetSnapshotForTest(new()
        {
            [(Amber, (byte)2)] = new BucketAggregate
            {
                WSeconds = hours * 3600, WPeriods = hours, ItemCounts = counts,
                RefItemValue = hours * BucketRate, ItemRefValue = hours * BucketRate, Contributors = contributors ?? ["a", "b", "c"]
            }
        });
        var estimator = new TaskEstimator(registry, aggregates, new StatScoreService(null, NullLogger<StatScoreService>.Instance),
            new TaskActivityService(new Moq.Mock<StackExchange.Redis.IConnectionMultiplexer>().Object, registry, NullLogger<TaskActivityService>.Instance),
            new CoinValueRegistry(session, NullLogger<CoinValueRegistry>.Instance), NullLogger<TaskEstimator>.Instance, gearRates: rates);
        return (await estimator.EstimateAll(state, prices ?? Prices)).Single(e => e.TaskName == Amber);
    }

    private static MiningGearRates Rates => new(task => task == Amber ? Model : null);

    [Test]
    public async Task MidGearedMiner_IsShownTheRateOfTheirGear_NotOfTheBestMiners()
    {
        var estimate = await Estimate(Miner(), Rates);

        estimate.StatBucket.Should().Be(2, "the gauntlet and the speed put them next to the best miners");
        estimate.CoinsPerHour.Should().BeInRange(12_000_000, 20_000_000);
        estimate.Source.Should().Be("stat_bucket");
        estimate.Drops.Sum(d => d.ContributionPerHour).Should().BeApproximately(estimate.CoinsPerHour, estimate.CoinsPerHour * 0.01,
            "the drops explain the rate shown");
    }

    [Test]
    public async Task BestGearedMiner_KeepsTheMeasuredTopRate()
        => (await Estimate(Miner(extraFortunePerPiece: 200), Rates)).CoinsPerHour.Should().BeApproximately(54_788_040, 1);

    /// <summary>Neither rated as a badly geared miner nor shown the best miners' rate, and not labelled as the rate of similar players.</summary>
    [TestCase("POWER_WITHER")]
    [TestCase("IRON")]
    public async Task UnknownMiningGear_IsShownTheTypicalMinersRate(string armor)
    {
        var estimate = await Estimate(Miner(armor: armor), Rates);

        estimate.CoinsPerHour.Should().BeApproximately(TypicalRate, 1);
        estimate.Source.Should().Be("global");
        estimate.Drops.Sum(d => d.ContributionPerHour).Should().BeApproximately(estimate.CoinsPerHour, estimate.CoinsPerHour * 0.01);
    }

    [Test]
    public async Task NoGearSeenYet_IsShownTheTypicalMinersRate()
    {
        var state = Miner();
        state.ExtractedInfo.CurrentGear = null;

        (await Estimate(state, Rates)).CoinsPerHour.Should().BeApproximately(TypicalRate, 1);
    }

    /// <summary>Percentiles with the same rounded score are published once, as the higher one: the median can be the "75" point.</summary>
    [Test]
    public void UnknownMiningGear_MedianMergedIntoAHigherPercentile_StillGetsTheTypicalRate()
    {
        var merged = Model with { Curve = new GearRateCurve { Points = [Point(25, 430, 6_273_427), Point(75, 1100, 9_000_000), Point(90, 2000, 15_941_850)] } };

        new MiningGearRates(_ => merged).For(Amber, Miner(armor: "IRON"), DateTime.UtcNow).Should().Be(new MiningGearRate(9_000_000, false));
    }

    /// <summary>What was spent is scaled like the drops, so the rows still add up to the rate shown.</summary>
    [Test]
    public async Task CostRows_AreScaledWithTheDrops()
    {
        var estimate = await Estimate(Miner(), Rates, new(Prices) { ["UMBER_KEY"] = 1_000_000 }, spentPerHour: 10);

        estimate.Drops.Should().Contain(d => d.ContributionPerHour < 0);
        estimate.Drops.Sum(d => d.ContributionPerHour).Should().BeApproximately(estimate.CoinsPerHour, estimate.CoinsPerHour * 0.01);
    }

    /// <summary>Hardly any hours in the player's own bucket: its rate is mostly the prior, the drops shown must still add up.</summary>
    [Test]
    public async Task SparseBucket_DropsStillAddUpToTheRate()
    {
        var state = Miner();
        state.Inventory = [new Item { Tag = "MITHRIL_PICKAXE" }];
        state.ExtractedInfo.PlayerStats = new() { ["Mining Speed"] = 100 };

        var estimate = await Estimate(state, Rates);

        estimate.StatBucket.Should().BeLessThan(2, "the tracked hours are in bucket 2, 3 is unknown");
        estimate.Drops.Sum(d => d.ContributionPerHour).Should().BeApproximately(estimate.CoinsPerHour, estimate.CoinsPerHour * 0.01);
    }

    [Test]
    public void WithoutAPlayer_TheCommunityRateStays() => Rates.For(Amber, null, DateTime.UtcNow).Should().BeNull();

    [Test]
    public async Task WithoutAModel_TheBucketRateStays()
        => (await Estimate(Miner(), new MiningGearRates(_ => null))).CoinsPerHour.Should().BeApproximately(BucketRate, BucketRate * 0.01);

    /// <summary>The label and tracked hours come from the recent community data, so without it the gear rate would have no visible basis.</summary>
    [Test]
    public async Task WithoutRecentCommunityData_TheGearRateIsNotUsed()
        => (await Estimate(Miner(), Rates, contributors: ["a", "b"])).Source.Should().Be("formula");

    [Test]
    public void OldGear_IsNotUsed()
    {
        var state = Miner();
        Rates.For(Amber, state, DateTime.UtcNow)!.OwnGear.Should().BeTrue();
        Rates.For(Amber, state, DateTime.UtcNow.AddDays(31)).Should().Be(new MiningGearRate(TypicalRate, false));
    }

    /// <summary>The rate must not jump back to the best miners' when the player changes to combat armor before looking up tasks.</summary>
    [Test]
    public async Task ChangingToCombatArmor_KeepsTheRateOfTheMiningGear()
    {
        var state = Miner();
        var mining = await Estimate(state, Rates);
        MiningGearRates.Remember(state.ExtractedInfo);
        state.ExtractedInfo.CurrentGear = Miner(armor: "POWER_WITHER").ExtractedInfo.CurrentGear;
        MiningGearRates.Remember(state.ExtractedInfo);
        state.ExtractedInfo = new ExtractedInfo(state.ExtractedInfo);

        (await Estimate(state, Rates)).CoinsPerHour.Should().BeApproximately(mining.CoinsPerHour, 1);
    }

    /// <summary>The set in the wardrobe is what the player mines in, whatever is worn while looking up tasks.</summary>
    [TestCase("IRON")]
    [TestCase("DIVAN")]
    public async Task BetterArmorInTheWardrobe_IsUsedInsteadOfTheWornOne(string worn)
    {
        var state = Miner(armor: worn);
        state.ExtractedInfo.MiningArmorSets = new() { [1] = [ArmorOf(Miner())], [2] = [ArmorOf(Miner(extraFortunePerPiece: 200))] };

        var estimate = await Estimate(state, Rates);

        estimate.CoinsPerHour.Should().BeApproximately(54_788_040, 1);
        estimate.Source.Should().Be("stat_bucket");
    }

    /// <summary>Armor seen today does not make a drill last seen two months ago the player's tool.</summary>
    [Test]
    public void ArmorInTheWardrobe_DoesNotReviveAnOldTool()
    {
        var state = Miner();
        state.ExtractedInfo.MiningArmorSets = new() { [1] = [ArmorOf(Miner())] };
        state.ExtractedInfo.CurrentGear!.ToolAt = DateTime.UtcNow.AddDays(-60);

        Rates.For(Amber, state, DateTime.UtcNow)!.OwnGear.Should().BeFalse();
    }

    [Test]
    public async Task WeakerArmorInTheWardrobe_DoesNotLowerTheRate()
    {
        var state = Miner(extraFortunePerPiece: 200);
        state.ExtractedInfo.MiningArmorSets = new() { [1] = [ArmorOf(Miner())] };

        (await Estimate(state, Rates)).CoinsPerHour.Should().BeApproximately(54_788_040, 1);
    }

    private static GearSnapshot ArmorOf(StateObject state)
        => new() { ArmorAt = state.ExtractedInfo.CurrentGear!.ArmorAt, Slots = state.ExtractedInfo.CurrentGear.Slots };

    [Test]
    public void MiningGear_SurvivesTheStateSave()
    {
        var info = Miner().ExtractedInfo;
        MiningGearRates.Remember(info);
        info.MiningArmorSets = new() { [2] = [ArmorOf(Miner())] };

        var saved = MessagePack.MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePack.MessagePackSerializer.Serialize(info));

        saved.MiningGear!.Slots.Keys.Should().BeEquivalentTo(GearSnapshot.ArmorSlots);
        saved.MiningGear.ToolCandidates.Should().HaveCount(2);
        new ExtractedInfo(saved).MiningArmorSets![2].Single().Slots.Keys.Should().BeEquivalentTo(GearSnapshot.ArmorSlots);
    }

    /// <summary>The observations hold coins at the prices of their time: half the gem price is half the rate, at the same gems per hour.</summary>
    [Test]
    public async Task GearRate_FollowsThePrices()
    {
        var before = await Estimate(Miner(), Rates);
        var after = await Estimate(Miner(), Rates, new() { ["FINE_AMBER_GEM"] = Prices["FINE_AMBER_GEM"] / 2 });

        after.CoinsPerHour.Should().BeApproximately(before.CoinsPerHour / 2, before.CoinsPerHour * 0.01);
        after.Drops[0].RatePerHour.Should().BeApproximately(before.Drops[0].RatePerHour, before.Drops[0].RatePerHour * 0.01);
    }

    /// <summary>Late stats are harder to get and worth more: the second half of the last step adds more than the first.</summary>
    [Test]
    public void RateAt_GrowsFasterTowardsTheTop_WithoutJumps()
    {
        var steps = MiningGearRates.Steps(Model.Curve!, Model.LateGame);
        double At(double score) => MiningGearRates.RateAt(steps, score)!.Value;

        At(0).Should().Be(5_387_209);
        At(1500).Should().BeApproximately(15_941_850, 1);
        At(1999.9).Should().BeApproximately(54_788_040, 50_000);
        At(5000).Should().Be(54_788_040);
        (At(2000) - At(1750)).Should().BeGreaterThan(At(1750) - At(1500));
    }

    /// <summary>A short, unlucky top cohort (Peridot 2026-12-22: 11.6M/h below the curve's 16.6M/h) never makes better gear worth less.</summary>
    [Test]
    public void Steps_NeverFallWithBetterGear()
    {
        var steps = MiningGearRates.Steps(Model.Curve!, new GearLateGame { ScoreFrom = 2000, CoinsPerHour = 9_000_000 });

        steps.Select(s => s.Rate).Should().BeInAscendingOrder();
        steps[^1].Should().Be((2000, 15_941_850));
    }

    /// <summary>A top cohort widened down to the 75th percentile still only sets the rate of the highest step.</summary>
    [Test]
    public void Steps_WidenedTopCohort_DoesNotLiftPlayersBelowTheTop()
    {
        var steps = MiningGearRates.Steps(Model.Curve!, new GearLateGame { ScoreFrom = 1500, Widened = true, CoinsPerHour = 40_000_000 });

        MiningGearRates.RateAt(steps, 1500).Should().BeApproximately(15_941_850, 1);
        MiningGearRates.RateAt(steps, 2000).Should().Be(40_000_000);
    }
}
