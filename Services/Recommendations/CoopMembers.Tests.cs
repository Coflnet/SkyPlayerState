#nullable disable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class CoopMembersTests
{
    private static readonly Guid Player = Guid.NewGuid(), Profile = Guid.NewGuid();

    private static string Response(Guid profile, params bool[] deleted)
    {
        var members = string.Join(",", Enumerable.Range(0, deleted.Length).Select(i =>
            $"\"{Guid.NewGuid():N}\":{{\"profile\":{(deleted[i] ? "{\"deletion_notice\":{\"timestamp\":1700000000000}}" : "{}")}}}"));
        return $"{{\"success\":true,\"profile\":{{\"profile_id\":\"{profile}\",\"members\":{{{members}}}}}}}";
    }

    [Test]
    public void CountMembers_SkipsMembersWithADeletionNotice()
        => CoopMemberParser.CountMembers(Response(Profile, false, true, false), Profile).Should().Be(2);

    [TestCase(null)]
    [TestCase("")]
    [TestCase("not json")]
    [TestCase("{\"success\":false}")]
    [TestCase("{\"profile\":null}")]
    public void CountMembers_UnreadableResponse_IsUnknown(string json)
        => CoopMemberParser.CountMembers(json, Profile).Should().BeNull();

    [Test]
    public void CountMembers_AnotherProfile_IsUnknown()
        => CoopMemberParser.CountMembers(Response(Guid.NewGuid(), false), Profile).Should().BeNull();

    private sealed class Fetcher(string json = null, bool fail = false)
    {
        public int Calls;
        public string Path;
        public Task<string> Fetch(string path)
        {
            Interlocked.Increment(ref Calls);
            Path = path;
            return fail ? Task.FromException<string>(new InvalidOperationException("down")) : Task.FromResult(json);
        }
    }

    // the fakes complete synchronously, so a load has finished by the time Cached returns: no waiting needed

    [Test]
    public async Task Cached_NeverWaits_LoadsInTheBackground_AndAnswersFromTheNextCall()
    {
        var fetcher = new Fetcher(Response(Profile, false, false, false));
        var time = new ManualTimeProvider(DateTime.UtcNow);
        var service = new CoopMemberService(fetcher.Fetch, time, NullLogger.Instance);

        service.Cached(Player, Profile).Should().BeNull("the first call only starts the load");

        service.Cached(Player, Profile).Should().Be(3);
        fetcher.Calls.Should().Be(1);
        fetcher.Path.Should().Be($"/v2/skyblock/profile?profile={Profile}");
    }

    [Test]
    public async Task Cached_IsNotLoadedAgainWithinTheTtl_ButAfterIt()
    {
        var fetcher = new Fetcher(Response(Profile, false, false));
        var time = new ManualTimeProvider(DateTime.UtcNow);
        var service = new CoopMemberService(fetcher.Fetch, time, NullLogger.Instance);
        service.Cached(Player, Profile);

        for (var i = 0; i < 5; i++)
            service.Cached(Player, Profile);
        fetcher.Calls.Should().Be(1, "evaluations never load per call");

        time.Advance(CoopMemberService.SuccessTtl + TimeSpan.FromMinutes(1));
        service.Cached(Player, Profile).Should().Be(2, "the old count is served while it reloads");
        fetcher.Calls.Should().Be(2);
    }

    [Test]
    public async Task Cached_FailedLoad_IsUnknown_AndRetriedOnlyAfterTheFailureDelay()
    {
        var fetcher = new Fetcher(fail: true);
        var time = new ManualTimeProvider(DateTime.UtcNow);
        var service = new CoopMemberService(fetcher.Fetch, time, NullLogger.Instance);
        service.Cached(Player, Profile);

        service.Cached(Player, Profile).Should().BeNull();
        fetcher.Calls.Should().Be(1);

        time.Advance(CoopMemberService.FailureTtl + TimeSpan.FromSeconds(1));
        service.Cached(Player, Profile);
        fetcher.Calls.Should().Be(2);
    }

    [Test]
    public async Task Cached_MoreFreshEntriesThanTheCap_AreTrimmedToTheOldest()
    {
        var fetcher = new Fetcher(Response(Profile, false, false));
        var service = new CoopMemberService(fetcher.Fetch, new ManualTimeProvider(DateTime.UtcNow), NullLogger.Instance);

        for (var i = 0; i < 20_500; i++)
            service.Cached(Guid.NewGuid(), Guid.NewGuid());

        service.EntryCount.Should().BeLessThanOrEqualTo(20_000);
    }

    [Test]
    public async Task Cached_ManyCallersAtOnce_StartExactlyOneLoad()
    {
        var fetcher = new Fetcher(Response(Profile, false, false));
        var service = new CoopMemberService(fetcher.Fetch, new ManualTimeProvider(DateTime.UtcNow), NullLogger.Instance);

        await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() => service.Cached(Player, Profile))));

        fetcher.Calls.Should().Be(1);
        service.Cached(Player, Profile).Should().Be(2);
    }

    [Test]
    public async Task Cached_ManyCallersAfterExpiry_StartExactlyOneReload()
    {
        var fetcher = new Fetcher(Response(Profile, false, false));
        var time = new ManualTimeProvider(DateTime.UtcNow);
        var service = new CoopMemberService(fetcher.Fetch, time, NullLogger.Instance);
        service.Cached(Player, Profile);
        time.Advance(CoopMemberService.SuccessTtl + TimeSpan.FromMinutes(1));

        await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() => service.Cached(Player, Profile))));

        fetcher.Calls.Should().Be(2);
    }

    [Test]
    public void Cached_WithoutSourceOrIds_IsUnknown()
    {
        var time = new ManualTimeProvider(DateTime.UtcNow);

        new CoopMemberService((Func<string, Task<string>>)null, time, NullLogger.Instance).Cached(Player, Profile).Should().BeNull();
        new CoopMemberService(new Fetcher("{}").Fetch, time, NullLogger.Instance).Cached(Guid.Empty, Profile).Should().BeNull();
    }
}
