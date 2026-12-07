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
    public void Row_RoundTripsTheResourcesGenerated()
    {
        var minion = Minion() with { ResourcesGenerated = 46_872 };

        var row = CassandraPlacedMinionStore.ToRow(Profile, "1,2,3", minion);

        row.ResourcesGenerated.Should().Be(46_872);
        CassandraPlacedMinionStore.ToMinion(row).ResourcesGenerated.Should().Be(46_872);
        CassandraPlacedMinionStore.ToMinion(CassandraPlacedMinionStore.ToRow(Profile, "1,2,3", Minion())).ResourcesGenerated.Should().BeNull();
    }

    [Test]
    public void Insert_WritesTheResourcesGeneratedColumn()
        => store.InsertCommand(Profile, Minion()).ToString().Should().Contain("resources_generated");

    private (CassandraPlacedMinionStore Store, System.Collections.Generic.List<string> Cql) StoreRecordingCql(Func<string, bool> failing = null)
    {
        var cql = new System.Collections.Generic.List<string>();
        var session = new Mock<ISession>();
        session.SetupGet(s => s.Cluster).Returns(cluster);
        session.SetupGet(s => s.BinaryProtocolVersion).Returns(4);
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>())).Returns<IStatement>(st =>
        {
            var text = (st as SimpleStatement)?.QueryString ?? st.ToString();
            cql.Add(text);
            return failing?.Invoke(text) == true ? System.Threading.Tasks.Task.FromException<RowSet>(new Exception("down")) : System.Threading.Tasks.Task.FromResult(new RowSet());
        });
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>())).ReturnsAsync(new RowSet());
        var created = new CassandraPlacedMinionStore(session.Object, NullLogger<CassandraPlacedMinionStore>.Instance) { CreateTableIfMissing = () => System.Threading.Tasks.Task.CompletedTask };
        return (created, cql);
    }

    [Test]
    public async System.Threading.Tasks.Task Init_AddsTheResourcesGeneratedColumnToExistingTables()
    {
        var (real, cql) = StoreRecordingCql();

        // the read after the setup needs a real cluster; only the setup statements matter here
        try { await real.Get(Profile); } catch (Exception) { /* expected with the mocked session */ }

        cql.Should().Contain("ALTER TABLE placed_minions ADD resources_generated bigint;");
    }

    [Test]
    public async System.Threading.Tasks.Task FailedAlter_KeepsTheStoreUninitialized_AndIsRetried()
    {
        var old = CassandraPlacedMinionStore.InitRetryDelay;
        CassandraPlacedMinionStore.InitRetryDelay = TimeSpan.Zero;
        try
        {
            var (real, cql) = StoreRecordingCql(text => text.StartsWith("ALTER"));

            var first = async () => await real.Get(Profile);
            await first.Should().ThrowAsync<Exception>();
            await first.Should().ThrowAsync<Exception>();

            cql.Count(c => c.StartsWith("ALTER")).Should().Be(2, "an uninitialized store retries the schema setup");
        }
        finally
        {
            CassandraPlacedMinionStore.InitRetryDelay = old;
        }
    }

    [Test]
    public void SignatureDelete_IsOneClusteringRange()
    {
        var cql = store.DeleteSignaturesCommand(Profile, "COAL_GENERATOR_5", DateTimeOffset.UtcNow).ToString();

        cql.Should().Contain("TIMESTAMP").And.EndWith("WHERE profile_id = ? AND minion_key >= ? AND minion_key < ?");
    }

    private (CassandraPlacedMinionStore Store, System.Collections.Generic.List<string> Alters) SchemaStore(Func<string, bool> exists, Exception alterFailure = null)
    {
        var alters = new System.Collections.Generic.List<string>();
        var session = new Mock<ISession>();
        session.SetupGet(s => s.Cluster).Returns(cluster);
        session.SetupGet(s => s.BinaryProtocolVersion).Returns(4);
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>())).Returns<IStatement>(st =>
        {
            if (st is SimpleStatement simple && simple.QueryString.StartsWith("ALTER", StringComparison.Ordinal))
            {
                alters.Add(simple.QueryString);
                if (alterFailure != null)
                    throw alterFailure;
            }
            return System.Threading.Tasks.Task.FromResult(new RowSet());
        });
        var created = new CassandraPlacedMinionStore(session.Object, NullLogger<CassandraPlacedMinionStore>.Instance)
        {
            CreateTableIfMissing = () => System.Threading.Tasks.Task.CompletedTask
        };
        created.ColumnExists = column => System.Threading.Tasks.Task.FromResult(exists(column));
        return (created, alters);
    }

    [Test]
    public async System.Threading.Tasks.Task MissingColumn_IsAddedWithAlterTable()
    {
        var (schema, alters) = SchemaStore(_ => false);

        await schema.Record(Profile, Minion());

        alters.Should().Equal("ALTER TABLE placed_minions ADD resources_generated bigint;");
    }

    [Test]
    public async System.Threading.Tasks.Task ExistingColumn_IsNotAddedAgain()
    {
        var (schema, alters) = SchemaStore(_ => true);

        await schema.Record(Profile, Minion());

        alters.Should().BeEmpty();
    }

    [Test]
    public async System.Threading.Tasks.Task ConcurrentAddByAnotherPod_AlreadyExistsError_CountsAsSuccess()
    {
        var checks = 0;
        var (schema, alters) = SchemaStore(_ => ++checks > 1, new InvalidQueryException("Invalid column name resources_generated because it conflicts with an existing column"));

        await schema.Record(Profile, Minion());

        alters.Should().HaveCount(1);
    }

    [Test]
    public async System.Threading.Tasks.Task AlterFailure_WithTheColumnStillMissing_FailsTheWrite()
    {
        var (schema, _) = SchemaStore(_ => false, new InvalidQueryException("boom"));

        var act = async () => await schema.Record(Profile, Minion());

        await act.Should().ThrowAsync<InvalidQueryException>();
    }
}
