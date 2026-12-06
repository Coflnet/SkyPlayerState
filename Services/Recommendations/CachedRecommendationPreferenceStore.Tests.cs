using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class CachedRecommendationPreferenceStoreTests
{
    /// <summary>The shared "redis": two cache instances using it behave like two pods.</summary>
    private sealed class FakeVersions : IPreferenceVersions
    {
        private readonly ConcurrentDictionary<Guid, string> tokens = new();
        public bool Down;
        public int Gets;

        public Task<string> Current(Guid playerUuid)
        {
            Gets++;
            if (Down)
                throw new InvalidOperationException("redis down");
            return Task.FromResult(tokens.GetOrAdd(playerUuid, _ => Guid.NewGuid().ToString("N")));
        }

        public Task Bump(Guid playerUuid)
        {
            if (Down)
                throw new InvalidOperationException("redis down");
            tokens[playerUuid] = Guid.NewGuid().ToString("N");
            return Task.CompletedTask;
        }

        public Task Remove(Guid playerUuid)
        {
            tokens.TryRemove(playerUuid, out _);
            return Task.CompletedTask;
        }

        public bool Has(Guid playerUuid) => tokens.ContainsKey(playerUuid);
    }

    private sealed class CountingStore(IRecommendationPreferenceStore inner) : IRecommendationPreferenceStore
    {
        public int Reads;
        public Task<RecommendationPreferences> Get(Guid playerUuid) { Reads++; return inner.Get(playerUuid); }
        public Task Set(Guid playerUuid, string kind, string itemId, bool disabled, DateTime? snoozedUntil) => inner.Set(playerUuid, kind, itemId, disabled, snoozedUntil);
        public Task Clear(Guid playerUuid, string kind, string itemId) => inner.Clear(playerUuid, kind, itemId);
        public Task DeletePlayer(Guid playerUuid) => inner.DeletePlayer(playerUuid);
    }

    private FakeVersions versions;
    private ManualTimeProvider clock;
    private CountingStore cassandra;

    [SetUp]
    public void Setup()
    {
        versions = new FakeVersions();
        clock = new ManualTimeProvider(Now);
        cassandra = new CountingStore(new InMemoryRecommendationPreferenceStore(clock));
    }

    private CachedRecommendationPreferenceStore Pod()
        => new(cassandra, versions, clock, NullLogger<CachedRecommendationPreferenceStore>.Instance);

    [Test]
    public async Task SecondGet_WithinTtl_DoesNotReadCassandra()
    {
        var pod = Pod();

        await pod.Get(Uuid);
        await pod.Get(Uuid);

        cassandra.Reads.Should().Be(1);
    }

    [Test]
    public async Task Get_AfterTtl_ReadsAgain()
    {
        var pod = Pod();
        await pod.Get(Uuid);

        clock.Advance(PreferenceCacheRules.Ttl + TimeSpan.FromSeconds(1));
        await pod.Get(Uuid);

        cassandra.Reads.Should().Be(2);
    }

    [Test]
    public async Task WriteOnAnotherPod_IsSeenAtOnce()
    {
        var reader = Pod();
        var writer = Pod();
        (await reader.Get(Uuid)).Entries.Should().BeEmpty();

        await writer.Set(Uuid, "forge", "", true, null);

        (await reader.Get(Uuid)).Entries.Should().ContainSingle(e => e.Kind == "forge" && e.Disabled);
        await writer.Clear(Uuid, "forge", null);
        (await reader.Get(Uuid)).Entries.Should().BeEmpty();
    }

    [Test]
    public async Task OwnWrite_IsSeenAtOnce_EvenWhenTheVersionCouldNotBeBumped()
    {
        var pod = Pod();
        await pod.Get(Uuid);

        versions.Down = true;
        await pod.Set(Uuid, "forge", "", true, null);
        versions.Down = false;

        (await pod.Get(Uuid)).Entries.Should().ContainSingle();
    }

    [Test]
    public async Task RedisDown_ReadsCassandraEveryTime_AndDoesNotThrow()
    {
        var pod = Pod();
        versions.Down = true;

        await pod.Get(Uuid);
        await pod.Get(Uuid);

        cassandra.Reads.Should().Be(2);
    }

    [Test]
    public async Task DeletePlayer_RemovesTheEntriesAndTheVersionKey()
    {
        var pod = Pod();
        await pod.Set(Uuid, "forge", "", true, null);
        await pod.Get(Uuid);
        versions.Has(Uuid).Should().BeTrue();

        await pod.DeletePlayer(Uuid);

        versions.Has(Uuid).Should().BeFalse("the per-player redis key goes with the player's data");
        (await pod.Get(Uuid)).Entries.Should().BeEmpty();
    }

    [Test]
    public async Task Get_ReturnsACopy_SoCallersCannotChangeTheCache()
    {
        var pod = Pod();
        await pod.Set(Uuid, "forge", "", true, null);
        (await pod.Get(Uuid)).Entries.Clear();

        (await pod.Get(Uuid)).Entries.Should().ContainSingle();
    }
}
