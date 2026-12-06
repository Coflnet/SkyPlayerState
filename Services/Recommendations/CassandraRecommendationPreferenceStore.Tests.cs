using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Cassandra;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class CassandraRecommendationPreferenceStoreTests
{
    private readonly List<IStatement> executed = [];

    private CassandraRecommendationPreferenceStore Store()
    {
        var session = new Mock<ISession>();
        session.SetupGet(s => s.Keyspace).Returns("test");
        var prepared = new Mock<PreparedStatement>();
        prepared.Setup(p => p.Bind(It.IsAny<object[]>())).Returns(() => new Mock<BoundStatement>().Object);
        session.Setup(s => s.PrepareAsync(It.IsAny<string>())).ReturnsAsync(prepared.Object);
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>())).Callback<IStatement>(executed.Add).ReturnsAsync(new RowSet());
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>()))
            .Callback<IStatement, string>((st, _) => executed.Add(st)).ReturnsAsync(new RowSet());
        return new CassandraRecommendationPreferenceStore(session.Object, new ManualTimeProvider(Now),
            NullLogger<CassandraRecommendationPreferenceStore>.Instance);
    }

    [Test]
    public async Task EveryPreferenceStatement_UsesLocalQuorum()
    {
        var store = Store();

        await store.Get(Uuid);
        await store.Set(Uuid, "forge", "", true, null);
        await store.Clear(Uuid, "forge", null);
        await store.Clear(Uuid, "forge", "forge:fill");
        await store.DeletePlayer(Uuid);

        var bound = executed.FindAll(s => s is BoundStatement);
        bound.Should().HaveCount(5);
        bound.Should().OnlyContain(s => s.ConsistencyLevel == ConsistencyLevel.LocalQuorum);
    }

    [Test]
    public void SchemaSetupRetry_IsShort()
    {
        CassandraRecommendationPreferenceStore.InitRetryDelay.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(30));
    }
}

public class CassandraRecommendationPreferenceStoreWarmupTests
{
    private int prepareCalls, inFlight, maxInFlight, schemaQueries;

    [SetUp]
    public void Reset() => prepareCalls = inFlight = maxInFlight = schemaQueries = 0;

    private CassandraRecommendationPreferenceStore Store(bool failFirstWarm = false)
    {
        var session = new Mock<ISession>();
        session.SetupGet(s => s.Keyspace).Returns("test");
        var prepared = new Mock<PreparedStatement>();
        prepared.Setup(p => p.Bind(It.IsAny<object[]>())).Returns(() => new Mock<BoundStatement>().Object);
        var failures = failFirstWarm ? 1 : 0;
        session.Setup(s => s.PrepareAsync(It.IsAny<string>())).Returns(async () =>
        {
            var now = System.Threading.Interlocked.Increment(ref inFlight);
            System.Threading.Interlocked.Increment(ref prepareCalls);
            maxInFlight = Math.Max(maxInFlight, now);
            await Task.Delay(50);
            System.Threading.Interlocked.Decrement(ref inFlight);
            if (System.Threading.Interlocked.Decrement(ref failures) >= 0)
                throw new InvalidOperationException("cassandra down");
            return prepared.Object;
        });
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>())).Callback<IStatement>(st =>
        {
            if (st is SimpleStatement simple && simple.QueryString.Contains("system_schema"))
                schemaQueries++;
        }).ReturnsAsync(new RowSet());
        return new CassandraRecommendationPreferenceStore(session.Object, new ManualTimeProvider(Now),
            NullLogger<CassandraRecommendationPreferenceStore>.Instance);
    }

    [Test]
    public async Task Warm_PreparesAllStatementsConcurrently_WithoutSchemaQuery_AndFirstGetDoesNotSetUpAgain()
    {
        var store = Store();

        await store.Warm();
        var afterWarm = prepareCalls;
        await store.Get(Uuid);

        afterWarm.Should().Be(5);
        prepareCalls.Should().Be(5, "the first Get uses the warmed statements");
        maxInFlight.Should().BeGreaterThan(1, "the prepares overlap");
        schemaQueries.Should().Be(0, "an existing table needs no schema query");
    }

    [Test]
    public async Task Warm_Failure_DoesNotThrow_AndTheFirstUseRetriesAfterTheDelay()
    {
        var store = Store(failFirstWarm: true);
        var original = CassandraRecommendationPreferenceStore.InitRetryDelay;
        CassandraRecommendationPreferenceStore.InitRetryDelay = TimeSpan.Zero;
        try
        {
            await store.Warm();
            await store.Get(Uuid);
        }
        finally
        {
            CassandraRecommendationPreferenceStore.InitRetryDelay = original;
        }
    }

    [Test]
    public async Task WarmupService_RunsTheStoreWarmup_AndSurvivesAFailingOne()
    {
        var store = new Mock<IWarmable>();
        store.Setup(s => s.Warm()).Returns(Task.CompletedTask);
        await new PreferenceStoreWarmup(store.Object, NullLogger<PreferenceStoreWarmup>.Instance).StartAsync(default);
        store.Verify(s => s.Warm(), Times.Once);

        var broken = new Mock<IWarmable>();
        broken.Setup(s => s.Warm()).ThrowsAsync(new Exception("boom"));
        var act = () => new PreferenceStoreWarmup(broken.Object, NullLogger<PreferenceStoreWarmup>.Instance).StartAsync(default);
        await act.Should().NotThrowAsync();
    }
}
