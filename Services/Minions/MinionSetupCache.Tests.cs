using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Recommendations;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>An evaluator that counts calls, answers for the queries it is given and can fail, hang or answer null.</summary>
internal sealed class CountingEvaluator : IMinionSetupEvaluator
{
    public int Calls;
    public List<IReadOnlyList<MinionSetupQuery>> Sent { get; } = [];
    public Exception? Failure;
    public bool Unavailable;
    public TaskCompletionSource? Gate;
    /// <summary>Estimates by query id; ids without an entry get a plain known estimate with a change.</summary>
    public Dictionary<string, MinionSetupEstimate> Answers { get; } = new();

    public async Task<IReadOnlyList<MinionSetupEstimate>?> Evaluate(IReadOnlyList<MinionSetupQuery> setups, double awayHours, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        lock (Sent)
            Sent.Add(setups);
        if (Gate != null)
            await Gate.Task;
        if (Failure != null)
            throw Failure;
        return Unavailable ? null : setups.Select(q => Answers.GetValueOrDefault(q.Id) ?? Default(q.Id)).ToList();
    }

    public static MinionSetupEstimate Default(string id)
        => new(id, true, 100, [new MinionSetupChange("upgrade", "COMPACTOR", "Compactor", null, 1000, 2000, 0.5, false)], []);
}

public class MinionSetupCacheTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private CountingEvaluator evaluator = null!;
    private ManualTimeProvider clock = null!;
    private MinionSetupCache cache = null!;

    [SetUp]
    public void Setup()
    {
        evaluator = new();
        clock = new(T0);
        cache = new(evaluator, clock);
    }

    private static MinionSetupQuery Query(string id = "1,2,3", string? fuel = null)
        => new(id, "COAL_GENERATOR_5", 5, fuel, ["COMPACTOR"], null);

    private async Task<IReadOnlyList<MinionSetupEstimate>> Warm(params MinionSetupQuery[] queries)
    {
        cache.Get(Profile, queries);
        await (cache.Refreshing(Profile) ?? Task.CompletedTask);
        return cache.Get(Profile, queries);
    }

    [Test]
    public void Get_NeverWaitsForTheRemoteCall()
    {
        evaluator.Gate = new TaskCompletionSource();

        var started = DateTime.UtcNow;
        var first = cache.Get(Profile, [Query()]);
        var second = cache.Get(Profile, [Query()]);

        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(1));
        first.Should().BeEmpty();
        second.Should().BeEmpty();
        evaluator.Gate.SetResult();
    }

    [Test]
    public async Task TheSameSetupsAHundredTimes_CallOnce()
    {
        await Warm(Query());

        for (var i = 0; i < 100; i++)
            cache.Get(Profile, [Query()]).Should().HaveCount(1);

        evaluator.Calls.Should().Be(1);
    }

    [Test]
    public async Task ConcurrentFirstCalls_AreSingleFlight()
    {
        evaluator.Gate = new TaskCompletionSource();
        Parallel.For(0, 20, _ => cache.Get(Profile, [Query()]));
        await Task.Delay(50);
        evaluator.Gate.SetResult();
        await (cache.Refreshing(Profile) ?? Task.CompletedTask);

        evaluator.Calls.Should().Be(1);
        cache.Get(Profile, [Query()]).Should().HaveCount(1);
    }

    [Test]
    public async Task AChangedSetupInsideTheWindow_HasNoEstimateYet_WhileTheUnchangedOnesAreServed()
    {
        await Warm(Query("a"), Query("b"));
        clock.Advance(MinionSetupCache.MinInterval - TimeSpan.FromSeconds(1));

        var served = cache.Get(Profile, [Query("a"), Query("b", fuel: "ENCHANTED_LAVA_BUCKET")]);

        served.Select(e => e.Id).Should().Equal("a");
        evaluator.Calls.Should().Be(1);
    }

    [Test]
    public async Task AChangedSetupAfterTheWindow_IsRefreshedAlone()
    {
        await Warm(Query("a"), Query("b"));
        clock.Advance(MinionSetupCache.MinInterval + TimeSpan.FromSeconds(1));

        cache.Get(Profile, [Query("a"), Query("b", fuel: "ENCHANTED_LAVA_BUCKET")]);
        await cache.Refreshing(Profile)!;

        evaluator.Calls.Should().Be(2);
        evaluator.Sent[1].Select(q => q.Id).Should().Equal("b");
        cache.Get(Profile, [Query("a"), Query("b", fuel: "ENCHANTED_LAVA_BUCKET")]).Select(e => e.Id).Should().BeEquivalentTo("a", "b");
    }

    [Test]
    public async Task ExpiredEstimates_AreStillServedWhileTheyRefresh()
    {
        await Warm(Query());
        clock.Advance(MinionSetupCache.MaxAge + TimeSpan.FromSeconds(1));
        evaluator.Gate = new TaskCompletionSource();

        var served = cache.Get(Profile, [Query()]);

        served.Should().HaveCount(1);
        evaluator.Gate.SetResult();
        await cache.Refreshing(Profile)!;
        evaluator.Calls.Should().Be(2);
    }

    [Test]
    public async Task AFailure_KeepsTheOldEstimates_AndIsRememberedWithoutThrowing()
    {
        await Warm(Query());
        clock.Advance(MinionSetupCache.MaxAge + TimeSpan.FromSeconds(1));
        evaluator.Failure = new InvalidOperationException("down");

        var during = cache.Get(Profile, [Query()]);
        await cache.Refreshing(Profile)!;
        var after = cache.Get(Profile, [Query()]);
        cache.Get(Profile, [Query()]);

        during.Should().HaveCount(1);
        after.Should().HaveCount(1, "the old estimate survives the failed refresh");
        evaluator.Calls.Should().Be(2, "the failure is cached");
    }

    [Test]
    public void ARefreshThatHangsLongerThanTwiceItsTimeout_DoesNotBlockTheNextOne()
    {
        evaluator.Gate = new TaskCompletionSource();
        cache.Get(Profile, [Query()]);
        clock.Advance(MinionSetupCache.MinInterval + TimeSpan.FromSeconds(1));

        cache.Get(Profile, [Query()]);

        SpinWait.SpinUntil(() => evaluator.Calls == 2, TimeSpan.FromSeconds(5)).Should().BeTrue();
        evaluator.Gate.SetResult();
    }

    [Test]
    public async Task EstimatesOlderThanTheServeLimit_AreNotServedEvenWhenUnchanged()
    {
        await Warm(Query());
        evaluator.Failure = new InvalidOperationException("down");
        clock.Advance(MinionSetupCache.MaxServeAge + TimeSpan.FromMinutes(1));

        var served = cache.Get(Profile, [Query()]);

        served.Should().BeEmpty();
    }

    [Test]
    public async Task NotWired_YieldsNothing_WithoutRepeatedCalls()
    {
        evaluator.Unavailable = true;

        for (var i = 0; i < 10; i++)
        {
            cache.Get(Profile, [Query()]).Should().BeEmpty();
            await (cache.Refreshing(Profile) ?? Task.CompletedTask);
        }

        evaluator.Calls.Should().Be(1);
    }

    [Test]
    public void NoMinions_NeverCalls()
    {
        cache.Get(Profile, []).Should().BeEmpty();

        evaluator.Calls.Should().Be(0);
    }

    [Test]
    public async Task TopChangeItsFallbackAndBestReplacementArePassedThrough()
    {
        evaluator.Answers["1,2,3"] = new MinionSetupEstimate("1,2,3", true, 100,
            [new("upgrade", "A", "A", null, 100, 1000, 0.1, false), new("upgrade", "B", "B", null, 100, 3000, 0.03, false), new("upgrade", "C", "C", null, 100, 100, 1, false)],
            [new MinionReplacementChange("X", 5, 800, 1000, false, 1.25), new MinionReplacementChange("Y", 5, 4000, 1000, false, 0.25)]);

        var served = (await Warm(Query())).Single();

        served.Changes.Select(c => c.Tag).Should().Equal("B", "A");
        served.Replacements.Should().ContainSingle();
    }

    [Test]
    public async Task ProfilesAreIndependent_AndIdleOnesExpire()
    {
        await Warm(Query());
        cache.Get(Guid.NewGuid(), [Query()]);
        cache.Count.Should().Be(2);

        clock.Advance(MinionSetupCache.IdleExpiry + TimeSpan.FromMinutes(2));
        cache.Get(Profile, [Query()]);

        cache.Count.Should().Be(1);
    }
}
