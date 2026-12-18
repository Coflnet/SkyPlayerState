using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;
using StackExchange.Redis;

namespace Coflnet.Sky.PlayerState.Recommendations.Push;

/// <summary>Counts warnings.</summary>
internal sealed class WarningCounter<T> : ILogger<T>
{
    public int Warnings;
    public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
    {
        if (logLevel == LogLevel.Warning)
            Interlocked.Increment(ref Warnings);
    }
}

public class RedisFocusPublisherTests
{
    private static readonly Guid Uuid = Guid.Parse("0123456789abcdef0123456789abcdef");
    private ManualTimeProvider time;
    private WarningCounter<RedisFocusPublisher> logger;
    private int connects;

    [SetUp]
    public void SetUp()
    {
        time = new ManualTimeProvider(new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc));
        logger = new WarningCounter<RedisFocusPublisher>();
        connects = 0;
    }

    private RedisFocusPublisher Create(Func<Task<IConnectionMultiplexer>> connect) => new(() =>
    {
        Interlocked.Increment(ref connects);
        return connect();
    }, time, logger)
    { PublishTimeout = TimeSpan.FromMilliseconds(100) };

    private static IConnectionMultiplexer Redis(Func<Task<long>> publish)
    {
        var subscriber = new Mock<ISubscriber>();
        subscriber.Setup(s => s.PublishAsync(It.IsAny<RedisChannel>(), It.IsAny<RedisValue>(), It.IsAny<CommandFlags>())).Returns(publish);
        var redis = new Mock<IConnectionMultiplexer>();
        redis.Setup(r => r.GetSubscriber(It.IsAny<object>())).Returns(subscriber.Object);
        return redis.Object;
    }

    private static Task<IConnectionMultiplexer> Throwing() => throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "no route");

    private Task<long?> Publish(RedisFocusPublisher publisher) => publisher.PublishFocusChanged("user-1", Uuid, 3);

    [TestCase(1000L, 1049L, false)]
    [TestCase(1000L, 1050L, true)]
    [TestCase(1000L, 950L, true)]
    [TestCase(1000L, 1000L, false)]
    [TestCase(null, 950L, false)]
    public async Task LowballPromptRequiresAMatchingQuoteAndMeaningfulDeviation(long? quote, long paid, bool prompt)
    {
        var db = new Mock<IDatabase>();
        db.Setup(d => d.StringGetDeleteAsync("lowball:v1:buyer:3105D7A8E2C2ABC7EA5B8923:5", CommandFlags.None))
            .ReturnsAsync((RedisValue)quote);
        var redis = new Mock<IConnectionMultiplexer>();
        var subscriber = new Mock<ISubscriber>();
        redis.Setup(r => r.GetSubscriber(null)).Returns(subscriber.Object);
        redis.Setup(r => r.GetDatabase(-1, null)).Returns(db.Object);
        var publisher = Create(() => Task.FromResult(redis.Object));

        await publisher.RequestLowballFeedback("buyer", Uuid, "3105D7A8E2C2ABC7EA5B8923", "5", paid, "Shadow Fury");

        db.VerifyAll();
        var expected = $$$"""{"kind":"lowballFeedback","minecraftUuid":"0123456789abcdef0123456789abcdef","display":{"snapshot":"3105D7A8E2C2ABC7EA5B8923","recommendedCoins":1000,"paidCoins":{{{paid}}},"item":"Shadow Fury"}}""";
        subscriber.Verify(s => s.PublishAsync(RedisChannel.Literal("mod:user:buyer"), expected, CommandFlags.None),
            prompt ? Times.Once() : Times.Never());
        subscriber.VerifyNoOtherCalls();
    }

    [Test]
    public async Task AHangingConnect_IsCutOffAtThePublishTimeout()
    {
        var publisher = Create(() => new TaskCompletionSource<IConnectionMultiplexer>().Task);

        var watch = Stopwatch.StartNew();
        var result = await Publish(publisher);

        result.Should().BeNull();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task AHangingPublish_IsCutOffAtThePublishTimeout()
    {
        var redis = Redis(() => new TaskCompletionSource<long>().Task);
        var publisher = Create(() => Task.FromResult(redis));

        (await Publish(publisher)).Should().BeNull();
    }

    [Test]
    public async Task AFailedConnect_PausesPublishes_ThenIsRetried_WithADoublingPause()
    {
        var publisher = Create(Throwing);

        (await Publish(publisher)).Should().BeNull();
        time.Advance(RedisFocusPublisher.FirstPause - TimeSpan.FromSeconds(1));
        (await Publish(publisher)).Should().BeNull();
        connects.Should().Be(1, "publishes are skipped while the breaker is open");

        time.Advance(TimeSpan.FromSeconds(2));
        (await Publish(publisher)).Should().BeNull();
        connects.Should().Be(2, "the failed connect is not remembered forever");

        time.Advance(RedisFocusPublisher.FirstPause + TimeSpan.FromSeconds(1));
        await Publish(publisher);
        connects.Should().Be(2, "the second pause is twice as long");
        logger.Warnings.Should().Be(2, "one warning per opened pause");
    }

    [Test]
    public async Task TheBreakerPause_IsCappedAtFiveMinutes()
    {
        var publisher = Create(Throwing);
        for (var i = 0; i < 8; i++)
        {
            await Publish(publisher);
            time.Advance(RedisFocusPublisher.MaxPause + TimeSpan.FromSeconds(1));
        }

        connects.Should().Be(8, "a pause never exceeds five minutes");
    }

    [Test]
    public async Task ASuccessAfterAFailure_ResetsThePause_AndReusesTheConnection()
    {
        var fail = true;
        var redis = Redis(() => fail ? throw new RedisTimeoutException("slow", CommandStatus.Sent) : Task.FromResult(2L));
        var publisher = Create(() => Task.FromResult(redis));

        (await Publish(publisher)).Should().BeNull();
        fail = false;
        time.Advance(RedisFocusPublisher.FirstPause + TimeSpan.FromSeconds(1));
        (await Publish(publisher)).Should().Be(2);
        fail = true;
        (await Publish(publisher)).Should().BeNull();
        time.Advance(RedisFocusPublisher.FirstPause + TimeSpan.FromSeconds(1));
        fail = false;

        (await Publish(publisher)).Should().Be(2, "the pause started again at 30 s");
        connects.Should().Be(1);
    }

    [Test]
    public async Task ManyFailingPublishesAtOnce_LogOnce()
    {
        var gate = new TaskCompletionSource();
        var publisher = Create(async () =>
        {
            await gate.Task;
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "no route");
        });
        publisher.PublishTimeout = TimeSpan.FromSeconds(5);

        var publishes = new[] { Publish(publisher), Publish(publisher), Publish(publisher) };
        gate.SetResult();
        await Task.WhenAll(publishes);

        logger.Warnings.Should().Be(1);
        connects.Should().Be(1, "concurrent publishes share one connect");
    }
}
