using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Bazaar.Client.Api;
using Coflnet.Sky.Bazaar.Client.Model;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tests;
using Coflnet.Sky.Sniper.Client.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;
using StackExchange.Redis;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>A player whose stays go through the real listener and session code; captures what it queues for the folder.</summary>
internal sealed class RunPlayer
{
    private readonly CollectionListener listener = new();
    private readonly MockedUpdateArgs services = new();
    private DateTime clock = DateTime.UtcNow.AddHours(-8);
    private int servers;

    public StateObject State { get; } = new() { McInfo = new() { Uuid = Guid.NewGuid() } };
    /// <summary>Sessions and late rewards queued for <see cref="TaskPeriodFolder"/>, without the raw stored periods.</summary>
    public List<PeriodWork> Folds { get; } = [];
    public DateTime Clock { get => clock; set => clock = value; }

    public RunPlayer(Dictionary<string, long> prices)
    {
        var registry = new TaskRegistry();
        var classifier = new TaskClassifier(registry);
        var profits = new Mock<TrackedProfitService>((global::Cassandra.ISession)null);
        profits.Setup(p => p.AddPeriod(It.IsAny<Period>())).Returns(Task.CompletedTask);
        services.AddService<ILogger<CollectionListener>>(NullLogger<CollectionListener>.Instance);
        services.AddService<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddService(profits.Object);
        services.AddService(Prices(prices));
        services.AddService(registry);
        services.AddService(classifier);
        services.AddService(new TaskSessionService(classifier));
        services.AddService(Queue());
        services.AddService(new Mock<IAchievementService>().Object);
        services.AddService(new Mock<IRunLengthRecorder>().Object);
        State.ExtractedInfo.LastLocationChange = clock;
    }

    /// <summary>Enters the zone (a new server unless <paramref name="sameServer"/>) and stays there; the next call ends the period.</summary>
    public async Task Stay(string zone, int seconds, Dictionary<string, int> items = null, bool sameServer = false)
    {
        servers += sameServer ? 0 : 1;
        await Scoreboard(zone);
        foreach (var (tag, count) in items ?? [])
            State.ItemsCollectedRecently[tag] = count;
        clock = clock.AddSeconds(seconds);
    }

    /// <summary>Leaves and idles until the running session is queued.</summary>
    public async Task Finish()
    {
        await Stay("Village", 301);
        await Stay("Village", 1);
    }

    private async Task Scoreboard(string zone)
    {
        services.currentState = State;
        services.msg = new UpdateMessage
        {
            Kind = UpdateMessage.UpdateKind.Scoreboard, ReceivedAt = clock,
            Scoreboard = ["[SKYBLOCK]", $"{clock:MM/dd/yy} m{servers}A", $" {ScoreboardParser.AreaGlyphPrivateUse} {zone}", "Purse: 1"]
        };
        await listener.Process(services);
        State.MarkApplied(clock);
    }

    /// <summary>A message that is no scoreboard: chat, inventory or tab list.</summary>
    public void Message() => State.MarkApplied(clock);

    private static TaskPriceService Prices(Dictionary<string, long> prices)
    {
        var sniper = new Mock<ISniperApi>();
        sniper.Setup(a => a.ApiSniperPricesCleanGetAsync(0, It.IsAny<CancellationToken>())).ReturnsAsync(prices);
        var bazaar = new Mock<IBazaarApi>();
        bazaar.Setup(b => b.GetAllPricesAsync(0, It.IsAny<CancellationToken>())).ReturnsAsync(new List<ItemPrice>());
        return new(sniper.Object, bazaar.Object, NullLogger<TaskPriceService>.Instance) { MinSourceEntries = 0 };
    }

    private PeriodQueue Queue()
    {
        var db = new Mock<IDatabase>();
        db.Setup(d => d.ScriptEvaluateAsync(It.IsAny<string>(), It.IsAny<RedisKey[]>(), It.IsAny<RedisValue[]>(), It.IsAny<CommandFlags>()))
            .Callback<string, RedisKey[], RedisValue[], CommandFlags>((_, _, values, _) => Capture(values[1]))
            .ReturnsAsync(RedisResult.Create(1));
        var redis = new Mock<IConnectionMultiplexer>();
        redis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(db.Object);
        return new(redis.Object, null, null, null, NullLogger<PeriodQueue>.Instance);
    }

    private void Capture(string json)
    {
        var work = JsonConvert.DeserializeObject<PeriodWork>(json);
        if (work.Inputs != null)
            Folds.Add(work);
    }
}

/// <summary>Regression (2027-01): Kuudra T5 showed 50M/h because most run time was lost, it only counted next to the loot.</summary>
public class KuudraRunTimeTests
{
    private const string T5 = "Kuudra's Hollow (T5)";
    private const string T4 = "Kuudra's Hollow (T4)";
    private const string Skull = "Forgotten Skull";
    private const string Poison = "TOXIC_ARROW_POISON";

    private static readonly Dictionary<string, long> Prices = new()
    {
        ["ESSENCE_CRIMSON"] = 1_000, ["HOLLOW_CHESTPLATE"] = 1_000_000, [Poison] = 2_000, ["MANGROVE_LOG"] = 20
    };

    private static Dictionary<string, int> Used => new() { [Poison] = -20 };
    private static Dictionary<string, int> Loot => new() { ["ESSENCE_CRIMSON"] = 2_000, ["HOLLOW_CHESTPLATE"] = 1 };

    /// <summary>The player's rows by task, after folding all the player queued like the worker does.</summary>
    private static async Task<Dictionary<string, TaskPlayerStatRow>> RowsOf(RunPlayer player)
        => (await Fold(player)).Rows.Values.ToDictionary(r => r.TaskName);

    private static async Task<PlayerRows> Fold(RunPlayer player)
    {
        await player.Finish();
        var rows = new PlayerRows();
        var folder = rows.Folder();
        var prices = Prices.ToDictionary(p => p.Key, p => (double)p.Value);
        foreach (var work in player.Folds)
            await (work.LateReward ? folder.FoldLateReward(work.Period, player.State, prices) : folder.Fold(work.Period, player.State, prices));
        return rows;
    }

    private static async Task<TaskPlayerStatRow> RowOf(RunPlayer player, string task) => (await RowsOf(player)).GetValueOrDefault(task);

    private static void ShouldHold(TaskPlayerStatRow row, int seconds, int chests)
    {
        row.Should().NotBeNull();
        row.WSeconds.Should().BeApproximately(seconds, 1);
        row.ItemCounts.GetValueOrDefault("ESSENCE_CRIMSON").Should().BeApproximately(chests * 2_000, 1);
    }

    [Test]
    public async Task RunNeverClaimed_CountsItsTimeOnce([Values(90, 290)] int seconds, [Values] bool usedItems)
    {
        var player = new RunPlayer(Prices);
        await player.Stay(T5, seconds, usedItems ? Used : null);

        var row = await RowOf(player, "Kuudra T5");

        ShouldHold(row, seconds, 0);
        row.ItemCounts.GetValueOrDefault(Poison).Should().BeApproximately(usedItems ? -20 : 0, 0.1);
    }

    [TestCase(1, 0)]
    [TestCase(3, 0)]
    [TestCase(3, 90)]
    [TestCase(3, 150)] // a claim finds its tier for 2 hours
    public async Task ClaimAtTheSkull_AddsItsLootWithoutTime(int runs, int minutesLater)
    {
        var player = new RunPlayer(Prices);
        for (var i = 0; i < runs; i++)
            await player.Stay(T5, 110, Used);
        if (minutesLater > 0)
            await player.Stay("Village", minutesLater * 60);
        await player.Stay(Skull, 10, Loot);

        ShouldHold(await RowOf(player, "Kuudra T5"), runs * 110, minutesLater > 120 ? 0 : 1);
    }

    [Test]
    public async Task SecondClaim_AddsNoTime()
    {
        var player = new RunPlayer(Prices);
        await player.Stay(T5, 300, Used);
        await player.Stay(Skull, 10, Loot);
        await player.Stay("Dungeon Hub", 200, Loot);

        ShouldHold(await RowOf(player, "Kuudra T5"), 300, 2);
    }

    [Test]
    public async Task LootInsideTheTier_CountsWithTheTimeOfItsPeriod()
    {
        var player = new RunPlayer(Prices);
        await player.Stay(T5, 80, Loot);
        await player.Stay(T5, 200, Used);
        await player.Stay(T5, 80, Loot);

        ShouldHold(await RowOf(player, "Kuudra T5"), 360, 2);
    }

    [Test]
    public async Task ClaimWhileAnotherTaskRuns_LeavesItsSessionAlone()
    {
        var player = new RunPlayer(Prices);
        await player.Stay(T5, 200, Used);
        await player.Stay("Moonglade's Edge", 240, new() { ["MANGROVE_LOG"] = 600 });
        await player.Stay(Skull, 10, Loot);

        ShouldHold(await RowOf(player, "Kuudra T5"), 200, 1);
        var foraging = player.Folds.Should().ContainSingle(f => f.Period.DetectedTask != "Kuudra T5").Subject.Period;
        (foraging.EndTime - foraging.StartTime).TotalSeconds.Should().BeApproximately(240, 1);
        foraging.ItemsCollected.Keys.Should().Equal("MANGROVE_LOG");
    }

    /// <summary>The player closes the game 90 seconds into the run and logs in again later.</summary>
    [Test]
    public async Task OfflineTimeAfterARun_IsNoRunTime([Values(35, 70)] int minutesOffline, [Values] bool backInTheRun,
        [Values] bool chatBeforeTheScoreboard)
    {
        var player = new RunPlayer(Prices);
        await player.Stay(T5, 90);
        player.Message();
        player.Clock = player.Clock.AddMinutes(minutesOffline);
        if (chatBeforeTheScoreboard)
            player.Message();
        await player.Stay(backInTheRun ? T5 : "Village", 1, sameServer: backInTheRun);

        ShouldHold(await RowOf(player, "Kuudra T5"), backInTheRun ? 91 : 90, 0);
    }

    [Test]
    public async Task LogoutRightAfterEnteringTheTier_IsNoRun()
    {
        var player = new RunPlayer(Prices);
        await player.Stay(T5, 35 * 60);
        player.Message();
        await player.Stay("Village", 1);

        (await RowOf(player, "Kuudra T5")).Should().BeNull();
    }

    /// <summary>Some players send inventories but no scoreboard for days, the last known zone says nothing then.</summary>
    [TestCase("Village", false)]
    [TestCase("Village", true)]
    [TestCase(T5, false)]
    public async Task HoursWithoutAScoreboard_AreNoRun(string nextZone, bool splitByAnInventory)
    {
        var player = new RunPlayer(Prices);
        await player.Stay(T5, 240);
        for (var i = 0; i < 20; i++, player.Clock = player.Clock.AddMinutes(4))
            player.Message();
        if (splitByAnInventory) // a large inventory change ends the period without confirming the zone
            player.State.ExtractedInfo.LastLocationChange = player.Clock.AddMinutes(-10);
        await player.Stay(nextZone, 1, sameServer: nextZone == T5);

        ((await RowOf(player, "Kuudra T5"))?.WSeconds ?? 0).Should().BeLessThanOrEqualTo(1);
    }

    /// <summary>The mod can be silent for a whole run: no change of purse or area, no menu opened, then the chat line of the win.</summary>
    [Test]
    public async Task LongRunWithoutAnyMessage_CountsInFull()
    {
        var player = new RunPlayer(Prices);
        await player.Stay(T5, 12 * 60);
        player.Message();
        player.Clock = player.Clock.AddSeconds(30);

        ShouldHold(await RowOf(player, "Kuudra T5"), 750, 0);
    }

    [Test]
    public async Task RunBetweenTwoStaysOfAnotherTask_CountsOnlyForKuudra([Values] bool withLoot)
    {
        var player = new RunPlayer(Prices);
        await player.Stay("Moonglade's Edge", 240, new() { ["MANGROVE_LOG"] = 600 });
        await player.Stay(T5, 120, withLoot ? Loot : null);
        await player.Stay("Moonglade's Edge", 240, new() { ["MANGROVE_LOG"] = 600 });

        ShouldHold(await RowOf(player, "Kuudra T5"), 120, withLoot ? 1 : 0);
        var foraging = player.Folds.Where(f => f.Period.DetectedTask != "Kuudra T5").Select(f => f.Period);
        foraging.Sum(p => (p.EndTime - p.StartTime).TotalSeconds).Should().BeApproximately(480, 1);
        player.Folds.Select(f => f.Period.EndTime).Should().BeInAscendingOrder("achievements skip time before the last counted end");
    }

    /// <summary>A new player's first folds weigh less, the loot would count more than the runs before it.</summary>
    [Test]
    public async Task FirstRunsOfAPlayer_WeighAsMuchAsTheirLoot()
    {
        var player = new RunPlayer(Prices);
        await player.Stay(T5, 90, Used);
        await player.Stay(T5, 90, Used);
        await player.Stay(Skull, 10, Loot);

        var (seconds, items) = (await Fold(player)).PendingForTest("Kuudra T5");

        seconds.Should().BeApproximately(180, 1);
        items["ESSENCE_CRIMSON"].Should().BeApproximately(2_000, 1);
    }

    [Test]
    public async Task ItemsUsedInARun_AreTakenOffTheValueOfItsZone()
    {
        async Task<double> ZoneValue(Dictionary<string, int> used)
        {
            var player = new RunPlayer(Prices);
            await player.Stay(T5, 200, used);
            await player.Stay(Skull, 10, Loot);
            return (await Fold(player)).PendingZoneForTest("Kuudra T5", TaskSessionService.ZoneKey(T5)).value;
        }

        (await ZoneValue(null) - await ZoneValue(Used)).Should().BeApproximately(20 * 2_000, 1);
    }

    /// <summary>A period with nothing but a bought key resolves to the key's tier.</summary>
    [Test]
    public async Task KeyPurchase_IsNoRun()
    {
        var player = new RunPlayer(Prices);
        await player.Stay("Village", 200, new() { ["KUUDRA_INFERNAL_TIER_KEY"] = 1 });

        (await RowOf(player, "Kuudra T5")).Should().BeNull();
    }

    [Test]
    public async Task WipeThenAnotherTier_CountsBoth()
    {
        var player = new RunPlayer(Prices);
        await player.Stay(T5, 130, Used);
        await player.Stay(T4, 290, Used);
        await player.Stay(Skull, 10, Loot);

        var rows = await RowsOf(player);
        ShouldHold(rows["Kuudra T4"], 290, 1);
        ShouldHold(rows["Kuudra T5"], 130, 0);
    }
}

/// <summary>
/// Adds up what <see cref="TaskPeriodFolder"/> writes per player and task. It never hands a row back: rows from before a task's
/// reset date are discarded, the tests would depend on the day they run.
/// </summary>
internal sealed class PlayerRows() : TaskAggregateService(new Mock<global::Cassandra.ISession>().Object, NullLogger<TaskAggregateService>.Instance)
{
    public Dictionary<(string Player, string Task), TaskPlayerStatRow> Rows { get; } = [];

    public override Task AddRealized(string playerUuid, string task, DateTime foldTime, long value) => Task.CompletedTask;
    internal override Task RecordAchievementProgress(string playerUuid, DateTime start, DateTime end, IReadOnlyCollection<string> methods)
        => Task.CompletedTask;
    public override Task<TaskPlayerStatRow> GetPlayerStat(string playerUuid, string task)
        => Task.FromResult<TaskPlayerStatRow>(null);
    public override Task UpsertPlayerStat(TaskPlayerStatRow row)
    {
        if (!Rows.TryAdd((row.PlayerUuid, row.TaskName), row))
            Add(Rows[(row.PlayerUuid, row.TaskName)], row);
        return Task.CompletedTask;
    }

    private static void Add(TaskPlayerStatRow sum, TaskPlayerStatRow row)
    {
        sum.WSeconds += row.WSeconds;
        foreach (var (tag, count) in row.ItemCounts)
            sum.ItemCounts[tag] = sum.ItemCounts.GetValueOrDefault(tag) + count;
    }

    public TaskPeriodFolder Folder()
    {
        SetSnapshotForTest([]);
        var transactions = new Mock<ITransactionService>();
        transactions.Setup(t => t.GetTransactions(It.IsAny<Guid>(), It.IsAny<TimeSpan>(), It.IsAny<DateTime>())).ReturnsAsync([]);
        return new(this, new StatScoreService(null, NullLogger<StatScoreService>.Instance), new TaskRegistry(),
            new CoinValueRegistry(new Mock<global::Cassandra.ISession>().Object, NullLogger<CoinValueRegistry>.Instance),
            transactions.Object, NullLogger<TaskPeriodFolder>.Instance);
    }
}
