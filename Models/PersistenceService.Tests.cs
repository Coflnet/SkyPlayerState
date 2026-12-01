using System;
using System.Linq;
using System.Collections.Generic;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Services;
using MessagePack;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Models;

public class PersistenceServiceTests
{
    private static readonly MessagePackSerializerOptions Options =
        MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4Block);

    [Test]
    public void InventoryReadsLegacyLimitsValueAtKeyEleven()
    {
        var playerUuid = Guid.NewGuid();
        var profileUuid = Guid.NewGuid();
        var legacyState = new LegacyStateObject
        {
            PlayerId = "player",
            McInfo = new McInfo { Uuid = playerUuid },
            Profiles = new() { new Profile { Uuid = profileUuid } },
            Limits = new LegacyLimitsSummary
            {
                Bazaar = new(),
                AuctionHouse = new(),
                Trade = new()
            }
        };
        var inventory = new Inventory
        {
            Serialized = MessagePackSerializer.Serialize(legacyState, Options)
        };

        var state = inventory.GetStateObject();

        Assert.That(state.PlayerId, Is.EqualTo("player"));
        Assert.That(state.McInfo.Uuid, Is.EqualTo(playerUuid));
        Assert.That(state.Profiles[0].Uuid, Is.EqualTo(profileUuid));
        Assert.That(state.LastTab, Is.Empty);
    }

    [Test]
    public void BazaarExpiryClaimsAndObservationTimeSurvivePersistenceAndCopies()
    {
        var time = DateTime.UtcNow;
        var original = new StateObject { BazaarUpdatedAt = time, BazaarObservedAt = time.AddSeconds(-1), BazaarOffers = new() { new() {
            ItemName = "Gill Membrane", Amount = 1024, FilledAmount = 1024,
            ClaimedAmount = 512, PendingObservedClaims = 256, IsExpired = true, Created = time.AddDays(-1)
        } } };
        var stored = new Inventory(new StateObject(original)).GetStateObject();
        Assert.That(stored.BazaarUpdatedAt, Is.EqualTo(time));
        Assert.That(stored.BazaarObservedAt, Is.EqualTo(time.AddSeconds(-1)));
        Assert.That(stored.BazaarOffers[0].IsExpired, Is.True);
        Assert.That(stored.BazaarOffers[0].ClaimedAmount, Is.EqualTo(512));
        Assert.That(stored.BazaarOffers[0].PendingObservedClaims, Is.EqualTo(256));
        Assert.That(stored.BazaarOffers[0].FilledAmount, Is.EqualTo(1024));
    }

    [Test]
    public void ClosedBazaarIdentitiesSurvivePersistenceAndOldStatesDefaultToEmpty()
    {
        var time = DateTime.UtcNow;
        var state = new StateObject { ClosedBazaarOffers = new() { new() {
            ItemTag = "COAL", Amount = 64, FilledAmount = 64, ClaimedAmount = 64,
            Created = time.AddDays(-8), ClosedAt = time, IsExpired = true } } };
        var restored = new Inventory(new StateObject(state)).GetStateObject();
        Assert.That(restored.ClosedBazaarOffers.Single().ClosedAt, Is.EqualTo(time));
        Assert.That(restored.ClosedBazaarOffers.Single().ClaimedAmount, Is.EqualTo(64));
        var legacy = new Inventory { Serialized = MessagePackSerializer.Serialize(new StateObjectBeforeKnownItemUuids(), Options) }.GetStateObject();
        Assert.That(legacy.ClosedBazaarOffers, Is.Empty);
    }

    [Test]
    public void InventoryStillRoundTripsCurrentLastTab()
    {
        var inventory = new Inventory(new StateObject
        {
            PlayerId = "player",
            LastTab = new[] { "first", "second" }
        });

        Assert.That(inventory.GetStateObject().LastTab, Is.EqualTo(new[] { "first", "second" }));
    }

    [Test]
    public void KnownItemUuidsCapSurvivesPersistenceAndCopyRoundTrip()
    {
        var original = new StateObject { PlayerId = "player" };
        for (var i = 0; i < 1100; i++)
            CollectionListener.RegisterKnownItemUuids(original, new ChestView { Items = new()
            {
                new Item { Tag = "SOMETHING", ItemName = "Something",
                    ExtraAttributes = new Dictionary<string, object> { { "uuid", Guid.NewGuid().ToString() } } }
            } });
        Assert.That(original.KnownItemUuids, Has.Count.EqualTo(1024));

        var stored = new Inventory(new StateObject(original)).GetStateObject();

        Assert.That(stored.KnownItemUuids, Has.Count.EqualTo(1024));
        Assert.That(stored.KnownItemUuids, Is.EqualTo(original.KnownItemUuids));
    }

    /// <summary>
    /// Mirrors <see cref="LegacyStateObject"/>'s role but for the field added in this task (Key 16,
    /// <see cref="StateObject.KnownItemUuids"/>) - everything up to (and including) Key 15 present,
    /// Key 16 simply absent, exactly like a state persisted before this task shipped.
    /// </summary>
    [MessagePackObject(AllowPrivate = true)]
    internal class StateObjectBeforeKnownItemUuids
    {
        [Key(0)] public List<Item> Inventory = new();
        [Key(1)] public List<List<Item>> Storage = new();
        [Key(2)] public Queue<ChestView> RecentViews = new();
        [Key(3)] public Queue<ChatMessage> ChatHistory = new();
        [Key(4)] public Queue<PurseUpdate> PurseHistory = new();
        [Key(5)] public McInfo McInfo = new();
        [Key(6)] public string PlayerId = string.Empty;
        [Key(7)] public List<Profile> Profiles = new();
        [Key(8)] public List<Offer> BazaarOffers = new();
        [Key(9)] public ExtractedInfo ExtractedInfo = new();
        [Key(10)] public StateSettings Settings = new();
        [Key(11)] public string[] LastTab = Array.Empty<string>();
        [Key(12)] public Dictionary<string, int> ItemsCollectedRecently = new();
        [Key(13)] public HashSet<Achievement> UnlockedAchievements = new();
        [Key(14)] public DateTime BazaarUpdatedAt;
        [Key(15)] public DateTime BazaarObservedAt;
        // Key 16 (KnownItemUuids) intentionally absent.
    }

    [Test]
    public void OldPersistedStateWithoutKnownItemUuidsFieldStillLoads()
    {
        var old = new StateObjectBeforeKnownItemUuids { PlayerId = "legacy-player" };
        var serialized = MessagePackSerializer.Serialize(old, Options);

        var state = MessagePackSerializer.Deserialize<StateObject>(serialized, Options);

        Assert.That(state.PlayerId, Is.EqualTo("legacy-player"));
        // A key missing from the serialized array leaves the property at its field-initializer
        // default (empty, not null) rather than throwing - verified here rather than assumed.
        Assert.That(state.KnownItemUuids, Is.Not.Null.And.Empty);
        // the listener helper must still work against such a state regardless (defensive ??= lazy-init)
        CollectionListener.RegisterKnownItemUuids(state, new ChestView { Items = new()
        {
            new Item { Tag = "SOMETHING", ItemName = "Something",
                ExtraAttributes = new Dictionary<string, object> { { "uuid", Guid.NewGuid().ToString() } } }
        } });
        Assert.That(state.KnownItemUuids, Has.Count.EqualTo(1));
    }

    [Test]
    public async System.Threading.Tasks.Task RedisSyncWaitsForPlayerLockSoCopyNeverSeesMidUpdateMutation()
    {
        var database = new Moq.Mock<StackExchange.Redis.IDatabase>();
        byte[]? written = null;
        var stored = new System.Threading.Tasks.TaskCompletionSource();
        database.Setup(d => d.StringSetAsync(It.IsAny<StackExchange.Redis.RedisKey>(), It.IsAny<StackExchange.Redis.RedisValue>(),
                It.IsAny<StackExchange.Redis.Expiration>(), It.IsAny<StackExchange.Redis.ValueCondition>(), It.IsAny<StackExchange.Redis.CommandFlags>()))
            .Callback((StackExchange.Redis.RedisKey k, StackExchange.Redis.RedisValue v, StackExchange.Redis.Expiration t, StackExchange.Redis.ValueCondition c, StackExchange.Redis.CommandFlags f) =>
            {
                written = (byte[])v!;
                stored.TrySetResult();
            })
            .ReturnsAsync(true);
        var redis = new Moq.Mock<StackExchange.Redis.IConnectionMultiplexer>();
        redis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(database.Object);
        var service = new PersistenceService(new Moq.Mock<ICassandraService>().Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PersistenceService>.Instance, redis.Object);
        var state = new StateObject { PlayerId = "lockedPlayer" };
        state.PurseHistory.Enqueue(new PurseUpdate { Amount = 1 });

        // an update is in progress and holds the lock
        await state.Lock.WaitAsync();
        var save = service.SaveStateObject(state);
        await System.Threading.Tasks.Task.Delay(100);
        Assert.That(stored.Task.IsCompleted, Is.False, "state was copied while an update held the lock");
        state.PurseHistory.Enqueue(new PurseUpdate { Amount = 2 });
        state.Lock.Release();

        await stored.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try { await save; } catch { /* cassandra is not available in this test */ }
        var copy = new Inventory { Serialized = written! }.GetStateObject();
        Assert.That(copy.PurseHistory.Select(p => p.Amount), Is.EqualTo(new[] { 1d, 2d }));
    }

    [Test]
    public async System.Threading.Tasks.Task ForceSaveThatFinishesLateWritesTheStateItWasGiven()
    {
        var (service, connect, inserted, _) = ServiceWithPendingTable();
        var state = new StateObject { PlayerId = "latePlayer" };
        state.McInfo.Name = "given";

        var save = service.ForceSave(state);
        state.McInfo.Name = "newer";
        connect();
        await save.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(new Inventory { Serialized = inserted.Single() }.GetStateObject().McInfo.Name, Is.EqualTo("given"));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    public async System.Threading.Tasks.Task BackgroundSavesSkipUnfinishedStatesOnlyDuringShutdown(bool stopping, int expectedWrites)
    {
        var (service, connect, inserted, redisWrites) = ServiceWithPendingTable();
        connect();
        var state = new StateObject { PlayerId = "unfinishedPlayer" };
        // new members are used by name, so this file also compiles on the base version
        var unfinished = (HashSet<UpdateMessage>)typeof(StateObject).GetField("UnfinishedUpdates")!.GetValue(state)!;
        unfinished.Add(new UpdateMessage());
        if (stopping)
            typeof(PersistenceService).GetMethod("StopSavingUnfinishedStates")!.Invoke(service, null);

        await service.SaveStateObject(state);

        Assert.That(inserted, Has.Count.EqualTo(expectedWrites));
        Assert.That(redisWrites(), Is.EqualTo(expectedWrites));
    }

    [Test]
    public void UnfinishedUpdatesAreNotSerializedAsJson()
    {
        // the api uses the same option, see Startup
        var json = System.Text.Json.JsonSerializer.Serialize(new StateObject(),
            new System.Text.Json.JsonSerializerOptions { IncludeFields = true });

        Assert.That(json, Does.Contain("\"PlayerId\"").And.Not.Contain("UnfinishedUpdates"));
    }

    internal static (PersistenceService Service, Action Connect, List<byte[]> Inserted, Func<int> RedisWrites) ServiceWithPendingTable()
    {
        var inserted = new List<byte[]>();
        var prepared = new Mock<global::Cassandra.PreparedStatement>();
        prepared.Setup(p => p.Bind(It.IsAny<object[]>()))
            .Callback((object[] values) => inserted.Add(values.OfType<byte[]>().Single()))
            .Returns(new Mock<global::Cassandra.BoundStatement>().Object);
        var session = new Mock<global::Cassandra.ISession>();
        session.Setup(s => s.PrepareAsync(It.IsAny<string>())).ReturnsAsync(prepared.Object);
        session.Setup(s => s.ExecuteAsync(It.IsAny<global::Cassandra.IStatement>(), It.IsAny<string>()))
            .ReturnsAsync(new global::Cassandra.RowSet());
        session.SetupGet(s => s.Cluster).Returns(global::Cassandra.Cluster.Builder().AddContactPoint("127.0.0.1").Build());
        var database = new Mock<StackExchange.Redis.IDatabase>();
        var redis = new Mock<StackExchange.Redis.IConnectionMultiplexer>();
        redis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(database.Object);
        var service = new PersistenceService(new Mock<ICassandraService>().Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PersistenceService>.Instance, redis.Object);

        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var tableLock = (System.Threading.SemaphoreSlim)typeof(PersistenceService).GetField("tableLock", hidden)!.GetValue(service)!;
        tableLock.Wait();
        void Connect()
        {
            var mapping = new global::Cassandra.Mapping.MappingConfiguration()
                .Define(new global::Cassandra.Mapping.Map<Inventory>().PartitionKey(t => t.PlayerId));
            typeof(PersistenceService).GetField("_table", hidden)!.SetValue(service,
                new global::Cassandra.Data.Linq.Table<Inventory>(session.Object, mapping, "skyPlayerState"));
            tableLock.Release();
        }
        return (service, Connect, inserted, () => database.Invocations.Count(i => i.Method.Name == "StringSetAsync"));
    }
}
