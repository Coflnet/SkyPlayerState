#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class VisitorListenerTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly DateTime At = new(2026, 12, 7, 15, 50, 0, DateTimeKind.Utc);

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
    public async Task VisitorMenu_StoresTheOfferOfTheProfileWithTheUpdateTime()
    {
        var args = Args("Duncan", ComposterParserTests.Sample("visitorOffers", 3));

        await new VisitorListener().Process(args);

        var offer = args.currentState.ExtractedInfo.Visitors[Profile].Offers.Should().ContainSingle().Subject;
        (offer.Name, offer.Copper, offer.SeenAt).Should().Be(("Duncan", 101, At));
    }

    [Test]
    public async Task ColouredMenuTitle_IsStripped()
    {
        var args = Args("§aDuncan", ComposterParserTests.Sample("visitorOffers", 3));

        await new VisitorListener().Process(args);

        args.currentState.ExtractedInfo.Visitors[Profile].Offers[0].Name.Should().Be("Duncan");
    }

    [Test]
    public async Task SecondVisitView_ReplacesTheOffer_AndLogbookKeepsTheOffers()
    {
        var first = Args("Tom", ComposterParserTests.Sample("visitorOffers", 0));
        await new VisitorListener().Process(first);
        await new VisitorListener().Process(Args("Tom", ComposterParserTests.Sample("visitorOffers", 1), At.AddMinutes(2), first.currentState));
        await new VisitorListener().Process(Args("Visitor's Logbook", ComposterParserTests.Sample("visitorLogbook", 0), At.AddMinutes(3), first.currentState));

        var reading = first.currentState.ExtractedInfo.Visitors[Profile];

        (reading.Offers.Count, reading.Offers[0].Copper, reading.NextVisitorAt).Should().Be((1, 24, At.AddMinutes(3).AddSeconds(179)));
    }

    [Test]
    public async Task OtherProfile_GetsItsOwnReading()
    {
        var first = Args("Tom", ComposterParserTests.Sample("visitorOffers", 0));
        await new VisitorListener().Process(first);
        await new VisitorListener().Process(Args("Tom", ComposterParserTests.Sample("visitorOffers", 1), At, first.currentState, Guid.NewGuid()));

        first.currentState.ExtractedInfo.Visitors.Should().HaveCount(2);
        first.currentState.ExtractedInfo.Visitors[Profile].Offers[0].Copper.Should().Be(20);
    }

    [Test]
    public async Task OtherMenusUnknownProfileAlphaNetworkAndOtherKinds_AreSkipped()
    {
        var other = Args("Auction View", ComposterParserTests.Sample("bankMenu", 0));
        var noProfile = Args("Tom", ComposterParserTests.Sample("visitorOffers", 0), profile: Guid.Empty);
        var alpha = Args("Tom", ComposterParserTests.Sample("visitorOffers", 0));
        alpha.currentState.ExtractedInfo.OnAlphaNetwork = true;
        var tab = Args("Tom", ComposterParserTests.Sample("visitorOffers", 0));
        tab.msg.Kind = UpdateMessage.UpdateKind.Tab;

        foreach (var args in new[] { other, noProfile, alpha, tab })
            await new VisitorListener().Process(args);

        new[] { other, noProfile, alpha, tab }.Should().OnlyContain(a => a.currentState.ExtractedInfo.Visitors.Count == 0);
    }

    [Test]
    public async Task ChatLine_OfAnAcceptedOffer_DropsThatVisitorOnly()
    {
        var first = Args("Tom", ComposterParserTests.Sample("visitorOffers", 0));
        await new VisitorListener().Process(first);
        await new VisitorListener().Process(Args("Duncan", ComposterParserTests.Sample("visitorOffers", 3), At, first.currentState));
        var chat = Args("", null, At.AddMinutes(1), first.currentState);
        chat.msg.Kind = UpdateMessage.UpdateKind.CHAT;
        chat.msg.ChatBatch = ["OFFER ACCEPTED with Tom (UNCOMMON)", "something else"];

        await new VisitorListener().Process(chat);

        first.currentState.ExtractedInfo.Visitors[Profile].Offers.Select(o => o.Name).Should().Equal("Duncan");
    }

    [Test]
    public async Task ChatLine_OnTheAlphaNetworkOrWithoutAReading_ChangesNothing()
    {
        var chat = Args("", null);
        chat.msg.Kind = UpdateMessage.UpdateKind.CHAT;
        chat.msg.ChatBatch = ["OFFER ACCEPTED with Tom (UNCOMMON)"];

        await new VisitorListener().Process(chat);

        chat.currentState.ExtractedInfo.Visitors.Should().BeEmpty();
    }

    [Test]
    public async Task OfferMenuWithoutItemsRequired_IsNotStored()
    {
        var items = ComposterParserTests.Sample("visitorOffers", 0);
        var accept = items.First(i => i?.ItemName == "Accept Offer");
        accept.Description = "Rewards:\n §8+§c20 Copper";
        var args = Args("Tom", items);

        await new VisitorListener().Process(args);

        args.currentState.ExtractedInfo.Visitors.Should().BeEmpty();
    }

    [Test]
    public void CopyConstructor_AndMessagePack_KeepTheReading()
    {
        var info = new ExtractedInfo();
        info.Visitors[Profile] = new VisitorsReading { LogbookSeenAt = At, NextVisitorAt = At.AddMinutes(3), VisitorIntervalSeconds = 491 };
        VisitorParser.Store(info.Visitors[Profile], VisitorParser.ReadOffer("Tom", ComposterParserTests.Sample("visitorOffers", 0), At));

        var copy = new ExtractedInfo(info);
        var packed = MessagePack.MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePack.MessagePackSerializer.Serialize(info));

        copy.Visitors[Profile].Should().BeEquivalentTo(info.Visitors[Profile]);
        copy.Visitors[Profile].Offers[0].Should().NotBeSameAs(info.Visitors[Profile].Offers[0]);
        packed.Visitors[Profile].Should().BeEquivalentTo(info.Visitors[Profile]);
        packed.Visitors[Profile].Offers[0].Required[0].Name.Should().Be("Enchanted Sugar Cane");
    }
}
