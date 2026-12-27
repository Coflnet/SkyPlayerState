using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Coflnet.Sky.Crafts.Client.Api;
using Coflnet.Sky.Crafts.Client.Model;
using Coflnet.Sky.PlayerState.Models;
using Moq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class ProfileForgeClientTests
{
    /// <summary>Answers from a function instead of the profile service and counts the requests.</summary>
    private sealed class FakeProfileClient(Func<CancellationToken, Task<ProfileForgeClient.ForgeData>> answer)
        : ProfileForgeClient(new ConfigurationBuilder().Build(), NullLogger<ProfileForgeClient>.Instance)
    {
        public int Requests;
        public DateTime Clock = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        protected override DateTime Now => Clock;

        protected override Task<ForgeData> Fetch(string playerId, string profile, CancellationToken ct)
        {
            Interlocked.Increment(ref Requests);
            return answer(ct);
        }
    }

    [Test]
    public async Task HangingProfileService_IsCutOffAtTheTimeout_AndNotAskedAgainRightAway()
    {
        // regression: one plan build waited 5.4 s on this lookup, with no timeout at all
        var client = new FakeProfileClient(_ => new TaskCompletionSource<ProfileForgeClient.ForgeData>().Task);

        var watch = Stopwatch.StartNew();
        var data = await client.GetForgeData("uuid", "current");

        watch.Elapsed.Should().BeLessThan(ProfileForgeClient.Timeout + TimeSpan.FromSeconds(1));
        data.HotMLevel.Should().Be(0);
        (await client.GetForgeData("uuid", "current")).HotMLevel.Should().Be(0);
        client.Requests.Should().Be(1, "a failure is remembered for a minute");
    }

    [Test]
    public async Task ConcurrentCallers_ShareOneRequest_AndTheAnswerIsCached()
    {
        var answer = new TaskCompletionSource<ProfileForgeClient.ForgeData>();
        var client = new FakeProfileClient(_ => answer.Task);

        var first = client.GetForgeData("uuid", "current");
        var second = client.GetForgeData("uuid", "current");
        answer.SetResult(new ProfileForgeClient.ForgeData { HotMLevel = 7 });

        (await first).HotMLevel.Should().Be(7);
        (await second).HotMLevel.Should().Be(7);
        (await client.GetForgeData("uuid", "current")).HotMLevel.Should().Be(7);
        client.Requests.Should().Be(1);
    }

    private static ForgeFlip Flip(string name, int requiredHotM) => new()
    {
        CraftData = new ProfitableCraft { ItemId = name, SellPrice = 2_000, CraftCost = 1_000, Volume = 1 },
        Duration = 3600, RequiredHotMLevel = requiredHotM, ProfitPerHour = 1_000
    };

    private static async Task<ForgeFlip> Served(Func<ForgeFlip> flip, float quickForgeSpeed)
    {
        var client = new FakeProfileClient(_ => Task.FromResult(new ProfileForgeClient.ForgeData { HotMLevel = 7, QuickForgeSpeed = quickForgeSpeed }));
        var forgeApi = new Mock<IForgeApi>();
        forgeApi.Setup(a => a.GetAllForgeAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => new List<ForgeFlip> { flip() });
        var service = new ForgeFlipService(forgeApi.Object, client);
        await service.GetForgeFlips("uuid", new ExtractedInfo());
        await Task.Delay(50); // the lookup runs in the background on a cold cache
        return (await service.GetForgeFlips("uuid", new ExtractedInfo())).Single();
    }

    [Test]
    public async Task PerCraftProfit_IsTakenFromTheDurationBeforeQuickForge()
    {
        // SkyCrafts: rate = per craft / max(duration + 100, 300) * 3600; quick forge shortens Duration but not the rate
        ForgeFlip WithForgedIngredient()
        {
            var flip = Flip("QUICK", 1); // 3000 s own recipe + 600 s ingredient = 3600 s
            flip.Duration = 3000;
            flip.CraftData.Ingredients = [new() { ForgeDuration = 600 }];
            return flip;
        }

        var served = await Served(WithForgedIngredient, quickForgeSpeed: 0.5f);

        served.Duration.Should().Be(1800);
        ForgeFlipProfit.PerCraft(served).Should().BeApproximately(1_000.0 * 3700 / 3600, 0.001);
        ForgeTask.ToPick(served, null).ProfitPerCraft.Should().BeApproximately(1_000.0 * 3700 / 3600, 0.001);
    }

    [Test]
    public async Task PerCraftProfit_WithoutQuickForge_IsTheRateOverTheFullCycle()
    {
        var served = await Served(() => Flip("PLAIN", 1), quickForgeSpeed: 0);

        ForgeFlipProfit.PerCraft(served).Should().BeApproximately(1_000.0 * 3700 / 3600, 0.001);
    }

    [Test]
    public async Task PerCraftProfit_IsUnknown_WhenTheRateWasReplacedByTheVolumeFallback()
    {
        ForgeFlip Absurd()
        {
            var flip = Flip("ABSURD", 1);
            flip.ProfitPerHour = 5_000_000_000;
            return flip;
        }

        var served = await Served(Absurd, quickForgeSpeed: 0.5f);

        served.ProfitPerHour.Should().BeLessThan(1_000_000_000, "the service replaced the rate by the daily volume");
        ForgeFlipProfit.PerCraft(served).Should().BeNull();
        ForgeTask.ToPick(served, null).ProfitPerCraft.Should().BeNull();
    }

    [Test]
    public async Task ALiveHotMTier_DoesNotLeakIntoTheCachedForgeData_OfTheNextCall()
    {
        // regression: GetForgeFlips wrote the live tier into the cached object, so the next call kept the old tier
        var client = new FakeProfileClient(_ => Task.FromResult(new ProfileForgeClient.ForgeData { HotMLevel = 2 }));
        var forgeApi = new Mock<IForgeApi>();
        forgeApi.Setup(a => a.GetAllForgeAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new List<ForgeFlip> { Flip("LOW", 1), Flip("HIGH", 5) });
        var service = new ForgeFlipService(forgeApi.Object, client);

        // the menu reading of the profile (the older profile independent field no longer raises the profile service's tier)
        var live = new ExtractedInfo { CurrentProfileId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001") };
        live.HotmTiers[live.CurrentProfileId] = new HotmTierReading { Tier = 7, Exact = true };
        var withTier7 = await service.GetForgeFlips("uuid", live);
        var withoutTier = await service.GetForgeFlips("uuid", new ExtractedInfo { CurrentProfileId = live.CurrentProfileId });

        withTier7.Select(f => f.CraftData.ItemId).Should().Equal("LOW", "HIGH");
        withoutTier.Select(f => f.CraftData.ItemId).Should().Equal("LOW");
        client.Requests.Should().Be(1);
    }

    [Test]
    public async Task AnotherProfileId_IsLookedUpAgain_InsteadOfReusingCurrentFromTheOldProfile()
    {
        var client = new FakeProfileClient(_ => Task.FromResult(new ProfileForgeClient.ForgeData { HotMLevel = 3 }));

        await client.GetForgeData("uuid", "current", Guid.NewGuid());
        await client.GetForgeData("uuid", "current", Guid.NewGuid());

        client.Requests.Should().Be(2);
    }

    [Test]
    public async Task ASynchronouslyFailingFetch_IsRetriedAfterAMinute_NotAfterTen()
    {
        // regression: the 1 min failure entry was written first and then overwritten by the 10 min entry
        var client = new FakeProfileClient(_ => throw new InvalidOperationException("profile service down"));

        (await client.GetForgeData("uuid", "current")).HotMLevel.Should().Be(0);
        client.Clock += TimeSpan.FromSeconds(30);
        await client.GetForgeData("uuid", "current");
        client.Requests.Should().Be(1);

        client.Clock += ProfileForgeClient.FailureCacheFor;
        await client.GetForgeData("uuid", "current");
        client.Requests.Should().Be(2);
    }

    [Test]
    public async Task ConcurrentMisses_FetchOnce()
    {
        var answer = new TaskCompletionSource<ProfileForgeClient.ForgeData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new FakeProfileClient(_ => answer.Task);

        var lookups = Enumerable.Range(0, 32).Select(_ => Task.Run(() => client.GetForgeData("uuid", "current"))).ToArray();
        answer.SetResult(new ProfileForgeClient.ForgeData { HotMLevel = 4 });

        (await Task.WhenAll(lookups)).Should().OnlyContain(d => d.HotMLevel == 4);
        client.Requests.Should().Be(1);
    }

    [Test]
    public async Task ExpiredEntries_AreSweptAtMostOncePerInterval()
    {
        var client = new FakeProfileClient(_ => Task.FromResult(new ProfileForgeClient.ForgeData()));
        await client.GetForgeData("a", "current");
        for (var i = 0; i < 20; i++)
            await client.GetForgeData($"p{i}", "current");
        client.Sweeps.Should().Be(1, "inserts within the interval do not scan the cache");

        client.Clock += ProfileForgeClient.CacheFor + TimeSpan.FromSeconds(1);
        await client.GetForgeData("b", "current");

        client.Sweeps.Should().Be(2);
        client.CachedCount.Should().Be(1, "only the entry added after the expiry is left");
    }

    [Test]
    public async Task GetForgeFlips_NeverWaitsForTheProfileService_AndUsesTheLiveTierUntilItLands()
    {
        // regression: a cold plan/focus build waited up to 2 s for sky-profiles (1.4 s in the production trace)
        var answer = new TaskCompletionSource<ProfileForgeClient.ForgeData>();
        var client = new FakeProfileClient(_ => answer.Task);
        var forgeApi = new Mock<IForgeApi>();
        forgeApi.Setup(a => a.GetAllForgeAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new List<ForgeFlip> { Flip("LOW", 1), Flip("HIGH", 5) });
        var service = new ForgeFlipService(forgeApi.Object, client);
        var info = new ExtractedInfo { HeartOfTheMountain = new HeartOfThe { Tier = 3 } };

        var watch = Stopwatch.StartNew();
        var cold = await service.GetForgeFlips("uuid", info);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(500));
        cold.Select(f => f.CraftData.ItemId).Should().Equal("LOW");
        client.Requests.Should().Be(1, "the lookup runs in the background");

        answer.SetResult(new ProfileForgeClient.ForgeData { HotMLevel = 6, QuickForgeSpeed = 0.5f });
        await Task.Delay(100);
        var warm = (await service.GetForgeFlips("uuid", new ExtractedInfo())).ToList();

        warm.Select(f => f.CraftData.ItemId).Should().Equal("LOW", "HIGH");
        warm[0].Duration.Should().Be(1800, "quick forge from the landed lookup applies");
        client.Requests.Should().Be(1);
    }

    [Test]
    public async Task AnExpiredEntry_KeepsServingTheLastAnswer_WhileItRefreshes()
    {
        // regression: every 10 minutes the first build got null (HotM 0, no quick forge) while the refresh ran
        var next = new TaskCompletionSource<ProfileForgeClient.ForgeData>();
        var calls = 0;
        var client = new FakeProfileClient(_ => Interlocked.Increment(ref calls) == 1
            ? Task.FromResult(new ProfileForgeClient.ForgeData { HotMLevel = 7 })
            : next.Task);
        await client.GetForgeData("uuid", "current");
        client.GetForgeDataIfCached("uuid", "current").HotMLevel.Should().Be(7);

        client.Clock += ProfileForgeClient.CacheFor + TimeSpan.FromSeconds(1);

        client.GetForgeDataIfCached("uuid", "current").HotMLevel.Should().Be(7, "the stale answer serves while the refresh runs");
        client.Requests.Should().Be(2);
        next.SetResult(new ProfileForgeClient.ForgeData { HotMLevel = 9 });
        await Task.Delay(100);
        client.GetForgeDataIfCached("uuid", "current").HotMLevel.Should().Be(9);
    }
}
