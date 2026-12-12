#nullable disable
using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.Core;
using Coflnet.Sky.PlayerState.Tests;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class PlacedMinionListenerTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private InMemoryPlacedMinionStore store;

    [SetUp]
    public void Setup() => store = new InMemoryPlacedMinionStore();

    private (MockedUpdateArgs args, StateObject state) Args(string playerId = "Ekwav", Guid? profile = null, BlockPos position = null)
    {
        var state = new StateObject
        {
            PlayerId = playerId,
            McInfo = new McInfo { Uuid = Guid.NewGuid(), Name = "Ekwav" },
            ExtractedInfo = new ExtractedInfo { CurrentProfileId = profile ?? Profile }
        };
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage
            {
                Kind = UpdateMessage.UpdateKind.INVENTORY,
                UserId = "synthetic",
                ReceivedAt = new DateTime(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc),
                Chest = new ChestView { Name = "Lily Pad Minion VII", Items = PlacedMinionParserTests.Sample(0), Position = position }
            }
        };
        args.AddService<IPlacedMinionStore>(store);
        return (args, state);
    }

    [Test]
    public async Task StoresTheMinionOfTheCurrentProfile()
    {
        var (args, _) = Args();

        await new PlacedMinionListener().Process(args);

        var stored = await store.Get(Profile);
        stored.Should().ContainSingle().Which.GeneratorTag.Should().Be("LILY_PAD_GENERATOR_7");
        stored[0].SeenAt.Should().Be(args.msg.ReceivedAt);
    }

    [Test]
    public async Task RecordsOnTheStateThatMinionsWereSeenForTheProfile()
    {
        var (args, state) = Args();

        await new PlacedMinionListener().Process(args);

        state.ExtractedInfo.MinionsSeenAt.Should().Equal(new System.Collections.Generic.Dictionary<Guid, DateTime> { [Profile] = args.msg.ReceivedAt });
    }

    [Test]
    public async Task FailedWrite_DoesNotAdvanceTheScanOrSeenTime()
    {
        var (args, state) = Args(position: new BlockPos { X = 5, Y = 64, Z = -9 });
        var failing = new Mock<IPlacedMinionStore>();
        failing.Setup(s => s.Record(Profile, It.IsAny<PlacedMinion>())).ThrowsAsync(new TimeoutException());
        args.AddService<IPlacedMinionStore>(failing.Object);

        var act = () => new PlacedMinionListener().Process(args);

        await act.Should().ThrowAsync<TimeoutException>();
        state.ExtractedInfo.MinionsSeenAt.Should().BeEmpty();
        MinionScans.PassOf(state.ExtractedInfo, Profile).Should().BeNull();
    }

    [Test]
    public async Task OlderView_DoesNotMoveTheSeenTimeBack()
    {
        var (args, state) = Args();
        var newer = args.msg.ReceivedAt.AddHours(1);
        state.ExtractedInfo.MinionsSeenAt[Profile] = newer;

        await new PlacedMinionListener().Process(args);

        state.ExtractedInfo.MinionsSeenAt[Profile].Should().Be(newer);
    }

    [Test]
    public async Task SkippedUpdates_DoNotMarkMinionsSeen()
    {
        var (anonymous, anonymousState) = Args(StateObject.AnonymousId);
        var (alpha, alphaState) = Args();
        alphaState.ExtractedInfo.OnAlphaNetwork = true;
        var (noProfile, noProfileState) = Args(profile: Guid.Empty);

        foreach (var args in new[] { anonymous, alpha, noProfile })
            await new PlacedMinionListener().Process(args);

        anonymousState.ExtractedInfo.MinionsSeenAt.Should().BeEmpty();
        alphaState.ExtractedInfo.MinionsSeenAt.Should().BeEmpty();
        noProfileState.ExtractedInfo.MinionsSeenAt.Should().BeEmpty();
    }

    [Test]
    public void MinionsSeenAt_SurvivesCopyAndMessagePack()
    {
        var info = new ExtractedInfo { MinionsSeenAt = { [Profile] = new DateTime(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc) } };

        new ExtractedInfo(info).MinionsSeenAt.Should().Equal(info.MinionsSeenAt);
        MessagePack.MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePack.MessagePackSerializer.Serialize(info))
            .MinionsSeenAt.Should().Equal(info.MinionsSeenAt);
    }

    [Test]
    public async Task PositionOfTheChestBecomesTheKey()
    {
        var (args, _) = Args(position: new BlockPos { X = 5, Y = 64, Z = -9 });

        await new PlacedMinionListener().Process(args);

        store.Keys(Profile).Should().Equal("5,64,-9");
    }

    [Test]
    public async Task AnonymousState_IsSkipped()
    {
        var (args, _) = Args(StateObject.AnonymousId);

        await new PlacedMinionListener().Process(args);

        store.Keys(Profile).Should().BeEmpty();
    }

    [Test]
    public async Task SenderWithoutUserId_IsSkipped()
    {
        var (args, state) = Args();
        args.msg.UserId = null;

        await new PlacedMinionListener().Process(args);

        store.Keys(Profile).Should().BeEmpty();
        state.ExtractedInfo.MinionsSeenAt.Should().BeEmpty();
    }

    [TestCase(double.NaN, 64.0)]
    [TestCase(1.0, double.PositiveInfinity)]
    [TestCase(1.0, 400.0)]
    [TestCase(1.0, -65.0)]
    public async Task ImplausiblePosition_FallsBackToTheSignatureKey(double x, double y)
    {
        var (args, _) = Args(position: new BlockPos { X = x, Y = y, Z = 3 });

        await new PlacedMinionListener().Process(args);

        store.Keys(Profile).Should().ContainSingle().Which.Should().StartWith("sig:");
    }

    [Test]
    public async Task MissingProfile_IsSkipped()
    {
        var (args, _) = Args(profile: Guid.Empty);

        await new PlacedMinionListener().Process(args);

        store.Keys(Guid.Empty).Should().BeEmpty();
    }

    [Test]
    public async Task AlphaNetwork_IsSkipped()
    {
        var (args, state) = Args();
        state.ExtractedInfo.OnAlphaNetwork = true;

        await new PlacedMinionListener().Process(args);

        store.Keys(Profile).Should().BeEmpty();
    }

    [Test]
    public async Task OtherMenus_AreIgnored()
    {
        var (args, _) = Args();
        args.msg.Chest = new ChestView { Name = "Bank", Items = Enumerable.Repeat<Models.Item>(null, 90).ToList() };

        await new PlacedMinionListener().Process(args);

        store.Keys(Profile).Should().BeEmpty();
    }

    [Test]
    public async Task DelayedTabAndMenuCannotPopulateTheNewProfilesMinions()
    {
        var (args, state) = Args();
        var next = Guid.NewGuid();
        var profiles = new ProfileSwitchListener();
        await profiles.Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = args.msg.ReceivedAt.AddSeconds(5),
                ChatBatch = ["You are playing on profile: Pear", "Profile ID: " + next] } });
        var minions = new PlacedMinionListener();
        await minions.Process(args);
        args.msg.Kind = UpdateMessage.UpdateKind.Tab;
        args.msg.Tab = ["Profile: Apple", "Minions: 1/30"];
        await profiles.Process(args);
        await minions.Process(args);
        state.ExtractedInfo.CurrentProfileId.Should().Be(next);
        state.ExtractedInfo.MinionCounts.Should().NotContainKey(next);
        state.ExtractedInfo.MinionsSeenAt.Should().NotContainKey(next);
    }

    [Test]
    public async Task TabUpdate_StoresTheMinionCountOfTheProfile()
    {
        var (args, state) = Args();
        args.msg.Kind = UpdateMessage.UpdateKind.Tab;
        args.msg.Chest = null;
        args.msg.Tab = ["Players (80)", "Minions: 24/26"];

        await new PlacedMinionListener().Process(args);

        state.ExtractedInfo.MinionCounts[Profile].Should().BeEquivalentTo(new MinionCountReading { Placed = 24, Max = 26, SeenAt = args.msg.ReceivedAt });
    }

    [Test]
    public async Task TabUpdate_OfAnAnonymousState_IsSkipped()
    {
        var (args, state) = Args(StateObject.AnonymousId);
        args.msg.Kind = UpdateMessage.UpdateKind.Tab;
        args.msg.Tab = ["Minions: 24/26"];

        await new PlacedMinionListener().Process(args);

        state.ExtractedInfo.MinionCounts.Should().BeEmpty();
    }

    [Test]
    public async Task TabUpdate_OnAnotherIsland_IsNotStored()
    {
        var (args, state) = Args();
        args.msg.Kind = UpdateMessage.UpdateKind.Tab;
        args.msg.Tab = ["Minions: 3/26"];
        state.ExtractedInfo.CurrentIsland = "Crystal Hollows";
        state.ExtractedInfo.CurrentIslandAt = args.msg.ReceivedAt;

        await new PlacedMinionListener().Process(args);

        state.ExtractedInfo.MinionCounts.Should().BeEmpty();
    }

    [Test]
    public async Task TabUpdate_OnThePrivateIsland_IsStored()
    {
        var (args, state) = Args();
        args.msg.Kind = UpdateMessage.UpdateKind.Tab;
        args.msg.Tab = ["Minions: 3/26"];
        state.ExtractedInfo.CurrentIsland = "Private Island";
        state.ExtractedInfo.CurrentIslandAt = args.msg.ReceivedAt;

        await new PlacedMinionListener().Process(args);

        state.ExtractedInfo.MinionCounts.Should().ContainKey(Profile);
    }
}
