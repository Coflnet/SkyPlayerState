#nullable disable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using MessagePack;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class ComposterListenerTests
{
    private static readonly DateTime At = new(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);

    private static (MockedUpdateArgs args, StateObject state) Args(string title, List<Item> items, DateTime? receivedAt = null, StateObject state = null)
    {
        state ??= new StateObject { PlayerId = "Ekwav", McInfo = new McInfo { Uuid = Guid.NewGuid(), Name = "Ekwav" }, ExtractedInfo = new ExtractedInfo() };
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage
            {
                Kind = UpdateMessage.UpdateKind.INVENTORY, UserId = "synthetic", ReceivedAt = receivedAt ?? At,
                Chest = new ChestView { Name = title, Items = items }
            }
        };
        return (args, state);
    }

    [Test]
    public async Task MainMenu_WritesTheComposterWithTheUpdateTime()
    {
        var (args, state) = Args("Composter", ComposterParserTests.Sample("composter", 0));

        await new ComposterListener().Process(args);

        var composter = state.ExtractedInfo.Composter;
        (composter.MatterStored, composter.FuelStored, composter.SeenAt).Should().Be((925, 154_600, At));
        composter.UpgradesSeenAt.Should().Be(default, "only the upgrades menu sets it");
    }

    [Test]
    public async Task UpgradesMenu_KeepsWhatTheMainMenuWrote()
    {
        var (args, state) = Args("Composter", ComposterParserTests.Sample("composter", 0));
        await new ComposterListener().Process(args);
        var (upgrades, _) = Args("Composter Upgrades", ComposterParserTests.Sample("composterUpgrades", 0), At.AddMinutes(1), state);

        await new ComposterListener().Process(upgrades);

        var composter = state.ExtractedInfo.Composter;
        (composter.SpeedPercentIncrease, composter.UpgradesSeenAt, composter.SeenAt).Should().Be((500, At.AddMinutes(1), At));
        composter.MatterStored.Should().Be(925);
    }

    [Test]
    public async Task OlderView_DoesNotReplaceTheNewerReading()
    {
        var (newer, state) = Args("Composter", ComposterParserTests.Sample("composter", 1), At);
        await new ComposterListener().Process(newer);
        var (older, _) = Args("Composter", ComposterParserTests.Sample("composter", 0), At.AddMinutes(-5), state);

        await new ComposterListener().Process(older);

        (state.ExtractedInfo.Composter.MatterStored, state.ExtractedInfo.Composter.SeenAt).Should().Be((3928, At));
    }

    [Test]
    public async Task UnreadableMenu_WritesNothing_AndOtherMenusAreIgnored()
    {
        var empty = new List<Item> { new() { ItemName = "Close" } };
        var (unreadable, state) = Args("Composter", empty);
        var (other, _) = Args("Composter Upgrades Shop", ComposterParserTests.Sample("composter", 0), At, state);

        await new ComposterListener().Process(unreadable);
        await new ComposterListener().Process(other);

        state.ExtractedInfo.Composter.Should().BeNull();
        state.DataReceivedAt?.ContainsKey(ReceivedAtGuard.Composter).Should().NotBe(true, "an unreadable menu must not claim the key");
    }

    [Test]
    public async Task ReceivedAtAheadOfTheClock_IsCapped()
    {
        var (args, state) = Args("Composter", ComposterParserTests.Sample("composter", 0), DateTime.UtcNow.AddHours(3));

        await new ComposterListener().Process(args);

        state.ExtractedInfo.Composter.SeenAt.Should().BeOnOrBefore(DateTime.UtcNow);
    }

    [Test]
    public async Task AlphaNetwork_IsSkipped()
    {
        var (args, state) = Args("Composter", ComposterParserTests.Sample("composter", 0));
        state.ExtractedInfo.OnAlphaNetwork = true;

        await new ComposterListener().Process(args);

        state.ExtractedInfo.Composter.Should().BeNull();
    }

    [Test]
    public async Task ColouredTitle_IsRead()
    {
        var (args, state) = Args("§aComposter ", ComposterParserTests.Sample("composter", 0));

        await new ComposterListener().Process(args);

        state.ExtractedInfo.Composter.Should().NotBeNull();
    }

    [Test]
    public async Task Reading_SurvivesTheCopyConstructorAndMessagePack()
    {
        var (args, state) = Args("Composter", ComposterParserTests.Sample("composter", 0));
        var (upgrades, _) = Args("Composter Upgrades", ComposterParserTests.Sample("composterUpgrades", 0), At, state);
        await new ComposterListener().Process(args);
        await new ComposterListener().Process(upgrades);
        var original = state.ExtractedInfo.Composter;

        var copied = new ExtractedInfo(state.ExtractedInfo).Composter;
        var roundTripped = MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePackSerializer.Serialize(state.ExtractedInfo)).Composter;

        copied.Should().BeEquivalentTo(original, o => o.IncludingFields());
        roundTripped.Should().BeEquivalentTo(original, o => o.IncludingFields());
        original.SeenAt.Should().NotBe(default);
        original.MatterPerCompost.Should().Be(3920);
    }
}
