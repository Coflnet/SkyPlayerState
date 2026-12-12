using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class StaleWhileRevalidateTests
{
    private class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Test]
    public async Task HangingFirstLoad_IsWaitedForOnlyOnce_NotPerCaller()
    {
        var clock = new Clock();
        var cache = new StaleWhileRevalidate<int>(() => new TaskCompletionSource<int>().Task, TimeSpan.FromMinutes(1), TimeSpan.FromMilliseconds(100), clock);
        await cache.Get();
        clock.Now += TimeSpan.FromSeconds(1);

        var started = DateTime.UtcNow;
        var second = await cache.Get();

        second.Should().Be(0);
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromMilliseconds(50));
    }

    [Test]
    public async Task FirstLoad_WithinTheCap_ReturnsTheValue()
    {
        var cache = new StaleWhileRevalidate<int>(() => Task.FromResult(7), TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(1), TimeProvider.System);

        (await cache.Get()).Should().Be(7);
    }
}
