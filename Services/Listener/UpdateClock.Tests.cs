using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Bazaar.Client.Api;
using Coflnet.Sky.Bazaar.Client.Model;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using Coflnet.Sky.Sniper.Client.Api;
using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// <see cref="UpdateClock"/>. Production 2026-12-07: KunibertSkyblock's only Mangrove period lasted 1 ms (Moonglade's Edge,
/// +2 Enchanted Mangrove Log -15 Mangrove Log) and Mangrove Foraging read 2.14B/h "over 0s". The zone change, the
/// inventory update and the next zone change came in one consumer batch and were stamped with the processing time.
/// </summary>
public class UpdateClockTests
{
    private static MockedUpdateArgs Args(StateObject state, DateTime receivedAt, UpdateMessage.UpdateKind kind = UpdateMessage.UpdateKind.Scoreboard)
        => new() { currentState = state, msg = new UpdateMessage { Kind = kind, PlayerId = "p1", ReceivedAt = receivedAt } };

    [Test]
    public void IsTheTimeTheMessageWasReceived()
    {
        var state = new StateObject();
        state.ExtractedInfo.LastLocationChange = DateTime.UtcNow.AddMinutes(-1);
        var receivedAt = DateTime.UtcNow.AddSeconds(-20);

        UpdateClock.Now(Args(state, receivedAt)).Should().Be(receivedAt);
    }

    [Test]
    public void IsTheProcessingTime_WhenTheMessageHasNoTime()
    {
        UpdateClock.Now(Args(new StateObject(), default)).Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Test]
    public void IsTheProcessingTime_WhenTheMessageTimeIsAhead()
    {
        UpdateClock.Now(Args(new StateObject(), DateTime.UtcNow.AddMinutes(5))).Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Test]
    public void NeverGoesBeforeTheRunningPeriod()
    {
        // an inventory update SkyApi delivered late belongs to the period running now
        var state = new StateObject();
        state.ExtractedInfo.LastLocationChange = DateTime.UtcNow.AddSeconds(-10);

        UpdateClock.Now(Args(state, DateTime.UtcNow.AddSeconds(-30))).Should().Be(state.ExtractedInfo.LastLocationChange);
    }

    /// <summary>A player in West Reaches since 5 minutes ago whose stored periods are captured.</summary>
    private static (StateObject State, List<TrackedProfitService.Period> Stored, Func<string, DateTime, Task> Scoreboard) Harness()
    {
        var stored = new List<TrackedProfitService.Period>();
        var profitService = new Mock<TrackedProfitService>((global::Cassandra.ISession)null);
        profitService.Setup(p => p.AddPeriod(It.IsAny<TrackedProfitService.Period>()))
            .Callback<TrackedProfitService.Period>(stored.Add).Returns(Task.CompletedTask);
        var sniperApi = new Mock<ISniperApi>();
        sniperApi.Setup(a => a.ApiSniperPricesCleanGetAsync(0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, long> { { "MANGROVE_LOG", 18 }, { "ENCHANTED_MANGROVE_LOG", 2_991 } });
        var bazaarApi = new Mock<IBazaarApi>();
        bazaarApi.Setup(b => b.GetAllPricesAsync(0, It.IsAny<CancellationToken>())).ReturnsAsync(new List<ItemPrice>());
        var prices = new Tasks.TaskPriceService(sniperApi.Object, bazaarApi.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Tasks.TaskPriceService>.Instance) { MinSourceEntries = 0 };
        var listener = new CollectionListener();
        var state = new StateObject();
        var start = DateTime.UtcNow.AddMinutes(-5);
        state.ExtractedInfo.CurrentLocation = "West Reaches";
        state.ExtractedInfo.LastLocationChange = start;
        state.ExtractedInfo.CurrentLocationSeenAt = start;

        async Task Scoreboard(string zone, DateTime receivedAt)
        {
            var args = Args(state, receivedAt);
            args.msg.Scoreboard = ["[SKYBLOCK]", $" {ScoreboardParser.AreaGlyphPrivateUse} {zone}", "Purse: 1"];
            args.AddService<ILogger<CollectionListener>>(Microsoft.Extensions.Logging.Abstractions.NullLogger<CollectionListener>.Instance);
            args.AddService(profitService.Object);
            args.AddService(prices);
            await listener.Process(args);
        }
        return (state, stored, Scoreboard);
    }

    [Test]
    public async Task UpdatesProcessedBackToBack_KeepTheTimeBetweenThem()
    {
        var (state, stored, Scoreboard) = Harness();

        // sent 30 seconds apart, processed within the same millisecond
        var enteredAt = state.ExtractedInfo.LastLocationChange.AddMinutes(2);
        await Scoreboard("Moonglade's Edge", enteredAt);
        state.ItemsCollectedRecently["ENCHANTED_MANGROVE_LOG"] = 2;
        state.ItemsCollectedRecently["MANGROVE_LOG"] = -15;
        await Scoreboard("Murkwater Loch", enteredAt.AddSeconds(30));

        var period = stored.Should().ContainSingle().Subject;
        period.Location.Should().Be("Moonglade's Edge");
        period.StartTime.Should().Be(enteredAt);
        period.EndTime.Should().Be(enteredAt.AddSeconds(30));
        state.ExtractedInfo.LastLocationChange.Should().Be(enteredAt.AddSeconds(30));
        state.ExtractedInfo.CurrentLocationSince.Should().Be(enteredAt.AddSeconds(30));
    }

    [Test]
    public async Task FirstBatchStartsAtTheFirstScoreboardEvenWhenStateWasCreatedLater()
    {
        var (state, stored, Scoreboard) = Harness();
        state.ExtractedInfo = new ExtractedInfo();
        var enteredAt = DateTime.UtcNow.AddSeconds(-40);
        await Scoreboard("Moonglade's Edge", enteredAt);
        state.ItemsCollectedRecently["MANGROVE_LOG"] = 300;
        await Scoreboard("Murkwater Loch", enteredAt.AddSeconds(30));

        var period = stored.Should().ContainSingle().Subject;
        period.Location.Should().Be("Moonglade's Edge");
        period.StartTime.Should().Be(enteredAt);
        period.EndTime.Should().Be(enteredAt.AddSeconds(30));
    }

    [TestCase(-5)]
    [TestCase(0)]
    public async Task UpdateOlderThanTheRunningPeriod_EndsNoPeriod(int seconds)
    {
        var (state, stored, Scoreboard) = Harness();
        var enteredAt = state.ExtractedInfo.LastLocationChange.AddMinutes(2);
        await Scoreboard("Moonglade's Edge", enteredAt);
        state.ItemsCollectedRecently["MANGROVE_LOG"] = 300;

        // Delivered late, at or before the start of the running period.
        await Scoreboard("Murkwater Loch", enteredAt.AddSeconds(seconds));

        stored.Should().BeEmpty("a period of no length would replace the one that ended at the same time");
        state.ItemsCollectedRecently.Should().ContainKey("MANGROVE_LOG", "the logs stay in the running period");
        state.ExtractedInfo.LastLocationChange.Should().Be(enteredAt);
        state.ExtractedInfo.CurrentLocation.Should().Be("Moonglade's Edge");

        await Scoreboard("Moonglade's Edge", enteredAt.AddSeconds(30));
        stored.Should().BeEmpty();
        await Scoreboard("Murkwater Loch", enteredAt.AddSeconds(45));
        stored.Should().ContainSingle().Which.Location.Should().Be("Moonglade's Edge");
    }
}
