using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Bazaar.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Recommendations;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tasks.Gear;
using Coflnet.Sky.Sniper.Client.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Controllers;

/// <summary>
/// The community responses include the bonus of the events running now, so none may be cached past the event's end. Set at
/// controller level: the header is what proxies and the response cache obey.
/// </summary>
public class EventCacheControlTests
{
    private static readonly TaskRegistry Registry = new();

    private static (TaskEstimator Estimator, TaskAggregateService Aggregates, TaskPriceService Prices) Services(DateTime now)
    {
        var session = new Mock<global::Cassandra.ISession>().Object;
        var aggregates = new TaskAggregateService(session, NullLogger<TaskAggregateService>.Instance);
        var estimator = new TaskEstimator(Registry, aggregates, new StatScoreService(null!, NullLogger<StatScoreService>.Instance),
            new TaskActivityService(new Mock<StackExchange.Redis.IConnectionMultiplexer>().Object, Registry, NullLogger<TaskActivityService>.Instance),
            new CoinValueRegistry(session, NullLogger<CoinValueRegistry>.Instance), NullLogger<TaskEstimator>.Instance,
            time: new ManualTimeProvider(now));
        var sniper = new Mock<ISniperApi>();
        sniper.Setup(s => s.ApiSniperPricesCleanGetAsync(0, It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<string, long>());
        var bazaar = new Mock<IBazaarApi>();
        bazaar.Setup(b => b.GetAllPricesAsync(0, It.IsAny<CancellationToken>())).ReturnsAsync(new List<Coflnet.Sky.Bazaar.Client.Model.ItemPrice>());
        var prices = new TaskPriceService(sniper.Object, bazaar.Object, NullLogger<TaskPriceService>.Instance) { MinSourceEntries = 0 };
        return (estimator, aggregates, prices);
    }

    private static readonly DateTime ThirtySecondsBeforeTheEventEnds = EventTimes.CandyEnd.AddSeconds(-30.5);

    [Test]
    public async Task CommunityEstimates_200_CapTheCacheAtTheEventEnd()
    {
        var (estimator, aggregates, prices) = Services(ThirtySecondsBeforeTheEventEnds);
        var controller = new TaskController(null!, estimator, null!, prices, aggregates, null!, Registry, NullLogger<TaskController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.GetCommunityEstimates(CancellationToken.None);

        result.Value.Should().NotBeNullOrEmpty();
        controller.Response.Headers.CacheControl.ToString().Should().Be("public,max-age=30");
    }

    [Test]
    public async Task GearSetups_CapTheCacheAtTheEventEnd()
    {
        var (estimator, aggregates, prices) = Services(ThirtySecondsBeforeTheEventEnds);
        var setups = new GearSetupService(estimator, aggregates, prices, Registry, NullLogger<GearSetupService>.Instance);
        var controller = new TaskGearController(setups, null!)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.GetAll(CancellationToken.None);

        result.Value.Should().NotBeNull();
        controller.Response.Headers.CacheControl.ToString().Should().Be("public,max-age=30");
    }

    [Test]
    public async Task NonCanonicalEventsValue_IsRejected_WithoutCaching()
    {
        var (estimator, aggregates, prices) = Services(EventTimes.CandyStart);
        var controller = new TaskController(null!, estimator, null!, prices, aggregates, null!, Registry, NullLogger<TaskController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.GetCommunityEstimates(CancellationToken.None, "ALL");

        result.Result.Should().BeOfType<BadRequestObjectResult>();
        controller.Response.Headers.CacheControl.ToString().Should().Be("no-store");
    }
}
