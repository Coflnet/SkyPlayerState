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
