#nullable disable
using System;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using MessagePack;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class MinionCountTabTests
{
    [TestCase("Minions: 26/26", 26, 26)]
    [TestCase("§e§lMinions: §r§a3§7/§a26", 3, 26)]
    [TestCase(" Minions: 24/26 ", 24, 26)]
    public void ParsesTheWidgetLine(string line, int placed, int max)
        => MinionCountTab.Parse(["Players (80)", line]).Should().Be((placed, max));

    [TestCase("Minions: 30/26")]
    [TestCase("Minions: 0/0")]
    [TestCase("Minions: many")]
    [TestCase("Minions Placed: 3/26")]
    public void IgnoresImplausibleOrOtherLines(string line) => MinionCountTab.Parse([line]).Should().BeNull();

    [Test]
    public void NullTab_IsNull() => MinionCountTab.Parse(null).Should().BeNull();

    [Test]
    public void OlderReading_DoesNotReplaceANewerOne()
    {
        var info = new ExtractedInfo();
        var profile = Guid.NewGuid();
        var at = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);
        MinionCountTab.Store(info, profile, (3, 26), at);

        MinionCountTab.Store(info, profile, (1, 26), at.AddHours(-1));

        info.MinionCounts[profile].Placed.Should().Be(3);
    }

    [Test]
    public void SurvivesMessagePackAndTheCopyConstructor()
    {
        var info = new ExtractedInfo();
        var profile = Guid.NewGuid();
        MinionCountTab.Store(info, profile, (3, 26), new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc));

        var round = MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePackSerializer.Serialize(info));
        var copy = new ExtractedInfo(info);

        round.MinionCounts[profile].Should().BeEquivalentTo(info.MinionCounts[profile]);
        copy.MinionCounts[profile].Should().BeEquivalentTo(info.MinionCounts[profile]);
        copy.MinionCounts[profile].Should().NotBeSameAs(info.MinionCounts[profile]);
    }
}
