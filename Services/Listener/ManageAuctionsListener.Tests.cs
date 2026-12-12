#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class ManageAuctionsListenerTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly DateTime Seen = new(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);

    /// <summary>The three real "Manage Auctions" samples (Mock/manageAuctions.json, names anonymised): 27 running, 13 running, 2 running + 2 sold.</summary>
    public static List<Item> Sample(int index)
    {
        var sample = JArray.Parse(File.ReadAllText("Mock/manageAuctions.json"))[index];
        var items = Enumerable.Repeat<Item>(null, sample["totalSlots"].Value<int>()).ToList();
        foreach (var entry in sample["items"])
            items[entry["slot"].Value<int>()] = new Item
            {
                Tag = entry["tag"].Type == JTokenType.Null ? null : entry["tag"].Value<string>(),
                ItemName = entry["name"].Value<string>(),
                Description = entry["description"].Value<string>()
            };
        return items;
    }

    private static readonly string[] SampleSellers = ["Player1", "Player5", "Player6"];

    [TestCase(0, 27, 0, 0)]
    [TestCase(1, 13, 0, 0)]
    [TestCase(2, 7, 2, 0)]
    public void Samples_AreCounted(int sample, int active, int sold, int expired)
    {
        var reading = ManageAuctionsParser.Parse(Sample(sample), Seen, SampleSellers[sample]);

        reading.Should().BeEquivalentTo(new AuctionSlotsReading { Active = active, Sold = sold, Expired = expired, SeenAt = Seen });
    }

    [Test]
    public void ButtonsAndEmptyViews_AreNotAuctions()
    {
        var items = Enumerable.Repeat<Item>(null, 72).ToList();
        items[31] = new Item { ItemName = "Go Back", Description = "To Co-op Auction House" };
        items[33] = new Item { ItemName = "Create Auction", Description = "Click to become rich!" };

        ManageAuctionsParser.Parse(items, Seen).Should().BeEquivalentTo(new AuctionSlotsReading { SeenAt = Seen });
    }

    [Test]
    public void AuctionOfAnotherCoopMember_IsNotCounted()
    {
        var items = Sample(1);
        items[10].Description = items[10].Description.Replace("This is your own auction!", "Click to inspect!");

        ManageAuctionsParser.Parse(items, Seen).Active.Should().Be(12);
    }

    [Test]
    public void ExpiredStatus_CountsAsExpired()
    {
        var items = Sample(1);
        items[10].Description = items[10].Description.Replace("§7Ends in: §e47h", "§7Status: §cExpired!");

        var reading = ManageAuctionsParser.Parse(items, Seen);

        reading.Expired.Should().Be(1);
        reading.Active.Should().Be(12);
    }

    /// <summary>Regression: an ended bid auction with a winning bidder has coins to claim, it is no expired auction.</summary>
    [Test]
    public void EndedBidAuctionWithBidder_CountsAsSold()
    {
        var items = Sample(1);
        items[10].Description = items[10].Description.Replace("§7Buy it now: §68,000,000 coins\n\nThis is your own auction!\n\n§7Ends in: §e47h",
            "§7Top bid: §62,000,000 coins\n§7Bidder: §bPlayer3\n\nThis is your own auction!\n\n§7Status: §aEnded!");

        var reading = ManageAuctionsParser.Parse(items, Seen);

        reading.Sold.Should().Be(1);
        reading.Expired.Should().Be(0);
        reading.Ended.Should().Be(0);
    }

    [Test]
    public void EndedWithoutAnyEvidence_IsCountedAsEndedNotExpired()
    {
        var items = Sample(1);
        items[10].Description = items[10].Description.Replace("§7Ends in: §e47h", "§7Status: §aEnded!");

        var reading = ManageAuctionsParser.Parse(items, Seen);

        reading.Ended.Should().Be(1);
        reading.Expired.Should().Be(0);
        reading.Waiting.Should().Be(1);
    }

    [Test]
    public void AuctionOfAnotherSeller_IsCountedAsOthersOnly()
    {
        var reading = ManageAuctionsParser.Parse(Sample(1), Seen, "SomeoneElse");

        reading.Others.Should().Be(13);
        reading.Active.Should().Be(0);
        reading.Waiting.Should().Be(0);
        reading.InUse.Should().Be(13);
    }

    [TestCase("player5")]
    [TestCase("PLAYER5")]
    [TestCase("Player5")]
    public void SellerMatch_IgnoresCase(string name)
    {
        var reading = ManageAuctionsParser.Parse(Sample(1), Seen, name);

        reading.Active.Should().Be(13);
        reading.Others.Should().Be(0);
    }

    [Test]
    public void SellerWithSeveralBracketGroups_IsMatched()
    {
        var items = Sample(1);
        items[10].Description = items[10].Description.Replace("[MVP§6+§7] Player5", "[123] [MVP§6+§7] Player5");
        items[10].Description.Should().Contain("[123]");

        var reading = ManageAuctionsParser.Parse(items, Seen, "Player5");

        reading.Active.Should().Be(13);
        reading.Others.Should().Be(0);
    }

    [Test]
    public void LaterPage_IsNotStored()
    {
        var items = Sample(1);
        items[30] = new Item { ItemName = "Previous Page", Description = "Page 1" };

        ManageAuctionsParser.Parse(items, Seen).Should().BeNull();
    }

    [Test]
    public void PlayerInventoryPart_IsNotCounted()
    {
        var auction = Sample(1)[10];
        var items = Sample(1).Take(36).Concat(Enumerable.Repeat(auction, 36)).ToList();

        ManageAuctionsParser.Parse(items, Seen).Active.Should().Be(13);
    }

    [TestCase("Manage Auctions", true)]
    [TestCase("§aManage Auctions", true)]
    [TestCase("Auction View", false)]
    [TestCase("Manage Auctions Extra", false)]
    [TestCase(null, false)]
    public void RecognisesTheTitle(string title, bool expected) => ManageAuctionsParser.IsManageAuctions(title).Should().Be(expected);

    private static MockedUpdateArgs Args(string title = "Manage Auctions", int sample = 2, Guid? profile = null)
    {
        var state = new StateObject
        {
            PlayerId = "Ekwav",
            McInfo = new McInfo { Uuid = Guid.NewGuid(), Name = SampleSellers[sample < SampleSellers.Length ? sample : 0] },
            ExtractedInfo = new ExtractedInfo { CurrentProfileId = profile ?? Profile }
        };
        return new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage
            {
                Kind = UpdateMessage.UpdateKind.INVENTORY, UserId = "synthetic", ReceivedAt = Seen,
                Chest = new ChestView { Name = title, Items = Sample(sample) }
            }
        };
    }

    [Test]
    public async Task StoresTheReadingForTheCurrentProfile()
    {
        var args = Args();

        await new ManageAuctionsListener().Process(args);

        args.currentState.ExtractedInfo.AuctionSlots[Profile].Should().BeEquivalentTo(new AuctionSlotsReading { Active = 7, Sold = 2, SeenAt = Seen });
    }

    /// <summary>Regression: a future ReceivedAt (clock skew) must not be stored as seen time.</summary>
    [Test]
    public async Task FutureReceivedAt_IsCapped()
    {
        var args = Args();
        args.msg.ReceivedAt = DateTime.UtcNow.AddDays(30);

        await new ManageAuctionsListener().Process(args);

        args.currentState.ExtractedInfo.AuctionSlots[Profile].SeenAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Test]
    public async Task OlderView_DoesNotReplaceANewerReading()
    {
        var args = Args();
        args.currentState.ExtractedInfo.AuctionSlots[Profile] = new AuctionSlotsReading { Active = 1, SeenAt = Seen.AddHours(1) };

        await new ManageAuctionsListener().Process(args);

        args.currentState.ExtractedInfo.AuctionSlots[Profile].Active.Should().Be(1);
    }

    [Test]
    public async Task OtherMenusUnknownProfileAndAlphaNetwork_AreSkipped()
    {
        var other = Args("Auction View");
        var noProfile = Args(profile: Guid.Empty);
        var alpha = Args();
        alpha.currentState.ExtractedInfo.OnAlphaNetwork = true;
        var tab = Args();
        tab.msg.Kind = UpdateMessage.UpdateKind.Tab;

        foreach (var args in new[] { other, noProfile, alpha, tab })
            await new ManageAuctionsListener().Process(args);

        new[] { other, noProfile, alpha, tab }.Should().OnlyContain(a => a.currentState.ExtractedInfo.AuctionSlots.Count == 0);
    }

    [Test]
    public void CopyConstructor_KeepsTheReadings()
    {
        var info = new ExtractedInfo();
        info.AuctionSlots[Profile] = new AuctionSlotsReading { Active = 3, Sold = 1, Expired = 2, Ended = 4, Others = 5, SeenAt = Seen };

        var copy = new ExtractedInfo(info);

        copy.AuctionSlots[Profile].Should().BeEquivalentTo(info.AuctionSlots[Profile]);
        copy.AuctionSlots[Profile].Should().NotBeSameAs(info.AuctionSlots[Profile]);
    }

    [Test]
    public void MessagePack_RoundTripsTheReadings()
    {
        var info = new ExtractedInfo();
        info.AuctionSlots[Profile] = new AuctionSlotsReading { Active = 3, Sold = 1, Expired = 2, Ended = 4, Others = 5, SeenAt = Seen };

        var bytes = MessagePack.MessagePackSerializer.Serialize(info);

        MessagePack.MessagePackSerializer.Deserialize<ExtractedInfo>(bytes).AuctionSlots[Profile].Should().BeEquivalentTo(info.AuctionSlots[Profile]);
    }
}
