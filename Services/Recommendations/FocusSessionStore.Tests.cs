using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Moq;
using NUnit.Framework;
using StackExchange.Redis;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class FocusSessionStoreTests
{
    [Test]
    public void RevisionScript_NeverTouchesThePin_AndPinScriptNeverTouchesTheRevision()
    {
        RedisFocusSessionStore.StampScript.Should().NotContain("pin");
        RedisFocusSessionStore.SetPinScript.Should().NotContain("'rev'").And.NotContain("'hash'");
        RedisFocusSessionStore.StampScript.Should().Contain("HINCRBY");
    }

    private static FocusStampRequest Request(string hash, long source = 10, string json = null, bool read = true, DateTime? now = null)
        => new(hash, source, json ?? "{\"hash\":\"" + hash + "\"}", now ?? Now, read);

    [Test]
    public async Task Redis_Stamp_RunsTheScript_OnThePlayersKey_AndParsesTheNewerSnapshot()
    {
        var database = new Mock<IDatabase>();
        var reply = RedisResult.Create(new[] { RedisResult.Create((RedisValue)7), RedisResult.Create((RedisValue)0), RedisResult.Create((RedisValue)"{}") });
        database.Setup(d => d.ScriptEvaluateAsync(It.IsAny<string>(), It.IsAny<RedisKey[]>(), It.IsAny<RedisValue[]>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(reply);
        var redis = new Mock<IConnectionMultiplexer>();
        redis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(database.Object);

        var result = await new RedisFocusSessionStore(redis.Object).Stamp(Uuid, Request("abc", source: 42));

        result.Should().Be(new FocusStampResult(7, false, "{}"));
        database.Verify(d => d.ScriptEvaluateAsync(RedisFocusSessionStore.StampScript,
            It.Is<RedisKey[]>(k => k.Length == 1 && k[0] == RedisFocusSessionStore.Key(Uuid)),
            It.Is<RedisValue[]>(v => v[0] == "abc" && v[1] == 0 && v[6] == 1), It.IsAny<CommandFlags>()), Times.Once);
    }

    [Test]
    public void ScriptSource_KeepsTwoUpdatesAMicrosecondApart_DistinctAsLuaNumbers()
    {
        var first = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var second = first.AddTicks(10);

        double before = RedisFocusSessionStore.ScriptSource(first.Ticks), after = RedisFocusSessionStore.ScriptSource(second.Ticks);

        after.Should().BeGreaterThan(before, "the raw ticks round to the same double");
        ((double)second.Ticks).Should().Be(first.Ticks, "this is the precision loss the conversion avoids");
    }

    [TestCase(RedisFocusSessionStore.StampScript)]
    [TestCase(RedisFocusSessionStore.SetPinScript)]
    public void Scripts_SetTheTtlAfterTheirLastWrite_OnEveryExit(string script)
    {
        // regression: EXPIRE ran before the HSETs, a no-op on a missing key, so a first stamp created the hash without a TTL
        var lines = script.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var expire = Array.FindLastIndex(lines, l => l.Contains("'EXPIRE'"));
        var lastWrite = Array.FindLastIndex(lines, l => l.Contains("'HSET'") || l.Contains("'HINCRBY'"));

        expire.Should().BeGreaterThan(-1);
        var finishes = script.Contains("local function finish");
        if (!finishes)
            expire.Should().BeGreaterThan(lastWrite);
        lines.Where(l => l.Contains("return ") && !l.StartsWith("return result"))
            .Should().OnlyContain(l => !finishes || l.Contains("return finish("), "every exit sets the TTL");
    }

    [Test]
    public void Redis_Parse_WithoutSnapshot_IsChangedFlagOnly()
    {
        var result = RedisFocusSessionStore.Parse([RedisResult.Create((RedisValue)3), RedisResult.Create((RedisValue)1)]);

        result.Should().Be(new FocusStampResult(3, true, null));
    }

    [Test]
    public async Task InMemory_RevisionBumpsOnlyOnANewHash_AndLeavesThePinAlone()
    {
        var store = new InMemoryFocusSessionStore();
        await store.SetPin(Uuid, new FocusPinState("forge", null));

        (await store.Stamp(Uuid, Request("a"))).Should().Be(new FocusStampResult(1, true));
        (await store.Stamp(Uuid, Request("a"))).Should().Be(new FocusStampResult(1, false));
        (await store.Stamp(Uuid, Request("b"))).Should().Be(new FocusStampResult(2, true));
        (await store.GetPin(Uuid)).Should().Be(new FocusPinState("forge", null));
    }

    [Test]
    public async Task InMemory_OlderSource_GetsTheStoredSnapshotOfTheNewerState()
    {
        // regression guard for the push: a GET that read a lagging mirror must not answer older content
        var store = new InMemoryFocusSessionStore();
        await store.Stamp(Uuid, Request("pushed", source: 20, json: "new", read: false));

        var lagging = await store.Stamp(Uuid, Request("older", source: 10));

        lagging.Should().Be(new FocusStampResult(1, false, "new"));
        (await store.GetSnapshot(Uuid)).Should().Be("new");
    }

    [Test]
    public async Task InMemory_StoredSnapshotOlderThanTheWindow_NoLongerWins()
    {
        var store = new InMemoryFocusSessionStore();
        await store.Stamp(Uuid, Request("pushed", source: 20, json: "new"));

        var later = await store.Stamp(Uuid, Request("rebuilt", source: 10, now: Now + FocusSessionRules.PreferStoredFor + TimeSpan.FromSeconds(1)));

        later.Should().Be(new FocusStampResult(2, true));
    }

    [Test]
    public async Task InMemory_PinAndForget_DropTheStoredSnapshot_ButKeepTheRevision()
    {
        var store = new InMemoryFocusSessionStore();
        await store.Stamp(Uuid, Request("pushed", source: 20, json: "new"));
        await store.ForgetSnapshot(Uuid);

        (await store.GetSnapshot(Uuid)).Should().Be("new", "it stays as the memory of the current focus");
        (await store.Stamp(Uuid, Request("after prefs", source: 10))).Should().Be(new FocusStampResult(2, true));
        await store.SetPin(Uuid, new FocusPinState("kat", null));
        (await store.GetSnapshot(Uuid)).Should().BeNull();
    }

    [Test]
    public async Task InMemory_OnlyReadsMarkTheSessionActive()
    {
        var store = new InMemoryFocusSessionStore();
        await store.Stamp(Uuid, Request("push", read: false));
        (await store.LastRead(Uuid)).Should().BeNull();

        await store.Stamp(Uuid, Request("get", now: Now.AddSeconds(5)));

        (await store.LastRead(Uuid)).Should().Be(Now.AddSeconds(5));
    }

    [Test]
    public void StampScript_PrefersTheStoredSnapshotOfANewerState_AndPinScriptForgetsIt()
    {
        RedisFocusSessionStore.StampScript.Should().Contain("src < storedSrc");
        RedisFocusSessionStore.SetPinScript.Should().Contain("'snap'");
    }
}
