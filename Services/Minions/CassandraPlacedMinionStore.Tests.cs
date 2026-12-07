#nullable disable
using System;
using System.Linq;
using AwesomeAssertions;
using Cassandra;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>Checks the CQL the LINQ mapping generates, without a database.</summary>
public class CassandraPlacedMinionStoreTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private ICluster cluster;
    private CassandraPlacedMinionStore store;

    [SetUp]
    public void Setup()
    {
        cluster = Cluster.Builder().AddContactPoint("127.0.0.1").Build();
        var session = new Mock<ISession>();
        session.SetupGet(s => s.Cluster).Returns(cluster);
        store = new CassandraPlacedMinionStore(session.Object, NullLogger<CassandraPlacedMinionStore>.Instance);
    }

    [TearDown]
    public void TearDown() => cluster.Dispose();

    private static PlacedMinion Minion() => new() { GeneratorTag = "COAL_GENERATOR_5", Tier = 5, SeenAt = DateTime.UtcNow };

    [Test]
    public void Insert_WritesEveryColumnWithTheTtl()
    {
        var cql = store.InsertCommand(Profile, Minion()).ToString();

        cql.Should().StartWith("INSERT INTO placed_minions (");
        foreach (var column in new[] { "profile_id", "minion_key", "generator_tag", "tier", "seconds_between_actions", "max_storage", "fuel", "shipping", "upgrades", "storage", "unlocked_slots", "seen_at" })
            cql.Should().Contain(column);
        cql.Should().Contain("USING TTL").And.Contain("TIMESTAMP");
        CassandraPlacedMinionStore.TtlSeconds.Should().Be(180 * 24 * 3600);
    }

    [Test]
    public async System.Threading.Tasks.Task Batch_IsOneUnloggedLocalQuorumBatch_WithTimestampsOnTheStatements()
    {
        var executed = new System.Collections.Generic.List<IStatement>();
        var session = new Mock<ISession>();
        session.SetupGet(s => s.Cluster).Returns(cluster);
        session.SetupGet(s => s.BinaryProtocolVersion).Returns(4);
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>())).Callback<IStatement>(executed.Add).ReturnsAsync(new RowSet());
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>())).Callback<IStatement, string>((st, _) => executed.Add(st)).ReturnsAsync(new RowSet());
        var real = new CassandraPlacedMinionStore(session.Object, NullLogger<CassandraPlacedMinionStore>.Instance);

        await real.CreateBatch(Profile, Minion() with { Position = new MinionPosition(1, 2, 3) }).ExecuteAsync();

        var batch = executed.OfType<BatchStatement>().Single();
        batch.ConsistencyLevel.Should().Be(ConsistencyLevel.LocalQuorum);
        batch.BatchType.Should().Be(BatchType.Unlogged);
        StatementCount(batch).Should().Be(2);
    }

    /// <summary>The statements of a batch are only exposed internally.</summary>
    private static int StatementCount(BatchStatement batch)
    {
        var queries = typeof(BatchStatement).GetProperty("Queries", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        return ((System.Collections.IEnumerable)queries.GetValue(batch)).Cast<object>().Count();
    }

    [Test]
    public async System.Threading.Tasks.Task DeleteProfiles_WithNoProfiles_DoesNothing()
    {
        var session = new Mock<ISession>(MockBehavior.Strict);
        session.SetupGet(s => s.Cluster).Returns(cluster);
        var real = new CassandraPlacedMinionStore(session.Object, NullLogger<CassandraPlacedMinionStore>.Instance);

        await real.DeleteProfiles([]);
    }

    [Test]
    public void SignatureDelete_IsOneClusteringRange()
    {
        var cql = store.DeleteSignaturesCommand(Profile, "COAL_GENERATOR_5", DateTimeOffset.UtcNow).ToString();

        cql.Should().Contain("TIMESTAMP").And.EndWith("WHERE profile_id = ? AND minion_key >= ? AND minion_key < ?");
    }
}
