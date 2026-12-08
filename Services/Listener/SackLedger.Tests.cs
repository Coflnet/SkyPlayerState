using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using MessagePack;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class SackLedgerTests
{
    private static readonly DateTime At = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Profile = Guid.NewGuid();

    private static StateObject Player()
    {
        var state = new StateObject { PlayerId = "abc" };
        state.ExtractedInfo.CurrentProfileId = Profile;
        return state;
    }

    private static SackLedger.ApplyResult Apply(StateObject state, string text, DateTime at, params (string, long)[] entries)
        => SackLedger.Apply(state, text, at, entries);

    [Test]
    public void AddsRaiseAndRemovesLowerTheCount()
    {
        var state = Player();
        Apply(state, "a", At, ("MOONDEW", 100));
        Apply(state, "b", At.AddMinutes(1), ("MOONDEW", -30));

        state.ExtractedInfo.SackCounts["MOONDEW"].Should().Be(70);
    }

    [Test]
    public void CountNeverDropsBelowZero()
    {
        var state = Player();
        Apply(state, "a", At, ("MOONDEW", 10));
        Apply(state, "b", At.AddMinutes(1), ("MOONDEW", -50));

        state.ExtractedInfo.SackCounts["MOONDEW"].Should().Be(0);
    }

    [Test]
    public void SameMessageTwiceInTheWindowIsAppliedOnce()
    {
        var state = Player();
        Apply(state, "same", At, ("MOONDEW", 5)).Should().Be(SackLedger.ApplyResult.Applied);
        Apply(state, "same", At.AddSeconds(2), ("MOONDEW", 5)).Should().Be(SackLedger.ApplyResult.Redelivery);

        state.ExtractedInfo.SackCounts["MOONDEW"].Should().Be(5);
    }

    [Test]
    public void RedeliveredBatchOfAddedAndRemoved_IsAppliedOnce()
    {
        // regression: only the last text was remembered, so a redelivered two-message batch applied again
        var state = Player();
        Apply(state, "Added items: Moondew x5", At, ("MOONDEW", 5));
        Apply(state, "Removed items: Moondew x2", At.AddMilliseconds(5), ("MOONDEW", -2));

        Apply(state, "Added items: Moondew x5", At.AddSeconds(1), ("MOONDEW", 5)).Should().Be(SackLedger.ApplyResult.Redelivery);
        Apply(state, "Removed items: Moondew x2", At.AddSeconds(1), ("MOONDEW", -2)).Should().Be(SackLedger.ApplyResult.Redelivery);

        state.ExtractedInfo.SackCounts["MOONDEW"].Should().Be(3);
        state.ExtractedInfo.RecentSackMessages.Should().HaveCount(2, "hashes are kept, not the texts");
    }

    [Test]
    public void OnlyTheNewestFewMessagesAreRemembered()
    {
        var state = Player();
        for (var i = 0; i < SackLedger.RememberedMessages + 5; i++)
            Apply(state, $"m{i}", At.AddMilliseconds(i), ("MOONDEW", 1));

        state.ExtractedInfo.RecentSackMessages.Should().HaveCount(SackLedger.RememberedMessages);
    }

    [Test]
    public void SameTextAfterTheWindowIsANewChange()
    {
        var state = Player();
        Apply(state, "same", At, ("MOONDEW", 5));
        Apply(state, "same", At.Add(SackLedger.RedeliveryWindow).AddSeconds(1), ("MOONDEW", 5));

        state.ExtractedInfo.SackCounts["MOONDEW"].Should().Be(10);
    }

    [Test]
    public void AnonymousStateIsNeverWritten()
    {
        var state = new StateObject();
        Apply(state, "a", At, ("MOONDEW", 5)).Should().Be(SackLedger.ApplyResult.Anonymous);

        state.ExtractedInfo.SackCounts.Should().BeEmpty();
    }

    [Test]
    public void ProfileSwitchStartsANewLedger()
    {
        var state = Player();
        Apply(state, "a", At, ("MOONDEW", 5));
        state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        Apply(state, "b", At.AddMinutes(5), ("COMPOST", 3));

        state.ExtractedInfo.SackCounts.Should().BeEquivalentTo(new Dictionary<string, long> { ["COMPOST"] = 3 });
    }

    /// <summary>Regression guard: a field missing from the copy constructor is silently not saved.</summary>
    [Test]
    public void LedgerSurvivesTheCopyConstructorAndMessagePack()
    {
        var state = Player();
        Apply(state, "a", At, ("MOONDEW", 5));

        var copy = new ExtractedInfo(state.ExtractedInfo);
        var roundTrip = MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePackSerializer.Serialize(copy));

        roundTrip.SackCounts.Should().BeEquivalentTo(new Dictionary<string, long> { ["MOONDEW"] = 5 });
        roundTrip.SackProfileId.Should().Be(Profile);
        roundTrip.RecentSackMessages.Should().ContainSingle().Which.Should().BeEquivalentTo(new SackMessageMark { Hash = SackLedger.Hash("a"), At = At });
        roundTrip.LastSackMessageAt.Should().Be(At);
    }
}
