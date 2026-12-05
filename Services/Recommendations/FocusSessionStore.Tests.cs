using System;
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

    [Test]
    public async Task Redis_StampRevision_RunsTheCompareAndBumpScript_OnThePlayersKey()
    {
        var database = new Mock<IDatabase>();
        database.Setup(d => d.ScriptEvaluateAsync(It.IsAny<string>(), It.IsAny<RedisKey[]>(), It.IsAny<RedisValue[]>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisResult.Create((RedisValue)7));
        var redis = new Mock<IConnectionMultiplexer>();
        redis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(database.Object);

        var revision = await new RedisFocusSessionStore(redis.Object).StampRevision(Uuid, "abc");

        revision.Should().Be(7);
        database.Verify(d => d.ScriptEvaluateAsync(RedisFocusSessionStore.StampScript,
            It.Is<RedisKey[]>(k => k.Length == 1 && k[0] == RedisFocusSessionStore.Key(Uuid)),
            It.Is<RedisValue[]>(v => v[0] == "abc"), It.IsAny<CommandFlags>()), Times.Once);
    }

    [Test]
    public async Task InMemory_RevisionBumpsOnlyOnANewHash_AndLeavesThePinAlone()
    {
        var store = new InMemoryFocusSessionStore();
        await store.SetPin(Uuid, new FocusPinState("forge", null));

        (await store.StampRevision(Uuid, "a")).Should().Be(1);
        (await store.StampRevision(Uuid, "a")).Should().Be(1);
        (await store.StampRevision(Uuid, "b")).Should().Be(2);
        (await store.GetPin(Uuid)).Should().Be(new FocusPinState("forge", null));
    }
}
