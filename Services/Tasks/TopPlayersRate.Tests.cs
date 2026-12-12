using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The "top players" figure: the pooled headline (sum of coins over sum of hours) did not represent endgame players.
/// Crimson Fishing pooled ~4.4M/h while the top 5% of players with at least an hour made ~20M/h.
/// </summary>
public class TopPlayersRateTests
{
    /// <summary>An aggregate whose players each played <paramref name="hours"/> at the given rates.</summary>
    internal static BucketAggregate WithPlayers(IEnumerable<double> rates, double hours = 2, string prefix = "p")
    {
        var agg = new BucketAggregate();
        foreach (var (rate, i) in rates.Select((r, i) => (r, i)))
            AddPlayer(agg, $"{prefix}{i}", hours, rate);
        return agg;
    }

    internal static void AddPlayer(BucketAggregate agg, string player, double hours, double rate)
    {
        agg.PlayerSeconds[player] = hours * 3600;
        agg.PlayerCoins[player] = hours * rate;
        agg.WSeconds += hours * 3600;
        agg.Contributors.Add(player);
    }

    [TestCase(new double[] { 1, 2, 3, 4, 5 }, 0.95, 4.8)]
    [TestCase(new double[] { 5, 1, 4, 2, 3 }, 0.95, 4.8)]
    [TestCase(new double[] { 1, 2, 3, 4 }, 0.5, 2.5)]
    [TestCase(new double[] { 10, 20 }, 0, 10)]
    [TestCase(new double[] { 10, 20 }, 1, 20)]
    [TestCase(new double[] { 7 }, 0.95, 7)]
    public void Percentile_InterpolatesLinearlyBetweenRanks(double[] values, double p, double expected)
        => TopPlayersRate.Percentile(values, p).Should().BeApproximately(expected, 1e-9);

    [Test]
    public void Percentile_OfNothing_IsNaN() => double.IsNaN(TopPlayersRate.Percentile([], 0.95)).Should().BeTrue();

    [Test]
    public void Spread_IsTheTopPercentileOverThePooledRateOfTheEligiblePlayers()
    {
        // 17 players at 1M/h, one at 11M/h and two at 21M/h: pooled (17 + 11 + 42) / 20 = 3.5M/h,
        // p95 at rank 0.95 * 19 = 18.05 of the sorted rates = 21M/h
        var agg = WithPlayers(Enumerable.Repeat(1e6, 17).Append(11e6).Append(21e6).Append(21e6));

        var spread = TopPlayersRate.SpreadOf(agg);

        spread.SampleSize.Should().Be(20);
        spread.Offset.Should().BeApproximately(21e6 - 3.5e6, 1e-6);
    }

    [Test]
    public void PooledRate_WeighsPlayersByTheirHours()
    {
        // ten players at 4M/h for 1h, ten at 1M/h for 9h: pooled (40 + 90) / 100 = 1.3M/h; p95 = 4M/h
        var agg = WithPlayers(Enumerable.Repeat(4e6, 10), 1, "short");
        foreach (var i in Enumerable.Range(0, 10))
            AddPlayer(agg, $"long{i}", 9, 1e6);

        TopPlayersRate.SpreadOf(agg).Offset.Should().BeApproximately(4e6 - 1.3e6, 1e-6);
    }

    [Test]
    public void FewerThan20EligiblePlayers_GiveNoSpread()
    {
        var agg = WithPlayers(Enumerable.Range(1, TopPlayersRate.MinPlayers - 1).Select(i => i * 1e6));

        TopPlayersRate.SpreadOf(agg).Should().BeNull();

        AddPlayer(agg, "twentieth", 1, 50e6);
        TopPlayersRate.SpreadOf(agg).SampleSize.Should().Be(TopPlayersRate.MinPlayers);
    }

    [Test]
    public void PlayersBelowOneHour_DoNotCount()
    {
        var agg = WithPlayers(Enumerable.Repeat(1e6, TopPlayersRate.MinPlayers - 1));
        foreach (var i in Enumerable.Range(0, 30))
            AddPlayer(agg, $"lucky{i}", 0.99, 100e6);

        TopPlayersRate.SpreadOf(agg).Should().BeNull("19 players have an hour, the 30 lucky ones only 59 minutes");

        AddPlayer(agg, "exactlyOneHour", TopPlayersRate.MinPlayerHours, 1e6);
        var spread = TopPlayersRate.SpreadOf(agg);
        spread.SampleSize.Should().Be(20);
        spread.Offset.Should().BeApproximately(0, 1e-6, "the lucky short players stay out of the percentile and the pool");
    }

    [Test]
    public void NoPositivePooledRate_GivesNoSpread()
    {
        var losses = WithPlayers(Enumerable.Repeat(-1e6, 25).Append(5e6));

        TopPlayersRate.SpreadOf(losses).Should().BeNull();
        TopPlayersRate.SpreadOf(WithPlayers(Enumerable.Repeat(0.0, 25))).Should().BeNull();
    }

    [Test]
    public void AggregateWithoutPlayerData_GivesNoFigure()
    {
        // rows written before the per player maps existed: time and players, but no per player totals
        var legacy = new BucketAggregate { WSeconds = 500 * 3600, Contributors = Enumerable.Range(0, 50).Select(i => $"p{i}").ToHashSet() };

        TopPlayersRate.FigureOf(TopPlayersRate.SpreadOf(legacy), 4e6, 4e6).Should().Be(TopPlayersRate.Figure.None);
        TopPlayersRate.FigureOf(TopPlayersRate.SpreadOf(null), 4e6, 4e6).Should().Be(TopPlayersRate.Figure.None);
    }

    [Test]
    public void Figure_IsNull_WhenNotAboveTheHeadline()
    {
        // every player makes the same: the top players make the headline, nothing to add
        var uniform = WithPlayers(Enumerable.Repeat(3e6, 30));

        TopPlayersRate.FigureOf(TopPlayersRate.SpreadOf(uniform), 3e6, 3e6).Should().Be(TopPlayersRate.Figure.None);
        // a stat bucket headline above what the community's top players make
        TopPlayersRate.FigureOf(TopPlayersRate.SpreadOf(CrimsonLikeAggregate()), 2e6, 50e6)
            .Should().Be(TopPlayersRate.Figure.None);
    }

    /// <summary>
    /// Regression (review): a ratio amplified the gap between the community rate and the players' pooled rate. On a cost
    /// heavy task whose pooled rate is close to 0 (Garden Visitors, Kuudra chests, recipe tasks) 1.2M/h over 33k/h is 36x,
    /// so a 0.5M/h headline showed "top players 18M/h" for a true ~1.7M/h.
    /// </summary>
    [Test]
    public void PooledRateNearZero_DoesNotBlowUpTheFigure()
    {
        // 25 players lose 0.2M/h, 5 make 1.2M/h: pooled (-5 + 6) / 30 = 33k/h, p95 = 1.2M/h
        var agg = WithPlayers(Enumerable.Repeat(-0.2e6, 25).Concat(Enumerable.Repeat(1.2e6, 5)));
        var pooled = 1e6 / 30;

        var figure = TopPlayersRate.FigureOf(TopPlayersRate.SpreadOf(agg), 0.5e6, 0.5e6);

        figure.CoinsPerHour.Should().BeApproximately(0.5e6 + (1.2e6 - pooled), 1e-3);
        figure.CoinsPerHour.Should().BeLessThan(2e6, "a ratio would have given 0.5M * 36 = 18M");
        figure.SampleSize.Should().Be(30);
    }

    [Test]
    public void Figure_IsNull_ForANonPositiveCommunityRate()
        => TopPlayersRate.FigureOf(TopPlayersRate.SpreadOf(CrimsonLikeAggregate()), 0, -1)
            .Should().Be(TopPlayersRate.Figure.None);

    [TestCase("formula")]
    [TestCase("personal")]
    public void TopPlayersFigure_IsNull_WithoutACommunityHeadline(string source)
        => TaskEstimator.TopPlayersFigure(source, TopPlayersRate.SpreadOf(CrimsonLikeAggregate()), 4e6, 4e6).Should().Be(TopPlayersRate.Figure.None);

    [TestCase("global")]
    [TestCase("stat_bucket")]
    public void TopPlayersFigure_ScalesTheCommunityRate(string source)
    {
        var figure = TaskEstimator.TopPlayersFigure(source, TopPlayersRate.SpreadOf(CrimsonLikeAggregate()), 4e6, 4e6);

        figure.CoinsPerHour.Should().BeApproximately(4e6 + CrimsonOffset, 1e-3);
        figure.SampleSize.Should().Be(60);
    }

    // ── Crimson Fishing like distribution (production, 7 days, players with at least 1h) ──

    /// <summary>p95 at rank 0.95 * 59 = 56.05: 19M + 0.05 * (29M - 19M).</summary>
    private const double CrimsonP95 = 19.5e6;
    /// <summary>(40 * 1M + 10 * 4M + 6 * 8M + 19M + 29M + 33M + 37M) / 60 players of 2h each.</summary>
    private const double CrimsonPooled = 246e6 / 60;
    private const double CrimsonOffset = CrimsonP95 - CrimsonPooled;

    /// <summary>
    /// 60 players of 2h: median 1M/h, p90 8M/h, p95 19.5M/h, max 37M/h (Fishing 50 accounts farming Lord Jawbus), plus
    /// three lucky players with a Jawbus in half an hour, who must not count.
    /// </summary>
    internal static BucketAggregate CrimsonLikeAggregate()
    {
        var rates = Enumerable.Repeat(1e6, 40).Concat(Enumerable.Repeat(4e6, 10)).Concat(Enumerable.Repeat(8e6, 6))
            .Concat([19e6, 29e6, 33e6, 37e6]);
        var agg = WithPlayers(rates);
        foreach (var i in Enumerable.Range(0, 3))
            AddPlayer(agg, $"lucky{i}", 0.5, 100e6);
        return agg;
    }

    [Test]
    public void CrimsonLikeDistribution_MatchesTheMeasuredPercentiles()
    {
        var rates = TopPlayersRate.EligiblePlayers(CrimsonLikeAggregate()).Select(p => p.Coins / p.Hours).ToList();

        TopPlayersRate.Percentile(rates, 0.5).Should().Be(1e6);
        TopPlayersRate.Percentile(rates, 0.9).Should().Be(8e6);
        TopPlayersRate.Percentile(rates, 0.95).Should().BeApproximately(CrimsonP95, 1e-3);
        rates.Max().Should().Be(37e6);
    }

    [Test]
    public async Task CommunityEstimate_AddsTheP95OffsetToTheHeadline()
    {
        var agg = CrimsonLikeAggregate();
        agg.WPeriods = 200;
        agg.ItemCounts["MAGMA_FISH"] = agg.WSeconds / 3600 * 1000;
        var estimator = MakeEstimator(new() { [(CrimsonTask, (byte)1)] = agg });

        var crimson = (await estimator.EstimateCommunity(CrimsonPrices, default)).Single(e => e.TaskName == CrimsonTask);

        crimson.Source.Should().Be("global");
        crimson.CoinsPerHour.Should().BeGreaterThan(0);
        crimson.TopPlayersCoinsPerHour.Should().BeApproximately(crimson.CoinsPerHour + CrimsonOffset, 1e-3);
        crimson.TopPlayersSampleSize.Should().Be(60);
    }

    [Test]
    public async Task CommunityEstimate_WithoutEnoughPlayers_HasNoFigure()
    {
        var agg = WithPlayers(Enumerable.Range(1, 10).Select(i => i * 1e6));
        agg.WPeriods = 50;
        agg.ItemCounts["MAGMA_FISH"] = agg.WSeconds / 3600 * 1000;
        var estimator = MakeEstimator(new() { [(CrimsonTask, (byte)1)] = agg });

        var crimson = (await estimator.EstimateCommunity(CrimsonPrices, default)).Single(e => e.TaskName == CrimsonTask);

        crimson.Source.Should().Be("global");
        crimson.TopPlayersCoinsPerHour.Should().BeNull();
        crimson.TopPlayersSampleSize.Should().BeNull();
    }

    [Test]
    public async Task CommunityEstimate_FollowsANewSnapshot()
    {
        var crowded = CrimsonLikeAggregate();
        crowded.ItemCounts["MAGMA_FISH"] = crowded.WSeconds / 3600 * 1000;
        var thin = WithPlayers(Enumerable.Range(1, 10).Select(i => i * 1e6));
        thin.ItemCounts["MAGMA_FISH"] = thin.WSeconds / 3600 * 1000;
        var aggregates = new TaskAggregateService(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance);
        var estimator = EstimatorOn(aggregates);

        aggregates.SetSnapshotForTest(new() { [(CrimsonTask, (byte)1)] = crowded });
        (await TopPlayersOf(estimator)).Should().NotBeNull();
        aggregates.SetSnapshotForTest(new() { [(CrimsonTask, (byte)1)] = thin });
        (await TopPlayersOf(estimator)).Should().BeNull("the spread of the previous snapshot must not be reused");
    }

    private static async Task<double?> TopPlayersOf(TaskEstimator estimator)
        => (await estimator.EstimateCommunity(CrimsonPrices, default)).Single(e => e.TaskName == CrimsonTask).TopPlayersCoinsPerHour;

    private const string CrimsonTask = "Crimson Fishing";
    private static readonly Dictionary<string, double> CrimsonPrices = new() { ["MAGMA_FISH"] = 4000 };

    private static TaskEstimator MakeEstimator(Dictionary<(string task, byte bucket), BucketAggregate> snapshot)
    {
        var aggregates = new TaskAggregateService(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance);
        aggregates.SetSnapshotForTest(snapshot);
        return EstimatorOn(aggregates);
    }

    private static TaskEstimator EstimatorOn(TaskAggregateService aggregates)
    {
        var registry = new TaskRegistry();
        var session = new Moq.Mock<global::Cassandra.ISession>().Object;
        return new TaskEstimator(registry, aggregates, new StatScoreService(null, NullLogger<StatScoreService>.Instance),
            new TaskActivityService(new Moq.Mock<StackExchange.Redis.IConnectionMultiplexer>().Object, registry,
                NullLogger<TaskActivityService>.Instance),
            new CoinValueRegistry(session, NullLogger<CoinValueRegistry>.Instance), NullLogger<TaskEstimator>.Instance);
    }
}

/// <summary>
/// The per player totals (<see cref="TaskBucketAggregateRow.PlayerSeconds"/>, <see cref="TaskBucketAggregateRow.PlayerCoins"/>)
/// behind the top players figure: written where a folded period adds to the aggregate, merged like the aggregate.
/// </summary>
public class PlayerTotalsTests
{
    private const string Task = "Mithril Mining";

    private static TaskBucketAggregateRow Row(string task, string instance, DateTime day, Dictionary<string, double> seconds,
        Dictionary<string, double> coins) => new()
        {
            TaskName = task, Bucket = 1, InstanceId = instance, DayBucket = day,
            WSeconds = seconds?.Values.Sum() ?? 3600, PlayerSeconds = seconds, PlayerCoins = coins
        };

    /// <summary>
    /// The per player maps are rewritten whole on every flush: frozen they are one cell, not a collection tombstone plus a
    /// few hundred cells in the single day partition.
    /// </summary>
    [Test]
    public void Mapping_DeclaresOnlyThePlayerMapsFrozen()
    {
        // Table.Create needs a connected cluster's serializer, so the mapping itself is checked
        global::Cassandra.Mapping.ITypeDefinition map = TaskAggregateService.BucketMap();
        bool IsFrozen(string property) => map.GetColumnDefinition(typeof(TaskBucketAggregateRow).GetProperty(property))?.IsFrozen ?? false;

        IsFrozen(nameof(TaskBucketAggregateRow.PlayerSeconds)).Should().BeTrue();
        IsFrozen(nameof(TaskBucketAggregateRow.PlayerCoins)).Should().BeTrue();
        IsFrozen(nameof(TaskBucketAggregateRow.UndeclaredPlayerCoins)).Should().BeFalse("the older maps stay as they are");
        TaskAggregateService.FrozenPlayerMapType.Should().Be("frozen<map<text, double>>", "the ALTER of existing tables adds the same type");
    }

    [Test]
    public void AddContribution_AddsThePeriodValueToThePlayer()
    {
        var aggregates = new TaskAggregateService(new Moq.Mock<global::Cassandra.ISession>().Object,
            NullLogger<TaskAggregateService>.Instance);
        aggregates.AddContribution(Task, 1, "a", 1800, new() { ["MITHRIL_ORE"] = 10 }, 5, 1000, 0, null, null, commonCoins: 100);
        aggregates.AddContribution(Task, 1, "a", 900, new(), 0, 0, 0, null, null, commonCoins: -40);
        aggregates.AddContribution(Task, 1, "b", 600, new(), 0, 0, 0, null, null, commonCoins: 7);

        var row = aggregates.PendingRowForTest(Task, 1);

        row.PlayerSeconds.Should().BeEquivalentTo(new Dictionary<string, double> { ["a"] = 2700, ["b"] = 600 });
        row.PlayerCoins.Should().BeEquivalentTo(new Dictionary<string, double> { ["a"] = 100 + 5 + 1000 - 40, ["b"] = 7 });
    }

    [Test]
    public void Backfill_AddsNoPlayerTotals()
    {
        var aggregates = new TaskAggregateService(new Moq.Mock<global::Cassandra.ISession>().Object,
            NullLogger<TaskAggregateService>.Instance);
        aggregates.AddContribution(Task, 3, "backfill:x", 3600, new() { ["MITHRIL_ORE"] = 50 }, 0, 0, 0,
            null, null, TaskAggregateService.BackfillInstanceId);

        var row = aggregates.PendingRowForTest(Task, 3, TaskAggregateService.BackfillInstanceId);

        row.WSeconds.Should().Be(3600);
        row.PlayerSeconds.Should().BeEmpty();
        row.PlayerCoins.Should().BeEmpty();
    }

    [Test]
    public void MergeIntoRow_AddsTheInstancesEarlierRowOfTheDay()
    {
        var row = Row(Task, "i1", DateTime.UtcNow.Date, new() { ["a"] = 100, ["b"] = 50 }, new() { ["a"] = 1000, ["b"] = 10 });
        var existing = Row(Task, "i1", DateTime.UtcNow.Date, new() { ["a"] = 200, ["c"] = 30 }, new() { ["a"] = 3000, ["c"] = -5 });

        TaskAggregateService.MergeIntoRow(row, existing, TaskAggregateService.RowItemLimit);

        row.PlayerSeconds.Should().BeEquivalentTo(new Dictionary<string, double> { ["a"] = 300, ["b"] = 50, ["c"] = 30 });
        row.PlayerCoins.Should().BeEquivalentTo(new Dictionary<string, double> { ["a"] = 4000, ["b"] = 10, ["c"] = -5 });
    }

    [Test]
    public void MergeIntoRow_WithAnEarlierRowFromBeforeTheMaps_KeepsTheNewTotals()
    {
        var row = Row(Task, "i1", DateTime.UtcNow.Date, new() { ["a"] = 100 }, new() { ["a"] = 1000 });
        var legacy = Row(Task, "i1", DateTime.UtcNow.Date, null, null);

        TaskAggregateService.MergeIntoRow(row, legacy, TaskAggregateService.RowItemLimit);

        row.PlayerSeconds.Should().BeEquivalentTo(new Dictionary<string, double> { ["a"] = 100 });
        row.PlayerCoins.Should().BeEquivalentTo(new Dictionary<string, double> { ["a"] = 1000 });
    }

    [Test]
    public void MergeDayRow_AddsInstancesDaysAndTheRetiredTaskName()
    {
        var today = DateTime.UtcNow.Date;
        var merged = new Dictionary<(string, byte), BucketAggregate>();

        TaskAggregateService.MergeDayRow(merged, Row("Crimson Fishing", "i1", today, new() { ["a"] = 3600 }, new() { ["a"] = 1e6 }), 1);
        TaskAggregateService.MergeDayRow(merged, Row("Crimson Fishing", "i2", today, new() { ["a"] = 1800, ["b"] = 7200 }, new() { ["a"] = 5e5, ["b"] = 8e6 }), 1);
        TaskAggregateService.MergeDayRow(merged, Row("Crimson Fishing (Hunting)", "i1", today, new() { ["a"] = 3600 }, new() { ["a"] = 4e6 }), 1);
        TaskAggregateService.MergeDayRow(merged, Row("Crimson Fishing", "i1", today.AddDays(-1), new() { ["b"] = 3600 }, new() { ["b"] = 2e6 }), 0.5);
        TaskAggregateService.MergeDayRow(merged, Row("Crimson Fishing", "i1", today.AddDays(-2), null, null), 0.5);

        merged.Keys.Should().Equal(("Crimson Fishing", (byte)1));
        var agg = merged[("Crimson Fishing", 1)];
        agg.PlayerSeconds.Should().BeEquivalentTo(new Dictionary<string, double> { ["a"] = 9000, ["b"] = 9000 });
        agg.PlayerCoins.Should().BeEquivalentTo(new Dictionary<string, double> { ["a"] = 5.5e6, ["b"] = 9e6 });
        agg.WSeconds.Should().Be(3600 + 9000 + 3600 + 1800 + 1800, "the row without player totals still adds its time");
    }

    [Test]
    public void MergedPlayers_AddsAPlayersTotalsOverStatBuckets()
    {
        var low = new BucketAggregate { PlayerSeconds = new() { ["a"] = 3600 }, PlayerCoins = new() { ["a"] = 1e6 } };
        var high = new BucketAggregate { PlayerSeconds = new() { ["a"] = 1800, ["b"] = 3600 }, PlayerCoins = new() { ["a"] = 2e6, ["b"] = 5e6 } };

        var merged = TopPlayersRate.MergedPlayers(new() { [(Task, (byte)0)] = low, [(Task, (byte)2)] = high }, Task);

        merged.PlayerSeconds.Should().BeEquivalentTo(new Dictionary<string, double> { ["a"] = 5400, ["b"] = 3600 });
        merged.PlayerCoins.Should().BeEquivalentTo(new Dictionary<string, double> { ["a"] = 3e6, ["b"] = 5e6 });
        low.PlayerSeconds.Should().HaveCount(1, "merging must not change the snapshot's buckets");
    }
}

/// <summary>A folded period adds the same value to its player's totals as to the aggregate: winsorized, costs included, ramp weighted.</summary>
[NonParallelizable]
public class PlayerTotalsFoldTests
{
    private const string Player = "aadcde4ae0714253b0a562aa13c9900e";
    private const string Task = "Diana";

    [TearDown]
    public void Reset() => TaskRateOptions.FullValueRates = false;

    private class FakeAggregates : TaskAggregateService
    {
        public FakeAggregates() : base(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance) { }
        public override System.Threading.Tasks.Task AddRealized(string playerUuid, string task, DateTime foldTime, long value)
            => System.Threading.Tasks.Task.CompletedTask;
        public override Task<TaskPlayerStatRow> GetPlayerStat(string playerUuid, string task) => System.Threading.Tasks.Task.FromResult<TaskPlayerStatRow>(null);
        public override System.Threading.Tasks.Task UpsertPlayerStat(TaskPlayerStatRow row) => System.Threading.Tasks.Task.CompletedTask;
    }

    private static TaskPeriodFolder MakeFolder(FakeAggregates aggregates)
    {
        var transactions = new Moq.Mock<ITransactionService>();
        transactions.Setup(t => t.GetTransactions(Moq.It.IsAny<Guid>(), Moq.It.IsAny<TimeSpan>(), Moq.It.IsAny<DateTime>()))
            .Returns(System.Threading.Tasks.Task.FromResult<IEnumerable<Transaction>>(new List<Transaction>()));
        return new TaskPeriodFolder(aggregates,
            new StatScoreService(null, NullLogger<StatScoreService>.Instance), new TaskRegistry(),
            new CoinValueRegistry(new Moq.Mock<global::Cassandra.ISession>().Object, NullLogger<CoinValueRegistry>.Instance),
            transactions.Object, NullLogger<TaskPeriodFolder>.Instance);
    }

    private static readonly Dictionary<string, double> Prices = new() { ["COMMON_X"] = 100, ["MINOS_RELIC"] = 16_000_000 };

    /// <summary>20 minutes (ramp 0.8): 1000 common items (100k), a chest cost and a Minos Relic for the rare pool.</summary>
    private static Period Session() => new()
    {
        PlayerUuid = Player, Location = "Ruins", DetectedTask = Task,
        StartTime = new DateTime(2026, 10, 7, 12, 0, 0), EndTime = new DateTime(2026, 10, 7, 12, 20, 0),
        ItemsCollected = new() { ["COMMON_X"] = 1000, ["DUNGEON_CHEST_COST"] = -5000, ["MINOS_RELIC"] = 1 }
    };

    /// <summary>3h at 100 items an hour (10k/h): the cap of a 20 minute period is 4 * 10k / 3 coins, far below 100k.</summary>
    private static BucketAggregate History() => new()
    {
        TaskName = Task, Bucket = StatScoreService.UnknownBucket, WSeconds = 3 * 3600, WPeriods = 9,
        ItemCounts = new() { ["COMMON_X"] = 300 }, Contributors = ["x", "y", "z"]
    };

    [TestCase(false)]
    [TestCase(true)]
    public async Task FoldedPeriod_PlayerValueEqualsTheAggregatesValue(bool fullValueRates)
    {
        TaskRateOptions.FullValueRates = fullValueRates;
        var aggregates = new FakeAggregates();
        aggregates.SetSnapshotForTest(new() { [(Task, StatScoreService.UnknownBucket)] = History() });

        await MakeFolder(aggregates).Fold(Session(), new StateObject(), Prices);

        var row = aggregates.PendingRowForTest(Task, StatScoreService.UnknownBucket);
        row.ItemCounts["COMMON_X"].Should().BeLessThan(1000 * 0.8, "the period was winsorized");
        row.RareCoins.Should().BeApproximately(16_000_000 * 0.8, 1e-3);
        var aggregateValue = TaskEstimator.LiveValue(row.ItemCounts, Prices) + row.ResidualCoins + row.RareCoins;
        row.PlayerCoins.Should().ContainKey(Player);
        row.PlayerCoins[Player].Should().BeApproximately(aggregateValue, 1e-6);
        row.PlayerSeconds[Player].Should().BeApproximately(row.WSeconds, 1e-9);
        row.PlayerSeconds[Player].Should().BeApproximately(20 * 60 * 0.8, 1e-9);
    }
}
