using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class ProfileSwitchListenerTests
{
    [TestCase("Peach", -1, true)] // Default chat filter sends only the ID.
    [TestCase("Peach", 0, true)]
    [TestCase("Peach", 1, true)]
    [TestCase("Peach", 4, false)] // The name predates the last Alpha footer.
    [TestCase("Orange", 1, false)]
    public async Task ReturningFromAlphaRequiresMatchingMainTab(string tab, int splitSeconds, bool matches)
    {
        var state = new StateObject();
        var now = DateTime.UtcNow;
        var id = Guid.NewGuid();
        var listener = new ProfileSwitchListener();
        var info = state.ExtractedInfo;
        info.OnAlphaNetwork = true;
        info.OnAlphaNetworkSeenAt = now.AddSeconds(-5);
        var args = new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = now.AddSeconds(-2),
                ChatBatch = ["You are playing on profile: Peach", "Profile ID: " + id] } };
        if (splitSeconds < 0)
            args.msg.ChatBatch.RemoveAt(0);
        if (splitSeconds > 0)
        {
            args.msg.ReceivedAt = now.AddSeconds(-2 - splitSeconds);
            args.msg.ChatBatch.RemoveAt(1);
            await new ChatHistoryUpdate().Process(args);
            await listener.Process(args);
            args.msg.ReceivedAt = now.AddSeconds(-2);
            args.msg.ChatBatch = ["Profile ID: " + id];
        }
        await new ChatHistoryUpdate().Process(args);
        await listener.Process(args);
        info.CurrentProfileId.Should().BeEmpty();
        info.OnAlphaNetwork = false;
        args.msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, ReceivedAt = now, Tab = ["Profile: " + tab] };
        await listener.Process(args);
        info.CurrentProfileId.Should().Be(matches ? id : Guid.Empty);
    }

    [Test]
    public async Task DelayedJoinCanResolveTheSelectedTabNameOnly()
    {
        var state = new StateObject();
        var now = DateTime.UtcNow;
        var listener = new ProfileSwitchListener();
        await listener.Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, ReceivedAt = now, Tab = ["Profile: Peach"] } });
        state.ExtractedInfo.Purse = 0;
        ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.Purse, now.AddMilliseconds(500));
        state.BazaarOffers.Add(new() { Created = now, ClaimedAmount = 5 });
        foreach (var name in new[] { "Banana", "Peach" })
        {
            await listener.Process(new MockedUpdateArgs { currentState = state,
                msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = now.AddSeconds(-1),
                    ChatBatch = ["You are playing on profile: " + name, "Profile ID: " + IdText] } });
            state.ExtractedInfo.CurrentProfileId.Should().Be(name == "Peach" ? Id : Guid.Empty);
            state.BazaarOffers.Should().ContainSingle(o => o.Created == now && o.ClaimedAmount == 5);
        }
    }

    private const string IdText = "3c6c1a07-1f4b-4b0c-9a5e-0d6a2d7b9f10";
    private static readonly Guid Id = Guid.Parse(IdText);

    [TestCase("Profile ID: " + IdText, true)]
    [TestCase("§aProfile ID: §7" + IdText, true)]
    [TestCase("Profile ID: not-a-uuid", false)]
    [TestCase("Profile ID: 00000000-0000-0000-0000-000000000000", false)]
    [TestCase("hello Profile ID: " + IdText, false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void ParsesProfileId(string line, bool valid)
    {
        ProfileSwitchListener.ParseProfileId(line).HasValue.Should().Be(valid);
    }

    [TestCase("You are playing on profile: Banana", "Banana")]
    [TestCase("§eYou are playing on profile: §aCucumber§b♲", "Cucumber")]
    [TestCase("You are playing on profile: Lemon Ⓑ", "Lemon")]
    [TestCase("You are playing on server", null)]
    [TestCase(null, null)]
    public void ParsesChatProfileName(string line, string expected)
    {
        ProfileSwitchListener.ParseChatProfileName(line).Should().Be(expected);
    }

    [Test]
    public void ParsesTabProfileName()
    {
        var tab = new[] { null, "§b§lArea: Hub", "§a§lProfile: §e§aPear♲", "Purse: 5" };
        ProfileSwitchListener.ParseTabProfileName(tab).Should().Be("Pear");
        ProfileSwitchListener.ParseTabProfileName(new[] { "Area: Hub" }).Should().BeNull();
    }

    [Test]
    public void DecideSwitchKnownNameUsesItsId()
    {
        var known = new List<Profile> { new() { Uuid = Id, Name = "Banana" } };
        ProfileSwitchListener.DecideSwitch("Pear", "banana", known).Should().Be((Id, "banana"));
    }

    [Test]
    public void DecideSwitchUnknownNameResetsId()
    {
        ProfileSwitchListener.DecideSwitch("Pear", "Kiwi", new List<Profile>()).Should().Be((Guid.Empty, "Kiwi"));
    }

    [TestCase("Pear", "Pear")]
    [TestCase("Pear", null)]
    [TestCase("Pear", "")]
    public void DecideSwitchIgnoresSameOrMissingName(string current, string reported)
    {
        ProfileSwitchListener.DecideSwitch(current, reported, new List<Profile>()).Should().BeNull();
    }

    [Test]
    public void ChatNameAndIdAreStoredAndUpserted()
    {
        var state = new StateObject();
        ProfileSwitchListener.ApplyChat(state, new[] { "You are playing on profile: Banana", "Profile ID: " + IdText });
        state.ExtractedInfo.CurrentProfileId.Should().Be(Id);
        state.ExtractedInfo.CurrentProfileName.Should().Be("Banana");
        state.Profiles.Should().ContainSingle(p => p.Uuid == Id && p.Name == "Banana");
        ProfileSwitchListener.ApplyChat(state, new[] { "You are playing on profile: Banana", "Profile ID: " + IdText });
        state.Profiles.Should().HaveCount(1);
    }

    [Test]
    public async Task TabWithUnknownNameResetsToUnknownProfile()
    {
        var state = new StateObject();
        ProfileSwitchListener.ApplyChat(state, new[] { "You are playing on profile: Banana", "Profile ID: " + IdText });
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, Tab = new[] { "Profile: Kiwi" } }
        };

        await new ProfileSwitchListener().Process(args);

        state.ExtractedInfo.CurrentProfileId.Should().Be(Guid.Empty);
        state.ExtractedInfo.CurrentProfileName.Should().Be("Kiwi");
    }

    [TestCase(-1, false)]
    [TestCase(1, false)]
    [TestCase(-1, true)]
    [TestCase(1, true)]
    public async Task TabAndSeparateIdKeepTheNewProfilesOrder(int offset, bool missingProfiles)
    {
        var state = new StateObject { Profiles = missingProfiles ? null! : [] };
        var now = DateTime.UtcNow.AddSeconds(-2);
        var listener = new ProfileSwitchListener();
        await listener.Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, ReceivedAt = now, Tab = ["Profile: Kiwi"] } });
        state.ExtractedInfo.Purse = 0;
        ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.Purse, now.AddMilliseconds(500));
        state.BazaarOffers.Add(new() { Created = now, ClaimedAmount = 5 });
        await listener.Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = now.AddSeconds(offset),
                ChatBatch = ["Profile ID: " + IdText] } });
        state.ExtractedInfo.CurrentProfileId.Should().Be(Id);
        state.ExtractedInfo.CurrentProfileName.Should().Be("Kiwi");
        state.Profiles.Should().ContainSingle(p => p.Uuid == Id && p.Name == "Kiwi");
        state.BazaarOffers.Should().ContainSingle(o => o.ClaimedAmount == 5);
        Coflnet.Sky.PlayerState.Tasks.PlayerTaskContext.PurseOf(state).Should().Be(0);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task TabNameIsAdoptedWhenOnlyTheIdIsKnown(bool missingProfiles)
    {
        // regression: an id line without a preceding name line, then the tab name must not reset the known id
        var state = new StateObject();
        ProfileSwitchListener.ApplyChat(state, new[] { "Profile ID: " + IdText });
        if (missingProfiles)
            state.Profiles = null!;
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, Tab = new[] { "Profile: Kiwi" } }
        };

        await new ProfileSwitchListener().Process(args);

        state.ExtractedInfo.CurrentProfileId.Should().Be(Guid.Parse(IdText));
        state.ExtractedInfo.CurrentProfileName.Should().Be("Kiwi");
        state.Profiles.Should().ContainSingle(p => p.Name == "Kiwi" && p.Uuid == Guid.Parse(IdText));
    }

    [Test]
    public async Task TabWithKnownNameSwitchesBack()
    {
        var state = new StateObject();
        ProfileSwitchListener.ApplyChat(state, new[] { "You are playing on profile: Banana", "Profile ID: " + IdText });
        ProfileSwitchListener.ApplyChat(state, new[] { "You are playing on profile: Kiwi" });
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, Tab = new[] { "Profile: Banana" } }
        };

        await new ProfileSwitchListener().Process(args);

        state.ExtractedInfo.CurrentProfileId.Should().Be(Id);
    }

    [Test]
    public void ExtractedInfoCopyKeepsCurrentProfile()
    {
        var copy = new ExtractedInfo(new ExtractedInfo { CurrentProfileId = Id, CurrentProfileName = "Banana" });
        copy.CurrentProfileId.Should().Be(Id);
        copy.CurrentProfileName.Should().Be("Banana");
    }
}
