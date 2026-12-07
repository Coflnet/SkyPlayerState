using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Recommendations;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class PlacedMinionCacheTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private CountingMinionStore store = null!;
    private ManualTimeProvider clock = null!;
    private PlacedMinionCache cache = null!;

    [SetUp]
    public void Setup()
    {
        store = new();
        store.Rows[Profile] = [new PlacedMinion { GeneratorTag = "COAL_GENERATOR_5", SeenAt = T0 }];
        clock = new(T0);
        cache = new(store, clock);
    }

    [Test]
    public async Task SameStamp_AHundredTimes_ReadsOnce()
    {
        for (var i = 0; i < 100; i++)
            (await cache.Get(Profile, T0)).Rows.Should().HaveCount(1);

        store.Reads.Should().Be(1);
    }

    [Test]
    public async Task ConcurrentFirstReads_AreSingleFlight()
    {
        store.Gate = new TaskCompletionSource();

        var calls = Enumerable.Range(0, 50).Select(_ => cache.Get(Profile, T0)).ToList();
        store.Gate.SetResult();
        await Task.WhenAll(calls);

        store.Reads.Should().Be(1);
    }

    [Test]
    public async Task ChangedStamp_ReadsAgainAfterTheThrottle()
    {
        await cache.Get(Profile, T0);
        clock.Advance(PlacedMinionCache.MinRereadInterval);

        await cache.Get(Profile, T0.AddSeconds(30));

        store.Reads.Should().Be(2);
    }

    [Test]
    public async Task BurstOfStampChanges_WithinTheThrottle_ReadsOnce_AndServesTheCachedRows()
    {
        await cache.Get(Profile, T0);
        CachedMinions last = null!;
        for (var i = 1; i <= 8; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            last = await cache.Get(Profile, T0.AddSeconds(i * 2));
        }

        store.Reads.Should().Be(1, "the mod uploads every few seconds while a menu is open");
        last.Rows.Should().HaveCount(1);
        last.ThrottledUntil.Should().Be(T0 + PlacedMinionCache.MinRereadInterval);
    }

    [Test]
    public async Task Failure_IsRemembered60Seconds_ThenRetried()
    {
        store.Failure = new InvalidOperationException("scylla down");
        var first = async () => await cache.Get(Profile, T0);
        await first.Should().ThrowAsync<InvalidOperationException>();
        clock.Advance(TimeSpan.FromSeconds(59));
        await first.Should().ThrowAsync<InvalidOperationException>();
        store.Reads.Should().Be(1, "within 60 s the failure is served from memory");

        clock.Advance(TimeSpan.FromSeconds(2));
        store.Failure = null;

        (await cache.Get(Profile, T0)).Rows.Should().HaveCount(1);
        store.Reads.Should().Be(2);
    }

    [Test]
    public async Task IdleProfiles_ExpireAfterSixHours()
    {
        await cache.Get(Profile, T0);
        clock.Advance(PlacedMinionCache.IdleExpiry + TimeSpan.FromMinutes(5));

        await cache.Get(Guid.NewGuid(), T0);

        cache.Count.Should().Be(1);
    }

    [Test]
    public async Task ProfileCount_IsCapped()
    {
        for (var i = 0; i < PlacedMinionCache.MaxProfiles + 50; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(1));
            await cache.Get(Guid.NewGuid(), T0);
        }

        cache.Count.Should().BeLessThanOrEqualTo(PlacedMinionCache.MaxProfiles + 1);
    }

    [Test]
    public async Task FailedRead_ServesTheRowsReadBefore_AndDoesNotThrow()
    {
        await cache.Get(Profile, T0);
        clock.Advance(PlacedMinionCache.MinRereadInterval);
        store.Failure = new InvalidOperationException("scylla down");

        var first = await cache.Get(Profile, T0.AddSeconds(30));
        var cachedFailure = await cache.Get(Profile, T0.AddSeconds(31));

        first.Rows.Should().HaveCount(1);
        cachedFailure.Rows.Should().HaveCount(1);
        cachedFailure.ThrottledUntil.Should().NotBeNull();
    }

    [Test]
    public async Task OverTheCap_EvictsDownToNinetyPercent_InOneBatch()
    {
        for (var i = 0; i < PlacedMinionCache.MaxProfiles + 5; i++)
        {
            store.Rows[Guid.NewGuid()] = [];
        }
        var ids = store.Rows.Keys.ToList();
        foreach (var id in ids)
            await cache.Get(id, T0);
        clock.Advance(TimeSpan.FromMinutes(2));

        await cache.Get(Profile, T0);

        cache.Count.Should().BeLessThan(PlacedMinionCache.MaxProfiles * 9 / 10 + 10, "one batch evicted a tenth, so the next calls do not sort again");
    }
}
