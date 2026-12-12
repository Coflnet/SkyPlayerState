using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Cassandra;
using Cassandra.Data.Linq;
using Coflnet.Sky.PlayerState.Recommendations;
using Moq;
using NUnit.Framework;
using StackExchange.Redis;

namespace Coflnet.Sky.PlayerState.Services;

public class BitServiceTests
{
    [Test]
    public async Task ConcurrentReadersShareOneRefresh()
    {
        using var cluster = Cluster.Builder().AddContactPoint("127.0.0.1").Build();
        var (service, session, clock) = CreateService(cluster);
        var read = new TaskCompletionSource<RowSet>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>())).Returns(read.Task);

        var first = service.GetAllTagToBitMappings();
        var second = service.GetAllTagToBitMappings();
        read.SetResult(MappingRows(clock.Now));

        (await first).Should().ContainSingle().Which.ItemTag.Should().Be("KAT_FLOWER");
        (await second).Should().ContainSingle().Which.BitValue.Should().Be(500);
        (await service.GetAllTagToBitMappings()).Should().ContainSingle();
        session.Verify(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>()), Times.Once);
    }

    [Test]
    public async Task TransientFailureReusesTheLastReadOnlyWithinItsAgeLimit()
    {
        using var cluster = Cluster.Builder().AddContactPoint("127.0.0.1").Build();
        var (service, session, clock) = CreateService(cluster);
        session.SetupSequence(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>()))
            .ReturnsAsync(MappingRows(clock.Now))
            .ThrowsAsync(new TimeoutException("read timed out"))
            .ThrowsAsync(new NoHostAvailableException(new Dictionary<System.Net.IPEndPoint, Exception>()));
        var first = await service.GetAllTagToBitMappings();
        first[0].BitValue = 0;

        clock.Advance(TimeSpan.FromMinutes(1));
        (await service.GetAllTagToBitMappings()).Should().ContainSingle().Which.BitValue.Should().Be(500);
        (await service.GetAllTagToBitMappings()).Should().ContainSingle();
        session.Verify(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>()), Times.Exactly(2));

        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.ThrowsAsync<NoHostAvailableException>(() => service.GetAllTagToBitMappings());
    }

    [Test]
    public async Task ColdAndNonTransientFailuresSurface()
    {
        using var cluster = Cluster.Builder().AddContactPoint("127.0.0.1").Build();
        var (service, session, clock) = CreateService(cluster);
        session.SetupSequence(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>()))
            .ThrowsAsync(new NoHostAvailableException(new Dictionary<System.Net.IPEndPoint, Exception>()))
            .ReturnsAsync(MappingRows(clock.Now))
            .ThrowsAsync(new InvalidOperationException("invalid data"));

        Assert.ThrowsAsync<NoHostAvailableException>(() => service.GetAllTagToBitMappings());
        (await service.GetAllTagToBitMappings()).Should().ContainSingle();
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.ThrowsAsync<InvalidOperationException>(() => service.GetAllTagToBitMappings());
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ColdReplicaUsesPeerSnapshotThroughItsOriginalExpiry(bool peerPublishesDuringFailedRead)
    {
        using var cluster = Cluster.Builder().AddContactPoint("127.0.0.1").Build();
        var (database, redis) = CreateRedis();
        RedisValue shared = RedisValue.Null;
        database.Setup(d => d.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>())).ReturnsAsync(() => shared);
        database.Setup(d => d.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(),
                It.IsAny<Expiration>(), It.IsAny<ValueCondition>(), It.IsAny<CommandFlags>()))
            .Callback((RedisKey key, RedisValue value, Expiration ttl, ValueCondition condition, CommandFlags flags) => shared = value)
            .ReturnsAsync(true);
        var (source, sourceSession, clock) = CreateService(cluster, redis);
        var rowTime = clock.Now.AddDays(-10).AddMinutes(14).AddSeconds(30);
        sourceSession.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>())).ReturnsAsync(MappingRows(rowTime));
        (await source.GetAllTagToBitMappings()).Should().ContainSingle();

        clock.Advance(TimeSpan.FromMinutes(14));
        var (replica, replicaSession, _) = CreateService(cluster, redis, clock);
        var published = shared;
        if (peerPublishesDuringFailedRead)
            shared = RedisValue.Null;
        replicaSession.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>())).Returns(() =>
        {
            shared = published;
            return Task.FromException<RowSet>(new TimeoutException("Scylla read timed out"));
        });

        (await replica.GetAllTagToBitMappings()).Should().ContainSingle().Which.BitValue.Should().Be(500);
        replicaSession.Verify(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>()),
            Times.Exactly(peerPublishesDuringFailedRead ? 1 : 0));

        clock.Advance(TimeSpan.FromSeconds(30));
        (await replica.GetAllTagToBitMappings()).Should().BeEmpty(); // the row is now ten days old
        replicaSession.Verify(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>()),
            Times.Exactly(peerPublishesDuringFailedRead ? 2 : 1));

        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.ThrowsAsync<TimeoutException>(() => replica.GetAllTagToBitMappings());
        database.Verify(d => d.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(),
            It.IsAny<Expiration>(), It.IsAny<ValueCondition>(), It.IsAny<CommandFlags>()), Times.Once);
    }

    [Test]
    public async Task WarmReplicaChecksForFreshPeerReadBeforeScanningAgain()
    {
        using var cluster = Cluster.Builder().AddContactPoint("127.0.0.1").Build();
        var (database, redis) = CreateRedis();
        var (service, session, clock) = CreateService(cluster, redis);
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>())).ReturnsAsync(MappingRows(clock.Now));
        (await service.GetAllTagToBitMappings()).Should().ContainSingle();
        clock.Advance(TimeSpan.FromMinutes(1));
        var peer = System.Text.Json.JsonSerializer.Serialize(new
        {
            ReadAt = clock.GetUtcNow(),
            Entries = new[] { new BitTagMappingDbEntry { ItemTag = "PEER", LastUpdated = clock.Now, BitValue = 100 } }
        });
        database.Setup(d => d.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>())).ReturnsAsync((RedisValue)peer);
        (await service.GetAllTagToBitMappings()).Should().ContainSingle().Which.ItemTag.Should().Be("PEER");
        session.Verify(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>()), Times.Once);
    }

    [Test]
    public async Task RedisFailurePreservesTheScyllaResult()
    {
        using var cluster = Cluster.Builder().AddContactPoint("127.0.0.1").Build();
        var (database, redis) = CreateRedis();
        var redisError = new RedisConnectionException(ConnectionFailureType.UnableToConnect, "unavailable");
        database.Setup(d => d.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>())).ThrowsAsync(redisError);
        database.Setup(d => d.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(),
            It.IsAny<Expiration>(), It.IsAny<ValueCondition>(), It.IsAny<CommandFlags>())).ThrowsAsync(redisError);
        var (service, session, clock) = CreateService(cluster, redis);
        session.SetupSequence(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>()))
            .ReturnsAsync(MappingRows(clock.Now))
            .ThrowsAsync(new TimeoutException("Scylla read timed out"));

        (await service.GetAllTagToBitMappings()).Should().ContainSingle();
        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.ThrowsAsync<TimeoutException>(() => service.GetAllTagToBitMappings())!.Message.Should().Be("Scylla read timed out");
    }

    private static (Mock<IDatabase>, IConnectionMultiplexer) CreateRedis()
    {
        var database = new Mock<IDatabase>();
        var redis = new Mock<IConnectionMultiplexer>();
        redis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(database.Object);
        return (database, redis.Object);
    }

    private static (BitService, Mock<ISession>, ManualTimeProvider) CreateService(ICluster cluster,
        IConnectionMultiplexer? redis = null, ManualTimeProvider? clock = null)
    {
        var session = new Mock<ISession>();
        session.SetupGet(s => s.Cluster).Returns(cluster);
        var prepared = new Mock<PreparedStatement>();
        prepared.Setup(p => p.Bind(It.IsAny<object[]>())).Returns(() => new Mock<BoundStatement>().Object);
        session.Setup(s => s.PrepareAsync(It.IsAny<string>())).ReturnsAsync(prepared.Object);
        clock ??= new ManualTimeProvider(DateTime.UtcNow);
        return (new BitService(session.Object, new Table<BitTagMappingDbEntry>(session.Object), null, clock, redis), session, clock);
    }

    private static RowSet MappingRows(DateTime updatedAt)
    {
        var row = new Mock<Row>();
        row.Setup(r => r.GetValue<string>(0)).Returns("KAT_FLOWER");
        row.Setup(r => r.GetValue<long>(1)).Returns(500);
        row.Setup(r => r.GetValue<DateTime>(2)).Returns(updatedAt);
        IEnumerable<Row> rows = [row.Object];
        var result = new Mock<RowSet> { CallBase = true };
        result.Setup(r => r.GetEnumerator()).Returns(rows.GetEnumerator);
        result.Object.Columns =
        [
            new() { Name = nameof(BitTagMappingDbEntry.ItemTag), Type = typeof(string), Index = 0 },
            new() { Name = nameof(BitTagMappingDbEntry.BitValue), Type = typeof(long), Index = 1 },
            new() { Name = nameof(BitTagMappingDbEntry.LastUpdated), Type = typeof(DateTime), Index = 2 }
        ];
        return result.Object;
    }
}
