using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Bazaar.Client.Api;
using Coflnet.Sky.Bazaar.Client.Model;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class BazaarWeeklyMediansTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 13, 20, 0, DateTimeKind.Utc);
    private Mock<IBazaarApi> bazaar;

    [SetUp]
    public void Setup()
    {
        bazaar = new Mock<IBazaarApi>();
    }

    private BazaarWeeklyMedians Medians() => new(bazaar.Object, NullLogger<BazaarWeeklyMedians>.Instance) { MinSampleEntries = 0 };

    /// <summary>Every sample answers <paramref name="priceAt"/>(hours back) as the sell-offer price of product A.</summary>
    private void MovementReturns(Func<int, double> priceAt) => bazaar
        .Setup(b => b.GetMovementAsync(It.IsAny<int?>(), false, 0, It.IsAny<CancellationToken>()))
        .ReturnsAsync((int? hours, bool? _, int _, CancellationToken _) =>
            new List<ItemPriceMovement> { new() { ItemId = "A", PreviousPrice = priceAt(hours!.Value), CurrentPrice = 1 } });

    private int MovementCalls() => bazaar.Invocations.Count(i => i.Method.Name == nameof(IBazaarApi.GetMovementAsync));

    [Test]
    public void SampleTimes_Are27SixHourPartitionsWithinTheWeek()
    {
        var times = BazaarWeeklyMedians.SampleTimes(Now);

        times.Should().HaveCount(27);
        times.First().Should().Be(new DateTime(2026, 12, 8, 6, 0, 0, DateTimeKind.Utc));
        times.Should().OnlyContain(t => Now - t < TimeSpan.FromDays(7) && Now - t >= TimeSpan.FromHours(6));
    }

    [TestCase(0)]
    [TestCase(29)]
    [TestCase(-29)]
    public void HoursBack_SelectsThePartitionEvenWithClockSkew(int skewMinutes)
    {
        foreach (var time in BazaarWeeklyMedians.SampleTimes(Now))
        {
            var serverNow = Now.AddMinutes(skewMinutes);
            // SkyBazaar: (now - hours).RoundDown(2 hours)
            var start = serverNow - TimeSpan.FromHours(BazaarWeeklyMedians.HoursBack(time, Now));
            new DateTime(start.Ticks / TimeSpan.FromHours(2).Ticks * TimeSpan.FromHours(2).Ticks).Should().Be(time);
        }
    }

    [Test]
    public void Medians_AreTheLowerMedianOfTheSamples_OneSpikeDoesNotMoveIt()
    {
        var samples = new[] { 100.0, 120, 110, 5_000, 105 }.Select(p => new Dictionary<string, double> { ["A"] = p });

        BazaarWeeklyMedians.Medians(samples)["A"].Should().Be(110);
    }

    [Test]
    public void Medians_NeedAtLeastADayOfSamples()
    {
        var samples = Enumerable.Repeat(new Dictionary<string, double> { ["A"] = 5 }, BazaarWeeklyMedians.MinSamples - 1);

        BazaarWeeklyMedians.Medians(samples).Should().NotContainKey("A");
    }

    [Test]
    public async Task Refresh_BackfillsTheWeekOnce_ThenOnlyFetchesNewSamples()
    {
        MovementReturns(hours => hours);
        var medians = Medians();

        await medians.RefreshIfDue(Now);
        MovementCalls().Should().Be(27, "one bulk call per 6-hour sample, not one per product");
        medians.Current["A"].Should().BeGreaterThan(0);

        for (var i = 0; i < 50; i++)
            await medians.RefreshIfDue(Now.AddMinutes(i));
        MovementCalls().Should().Be(27, "reads within the hour are served from the cache");

        await medians.RefreshIfDue(Now.AddHours(1));
        MovementCalls().Should().Be(27, "an hour later the 6-hour samples are all still held");

        await medians.RefreshIfDue(Now.AddHours(6));
        MovementCalls().Should().Be(28, "a new 6-hour partition is one new call, the oldest sample leaves the window");
    }

    [Test]
    public async Task FailedSample_IsRetriedOnTheNextRefreshOnly()
    {
        bazaar.Setup(b => b.GetMovementAsync(It.IsAny<int?>(), false, 0, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("down"));
        var medians = Medians();

        await medians.RefreshIfDue(Now);
        await medians.RefreshIfDue(Now.AddMinutes(30));

        MovementCalls().Should().Be(27);
        medians.Current.Should().BeEmpty();
    }

    [Test]
    public async Task TaskPriceService_ManyEstimates_DoNotCallTheHistoryPerEstimate()
    {
        MovementReturns(_ => 1_000);
        bazaar.Setup(b => b.GetAllPricesAsync(0, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ItemPrice { ProductId = "A", BuyPrice = 1_500, SellPrice = 900 }]);
        var sniper = new Mock<Coflnet.Sky.Sniper.Client.Api.ISniperApi>();
        sniper.Setup(s => s.ApiSniperPricesCleanGetAsync(0, It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<string, long> { ["C"] = 5 });
        var medians = Medians();
        var service = new TaskPriceService(sniper.Object, bazaar.Object, NullLogger<TaskPriceService>.Instance, medians) { MinSourceEntries = 0 };

        await service.GetPrices();
        // the first price refresh started the backfill in the background
        await medians.RefreshIfDue(DateTime.UtcNow);
        for (var i = 0; i < 20; i++)
        {
            service.InvalidateCache();
            await service.GetPrices();
        }

        MovementCalls().Should().Be(27, "the medians refresh hourly in the background, not per estimate or price refresh");
        (await service.GetPrices())["A"].Should().BeApproximately(0.7 * 1_000 + 0.3 * 900, 0.001);
    }
}
