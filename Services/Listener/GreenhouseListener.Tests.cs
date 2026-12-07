#nullable disable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class GreenhouseListenerTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly DateTime At = new(2026, 12, 7, 16, 0, 0, DateTimeKind.Utc);

    private static MockedUpdateArgs Args(string title, List<Item> items, DateTime? receivedAt = null, StateObject state = null, Guid? profile = null)
    {
        state ??= new StateObject { PlayerId = "Ekwav", McInfo = new McInfo { Uuid = Guid.NewGuid(), Name = "Ekwav" }, ExtractedInfo = new ExtractedInfo() };
        state.ExtractedInfo.CurrentProfileId = profile ?? Profile;
        return new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage
            {
                Kind = UpdateMessage.UpdateKind.INVENTORY, UserId = "synthetic", ReceivedAt = receivedAt ?? At,
                Chest = new ChestView { Name = title, Items = items }
            }
        };
    }

    [Test]
    public async Task Diagnostics_WritesTheCycleOfTheProfile()
    {
        var args = Args("Crop Diagnostics", ComposterParserTests.Sample("greenhouseCropDiagnostics", 2));

        await new GreenhouseListener().Process(args);

        var reading = args.currentState.ExtractedInfo.Greenhouse[Profile];
        (reading.CycleSeconds.Value, reading.CycleSeenAt, reading.SeenAt).Should().Be((7334.1, At, At));
        reading.MutationsSeenAt.Should().Be(default, "the mutation list was never read");
    }

    [Test]
    public async Task AllMutationsPages_AreMergedIntoOneReading()
    {
        var first = Args("(1/2) All Mutations", ComposterParserTests.Sample("greenhouseAllMutations1", 0));
        await new GreenhouseListener().Process(first);
        var second = Args("(2/2) All Mutations", ComposterParserTests.Sample("greenhouseAllMutations2", 0), At.AddSeconds(2), first.currentState);
        await new GreenhouseListener().Process(second);

        var reading = first.currentState.ExtractedInfo.Greenhouse[Profile];

        (reading.KnownMutations.Count, reading.MutationsSeenAt).Should().Be((40, At.AddSeconds(2)));
    }

    [Test]
    public async Task OtherProfile_GetsItsOwnReading()
    {
        var first = Args("Crop Diagnostics", ComposterParserTests.Sample("greenhouseCropDiagnostics", 0));
        await new GreenhouseListener().Process(first);
        var second = Args("Crop Diagnostics", ComposterParserTests.Sample("greenhouseCropDiagnostics", 1), At, first.currentState, Guid.NewGuid());
        await new GreenhouseListener().Process(second);

        first.currentState.ExtractedInfo.Greenhouse.Should().HaveCount(2);
        first.currentState.ExtractedInfo.Greenhouse[Profile].CycleSeconds.Should().BeApproximately(8457, 0.01);
    }

    [Test]
    public async Task UnreadableMenu_LeavesNoEntryBehind()
    {
        var args = Args("(2/2) All Mutations", ComposterParserTests.Sample("greenhouseAllMutations2", 2));

        await new GreenhouseListener().Process(args);

        args.currentState.ExtractedInfo.Greenhouse.Should().BeEmpty();
    }

    [Test]
    public async Task OtherMenusUnknownProfileAlphaNetworkAndOtherKinds_AreSkipped()
    {
        var items = ComposterParserTests.Sample("greenhouseCropDiagnostics", 0);
        var other = Args("Carpenter", items);
        var noProfile = Args("Crop Diagnostics", items, profile: Guid.Empty);
        var alpha = Args("Crop Diagnostics", items);
        alpha.currentState.ExtractedInfo.OnAlphaNetwork = true;
        var tab = Args("Crop Diagnostics", items);
        tab.msg.Kind = UpdateMessage.UpdateKind.Tab;

        foreach (var args in new[] { other, noProfile, alpha, tab })
            await new GreenhouseListener().Process(args);

        new[] { other, noProfile, alpha, tab }.Should().OnlyContain(a => a.currentState.ExtractedInfo.Greenhouse.Count == 0);
    }

    [Test]
    public void CopyConstructor_AndMessagePack_KeepTheReading()
    {
        var info = new ExtractedInfo();
        info.Greenhouse[Profile] = new GreenhouseReading
        {
            SeenAt = At, KnownMutations = ["DUSTGRAIN", "SCOURROOT"], MutationsSeenAt = At.AddMinutes(1), CycleSeconds = 7334.1, CycleSeenAt = At.AddMinutes(2)
        };

        var copy = new ExtractedInfo(info);
        var packed = MessagePack.MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePack.MessagePackSerializer.Serialize(info));

        copy.Greenhouse[Profile].Should().BeEquivalentTo(info.Greenhouse[Profile]);
        copy.Greenhouse[Profile].KnownMutations.Should().NotBeSameAs(info.Greenhouse[Profile].KnownMutations);
        packed.Greenhouse[Profile].Should().BeEquivalentTo(info.Greenhouse[Profile]);
    }
}
