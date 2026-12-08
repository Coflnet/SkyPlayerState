using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The Catacombs per run view (batch 4 audit, item 7): measured runs per hour, net per run and the "open only profitable
/// chests" estimate.
/// </summary>
public class DungeonRunLinesTests
{
    private const long Bedrock = 2_000_000;

    private static TaskDropRate Drop(string tag, double rate, double price)
        => new() { ItemTag = tag, RatePerHour = rate, PriceEach = price, ContributionPerHour = rate * price };

    /// <summary>An M7 like hour: 12 runs, 18.7M of chest costs, a Recombobulator and Handle as reasons to buy a chest.</summary>
    private static TaskEstimate M7Like(double? runs = 12, double? paidChests = null) => new()
    {
        TaskName = "M7",
        CoinsPerHour = 19_000_000,
        RunsPerHour = runs,
        PaidChestsPerHour = paidChests,
        Drops =
        [
            Drop("RECOMBOBULATOR_3000", 0.6, 11_000_000),
            Drop("NECRON_HANDLE", 0.012, 420_000_000),
            Drop("ESSENCE_WITHER", 400, 2_500),
            Drop("FUMING_POTATO_BOOK", 0.6, 1_500_000),
            new() { ItemTag = PseudoItems.DUNGEON_CHEST_COST, RatePerHour = -18_700_000, PriceEach = 1, ContributionPerHour = -18_700_000 },
            new() { ItemTag = "KISMET_FEATHER", RatePerHour = -2.7, PriceEach = 1_370_000, ContributionPerHour = -3_700_000 }
        ]
    };

    [Test]
    public void PerRun_ShowsTheNetAndChestCostPerMeasuredRun()
    {
        var line = DungeonRunLines.PerRun(M7Like(paidChests: 13.2), 12);

        line.Key.Should().Be("per_run");
        line.CoinsPerHour.Should().Be(19_000_000);
        line.Note.Should().Be($"Per run: {SimpleTaskFormatProvider.FormatPriceShort(19_000_000 / 12.0)} net at 12 runs/h measured, after "
            + $"{SimpleTaskFormatProvider.FormatPriceShort(18_700_000 / 12.0)} of chest costs (1.1 paid chests) per run");
    }

    [Test]
    public void Lines_NeedAPlausibleMeasuredRunRate()
    {
        DungeonRunLines.For(M7Like(runs: null), Bedrock).Should().BeEmpty("no run counter data");
        DungeonRunLines.For(M7Like(runs: 0.4), Bedrock).Should().BeEmpty("hours folded before the counter was kept lack their runs");
        DungeonRunLines.For(M7Like(runs: 2), Bedrock).Should().BeEmpty("9.35M of chest costs per run: most runs were not counted");
        DungeonRunLines.For(M7Like(), Bedrock).Select(l => l.Key).Should().Equal("per_run", "profitable_chests");
        DungeonRunLines.For(M7Like(), 0).Select(l => l.Key).Should().Equal(["per_run"], "no base cost for the floor");
    }

    [Test]
    public void ProfitableChests_WithoutCountedChests_SkipsTheShareTheSpendAllowsWithoutAReason()
    {
        var model = DungeonRunLines.EstimateProfitableChests(M7Like(), 12, Bedrock);

        // q = 18.7M / (12 runs * 2M), P = (0.6 + 0.012) / 12, other loot 1.9M/h spread over the bought chests
        var paidShare = 18_700_000 / (12.0 * Bedrock);
        var otherLoot = 1_900_000 / 12.0 / paidShare;
        var skipped = paidShare - 0.612 / 12;
        model.PaidShare.Should().BeApproximately(paidShare, 1e-9);
        model.SkippedShare.Should().BeApproximately(skipped, 1e-9);
        model.OtherLootPerChest.Should().BeApproximately(otherLoot, 1e-3);
        model.CoinsPerHour.Should().BeApproximately(19_000_000 + 12 * skipped * (Bedrock - otherLoot), 1);
        model.Items.Should().Equal("NECRON_HANDLE", "RECOMBOBULATOR_3000");
    }

    [Test]
    public void ProfitableChests_UsesTheCountedPaidChestsWhenKnown()
    {
        var model = DungeonRunLines.EstimateProfitableChests(M7Like(paidChests: 6), 12, Bedrock);

        model.PaidShare.Should().Be(0.5);
        var otherLoot = 1_900_000 / 12.0 / 0.5;
        model.CoinsPerHour.Should().BeApproximately(19_000_000 + 12 * (0.5 - 0.051) * (Bedrock - otherLoot), 1);
    }

    [Test]
    public void ProfitableChests_SavesNothingWhenTheOtherLootPaysTheChest()
    {
        var estimate = M7Like(paidChests: 12);
        estimate.Drops.Add(Drop("ENCHANTMENT_ULTIMATE_WISE_1", 12, 1_900_000));

        DungeonRunLines.EstimateProfitableChests(estimate, 12, Bedrock).Should().BeNull("there is nothing to skip");
    }

    [Test]
    public void ProfitableChests_SavingIsSaturatedLikeTheHeadline()
    {
        var plain = DungeonRunLines.EstimateProfitableChests(M7Like(), 12, Bedrock);
        var crowded = M7Like();
        crowded.RawCoinsPerHour = 19_000_000 / 0.9;

        var model = DungeonRunLines.EstimateProfitableChests(crowded, 12, Bedrock);

        (model.CoinsPerHour - 19_000_000).Should().BeApproximately(0.9 * (plain.CoinsPerHour - 19_000_000), 1);
    }

    [Test]
    public void PerRun_WithoutChestCosts_LeavesThemOut()
    {
        var estimate = M7Like();
        estimate.Drops.RemoveAll(d => d.ItemTag == PseudoItems.DUNGEON_CHEST_COST);

        DungeonRunLines.PerRun(estimate, 12).Note.Should().Be($"Per run: {SimpleTaskFormatProvider.FormatPriceShort(19_000_000 / 12.0)} net at 12 runs/h measured");
    }

    [Test]
    public void ProfitableChests_NeedsAChestCost()
    {
        var estimate = M7Like();
        estimate.Drops.RemoveAll(d => d.ItemTag == PseudoItems.DUNGEON_CHEST_COST);

        DungeonRunLines.EstimateProfitableChests(estimate, 12, Bedrock).Should().BeNull();
    }

    [Test]
    public void PaidShare_IsAtMostOneChestPerRun()
    {
        DungeonRunLines.PaidShare(15, 0, 12, Bedrock).Should().Be(1, "a key's second chest is not modelled");
        DungeonRunLines.PaidShare(null, 60_000_000, 12, Bedrock).Should().Be(1);
        DungeonRunLines.PaidShare(null, 12_000_000, 12, Bedrock).Should().Be(0.5);
        DungeonRunLines.PaidShare(6, 12_000_000, 12, Bedrock).Should().Be(0.5, "6 counted chests at 2M each");
        DungeonRunLines.PaidShare(1, 12_000_000, 12, Bedrock).Should().Be(0.5, "12M for one counted chest: the count misses chests");
    }

    [Test]
    public void ProfitableChestsLine_ComparesWithTheObservedRate()
    {
        var line = DungeonRunLines.For(M7Like(), Bedrock).Single(l => l.Key == "profitable_chests");

        line.Label.Should().Be("Only profitable chests");
        line.Note.Should().StartWith($"Opening only profitable chests: ~{SimpleTaskFormatProvider.FormatPriceShort(line.CoinsPerHour)}/h at this run pace (observed "
            + $"{SimpleTaskFormatProvider.FormatPriceShort(19_000_000)}/h).");
        line.Note.Should().Contain("73% of runs").And.Contain("item surcharges");
    }

    [Test]
    public void Notes_AreCultureInvariant()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            // a decimal comma culture that also exists with invariant globalization (DOTNET_SYSTEM_GLOBALIZATION_INVARIANT)
            var comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            comma.NumberFormat.NumberGroupSeparator = ".";
            CultureInfo.CurrentCulture = comma;
            var lines = DungeonRunLines.For(M7Like(runs: 11.5, paidChests: 13.2), Bedrock).ToList();

            lines[0].Note.Should().Contain("11.5 runs/h").And.Contain("(1.15 paid chests)");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [TestCase("M1", 2_000_000)]
    [TestCase("M7", 2_000_000)]
    [TestCase("F5", 2_000_000)]
    [TestCase("F7", 2_000_000)]
    [TestCase("F4", 1_000_000)]
    [TestCase("F3", 1_000_000)]
    [TestCase("F2", 500_000)]
    [TestCase("F1", 250_000)]
    [TestCase(null, 0)]
    [TestCase("E", 0)]
    [TestCase("F8", 0)]
    public void TopChestBaseCost_IsBedrockFromFloorFiveAndOnMasterFloors(string floor, long expected)
        => DungeonRewardChestParser.TopChestBaseCost(floor).Should().Be(expected);

    [Test]
    public void CounterRate_IsTheMagnitudePerHour_OnceEnoughWereCounted()
    {
        var counts = new Dictionary<string, double> { [PseudoItems.DUNGEON_RUN] = 24, [PseudoItems.DUNGEON_PAID_CHEST] = -26 };

        TaskEstimator.CounterRate(PseudoItems.DUNGEON_RUN, counts, 7200, TaskEstimator.MinCountedRuns).Should().Be(12);
        TaskEstimator.CounterRate(PseudoItems.DUNGEON_PAID_CHEST, counts, 7200, 0).Should().Be(13);
        TaskEstimator.CounterRate(null, counts, 7200, 0).Should().BeNull();
        TaskEstimator.CounterRate(PseudoItems.DUNGEON_RUN, counts, 0, 0).Should().BeNull();
        TaskEstimator.CounterRate(PseudoItems.DUNGEON_RUN, new() { [PseudoItems.DUNGEON_RUN] = 3 }, 7200, TaskEstimator.MinCountedRuns)
            .Should().BeNull("three runs are no pace");
        TaskEstimator.CounterRate(PseudoItems.DUNGEON_PAID_CHEST, new() { ["ESSENCE_WITHER"] = 3 }, 7200, 0).Should().BeNull();
    }

    /// <summary>
    /// Regression: DUNGEON_RUN is worth 0 coins, so a busy floor's day row (more than 20 item types) trimmed it away and no
    /// run rate could be measured.
    /// </summary>
    [Test]
    public void RowTrimming_KeepsTheRunCounter()
    {
        var counts = Enumerable.Range(0, 30).ToDictionary(i => $"BOOK_{i}", _ => 5.0);
        counts[PseudoItems.DUNGEON_RUN] = 40;
        counts[PseudoItems.DUNGEON_PAID_CHEST] = -38;
        var row = new TaskBucketAggregateRow
        {
            ItemCounts = counts,
            ItemRefValues = counts.Keys.ToDictionary(tag => tag, tag => PseudoItems.IsPseudo(tag) ? 0 : 1e6)
        };

        TaskAggregateService.MergeIntoRow(row, null, TaskAggregateService.RowItemLimit, TrimRules.For(new M7Task()));

        row.ItemCounts.Should().ContainKey(PseudoItems.DUNGEON_RUN).WhoseValue.Should().Be(40);
        row.ItemCounts.Should().ContainKey(PseudoItems.DUNGEON_PAID_CHEST);
        row.ItemCounts.Keys.Count(k => !PseudoItems.IsPseudo(k)).Should().Be(TaskAggregateService.RowItemLimit - 1);
    }

    [Test]
    public void LegacyRowTrimming_KeepsTheRunCounter()
    {
        var counts = Enumerable.Range(0, 30).ToDictionary(i => $"BOOK_{i}", _ => 50.0);
        counts[PseudoItems.DUNGEON_RUN] = 4;
        var row = new TaskBucketAggregateRow { ItemCounts = counts };

        TaskAggregateService.MergeIntoRow(row, null, TaskAggregateService.RowItemLimit, TrimRules.For(new M7Task()));

        row.ItemCounts.Should().ContainKey(PseudoItems.DUNGEON_RUN);
        row.ItemCounts.Should().HaveCount(TaskAggregateService.RowItemLimit);
    }

    [Test]
    public void FloorFold_KeepsThePaidChestCounter()
    {
        var owned = TaskPeriodFolder.FilterOwnedItems(new Dictionary<string, int>
        {
            [PseudoItems.DUNGEON_PAID_CHEST] = -1, [PseudoItems.DUNGEON_RUN] = 1, [PseudoItems.DUNGEON_CHEST_COST] = -2_000_000
        }, new M7Task());

        owned.Should().ContainKey(PseudoItems.DUNGEON_PAID_CHEST).WhoseValue.Should().Be(-1);
        owned.Should().ContainKey(PseudoItems.DUNGEON_RUN);
    }

    /// <summary>The audit's acceptance test: DUNGEON_RUN appears in the published per hour rate of the floor.</summary>
    [Test]
    public async Task CommunityEstimate_PublishesRunsAndPaidChestsPerHour_WithThePerRunLines()
    {
        var registry = new TaskRegistry();
        var session = new Moq.Mock<global::Cassandra.ISession>().Object;
        var aggregates = new TaskAggregateService(session, NullLogger<TaskAggregateService>.Instance);
        aggregates.SetSnapshotForTest(new() { [("M7", (byte)1)] = TenHoursOfM7() });
        var estimator = new TaskEstimator(registry, aggregates, new StatScoreService(null, NullLogger<StatScoreService>.Instance),
            new TaskActivityService(new Moq.Mock<StackExchange.Redis.IConnectionMultiplexer>().Object, registry,
                NullLogger<TaskActivityService>.Instance),
            new CoinValueRegistry(session, NullLogger<CoinValueRegistry>.Instance), NullLogger<TaskEstimator>.Instance);

        var m7 = (await estimator.EstimateCommunity(new() { ["ESSENCE_WITHER"] = 2_500, ["RECOMBOBULATOR_3000"] = 11_000_000 }, default))
            .Single(e => e.TaskName == "M7");

        m7.RunsPerHour.Should().BeApproximately(12, 1e-9);
        m7.PaidChestsPerHour.Should().BeApproximately(11, 1e-9);
        m7.Lines.Select(l => l.Key).Should().Contain("per_run");
        m7.Drops.Should().NotContain(d => d.ItemTag == PseudoItems.DUNGEON_RUN || d.ItemTag == PseudoItems.DUNGEON_PAID_CHEST);
    }

    private static BucketAggregate TenHoursOfM7() => new()
    {
        TaskName = "M7",
        WSeconds = 36_000,
        WPeriods = 120,
        ItemCounts = new()
        {
            ["ESSENCE_WITHER"] = 4_000, ["RECOMBOBULATOR_3000"] = 6, [PseudoItems.DUNGEON_RUN] = 120,
            [PseudoItems.DUNGEON_PAID_CHEST] = -110, [PseudoItems.DUNGEON_CHEST_COST] = -230_000_000
        },
        ItemRefValue = 4_000 * 2_500 + 6 * 11_000_000,
        RefItemValue = 4_000 * 2_500 + 6 * 11_000_000,
        Contributors = Enumerable.Range(0, 14).Select(i => "p" + i).ToHashSet()
    };
}
