#nullable disable
using System;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>Against real samples of the production MenuSample store (Mock/visitorOffers.json, Mock/visitorLogbook.json).</summary>
public class VisitorParserTests
{
    private static readonly DateTime Seen = new(2026, 12, 7, 15, 50, 0, DateTimeKind.Utc);

    private static VisitorOffer Offer(int sample)
    {
        var json = Newtonsoft.Json.Linq.JArray.Parse(System.IO.File.ReadAllText("Mock/visitorOffers.json"));
        return VisitorParser.ReadOffer((string)json[sample]["title"], ComposterParserTests.Sample("visitorOffers", sample), Seen);
    }

    // sample, visitor, copper, bits, can accept
    [TestCase(0, "Tom", 20, 8, false)]
    [TestCase(1, "Tom", 24, 0, true)]
    [TestCase(2, "Tom", 33, 0, false)]
    [TestCase(3, "Duncan", 101, 8, true)]
    [TestCase(6, "Fann", 71, 9, false)]
    [TestCase(8, "Fann", 101, 0, true)]
    [TestCase(9, "Moby", 89, 7, false)]
    [TestCase(11, "Old Shaman Nyko", 26, 8, true)]
    [TestCase(13, "Old Shaman Nyko", 18, 11, false)]
    public void Offer_ReadsVisitorCopperBitsAndWhetherTheItemsAreThere(int sample, string name, int copper, int bits, bool canAccept)
    {
        var offer = Offer(sample);

        (offer.Name, offer.Copper, offer.Bits, offer.CanAccept, offer.SeenAt).Should().Be((name, copper, bits, canAccept, Seen));
    }

    [Test]
    public void Offer_ReadsRequiredItemsRewardItemsAndRarity()
    {
        var offer = Offer(0);

        offer.Rarity.Should().Be("UNCOMMON");
        offer.Required.Select(i => (i.Name, i.Count)).Should().Equal(("Enchanted Sugar Cane", 2));
        offer.RewardItems.Select(i => (i.Name, i.Count)).Should().Equal(("Dung", 1), ("Fine Flour", 1));
    }

    [Test]
    public void Offer_ReadsCountsOfRewardsAndLargeRequirements()
    {
        Offer(3).RewardItems.Select(i => (i.Name, i.Count)).Should().Equal(("Tasty Cheese", 1), ("Fine Flour", 3));
        Offer(8).Required.Select(i => (i.Name, i.Count)).Should().Equal(("Enchanted Brown Mushroom", 418));
        Offer(3).Rarity.Should().Be("RARE");
    }

    [Test]
    public void Offer_WithoutCount_IsOneItem()
    {
        Offer(13).Required.Select(i => (i.Name, i.Count)).Should().Equal(("Compacted Moonflower", 1));
    }

    [Test]
    public void Offer_ExperienceLinesAreNotItems()
    {
        Offer(0).RewardItems.Select(i => i.Name).Should().NotContain(n => n.Contains("XP") || n.Contains("Experience") || n.Contains("Copper"));
    }

    [Test]
    public void OtherMenus_AreNoOffers()
    {
        VisitorParser.IsOfferMenu(ComposterParserTests.Sample("bankMenu", 0)).Should().BeFalse();
        VisitorParser.IsOfferMenu(ComposterParserTests.Sample("visitorLogbook", 0)).Should().BeFalse();
        VisitorParser.ReadOffer("Bank", ComposterParserTests.Sample("bankMenu", 0), Seen).Should().BeNull();
    }

    [Test]
    public void Offer_WithoutRewardList_IsUnreadable()
    {
        var items = ComposterParserTests.Sample("visitorOffers", 0);
        items.First(i => i?.ItemName == "Accept Offer").Description = "Click to give!";

        VisitorParser.ReadOffer("Tom", items, Seen).Should().BeNull();
    }

    private static string Mutated(string find, string replace)
    {
        var items = ComposterParserTests.Sample("visitorOffers", 0);
        var accept = items.First(i => i?.ItemName == "Accept Offer");
        accept.Description = accept.Description.Replace(find, replace);
        return VisitorParser.ReadOffer("Tom", items, Seen) == null ? "null" : "offer";
    }

    private static VisitorOffer MutatedOffer(string find, string replace)
    {
        var items = ComposterParserTests.Sample("visitorOffers", 0);
        var accept = items.First(i => i?.ItemName == "Accept Offer");
        accept.Description = accept.Description.Replace(find, replace);
        return VisitorParser.ReadOffer("Tom", items, Seen);
    }

    [Test]
    public void Offer_WithoutRequiredItems_IsUnreadable()
    {
        Mutated("Items Required:\n §9Enchanted Sugar Cane §8x2\n\n", "").Should().Be("null", "no Items Required section");
        Mutated("Items Required:\n §9Enchanted Sugar Cane §8x2\n", "Items Required:\n").Should().Be("null", "an empty section");
    }

    [Test]
    public void Offer_WithAnAbsurdItemCount_IsUnreadable()
    {
        Mutated("x2", "x99999999999999999999").Should().Be("null", "the count does not fit an int");
    }

    [Test]
    public void Offer_WithTooManyRequiredLines_OrAnOverlongName_IsUnreadable()
    {
        var many = string.Concat(Enumerable.Range(0, VisitorParser.MaxItemLines + 1).Select(i => $" §9Item {i}\n"));
        Mutated(" §9Enchanted Sugar Cane §8x2\n", many).Should().Be("null");
        Mutated("Enchanted Sugar Cane", new string('A', 65)).Should().Be("null");
    }

    [Test]
    public void Offer_CopperAndBits_AreClamped()
    {
        var offer = MutatedOffer("+§c20 Copper", "+§c999999999999 Copper");

        offer.Copper.Should().Be(VisitorParser.MaxReward);
    }

    [Test]
    public void Offer_BrassReward_CountsAsCopper()
    {
        // 0.28 renamed the Garden currency to Brass; the visitor reward line follows the new name
        var offer = MutatedOffer("+§c20 Copper", "+§c37 Brass");

        offer.Copper.Should().Be(37);
    }

    [Test]
    public void Offer_RewardItems_AreCapped()
    {
        var many = string.Concat(Enumerable.Range(0, 30).Select(i => $" §aReward {i}\n"));

        MutatedOffer(" §aDung\n", many).RewardItems.Should().HaveCount(VisitorParser.MaxItemLines);
    }

    [TestCase("§aOFFER ACCEPTED with §fDuncan §8(§9RARE§8)", "Duncan")]
    [TestCase("OFFER ACCEPTED with Old Shaman Nyko (UNCOMMON)", "Old Shaman Nyko")]
    [TestCase("OFFER REFUSED with Tom (UNCOMMON)", "Tom")]
    [TestCase("Duncan: OFFER ACCEPTED with Tom (RARE)", null)]
    [TestCase("[NPC] Duncan: Thanks!", null)]
    public void AcceptedVisitor_ReadsTheChatLine(string line, string expected)
    {
        VisitorParser.AcceptedVisitor(line).Should().Be(expected);
    }

    [Test]
    public void Forget_DropsOnlyAnOfferReadBeforeTheLine()
    {
        var reading = new VisitorsReading();
        VisitorParser.Store(reading, Offer(0));

        VisitorParser.Forget(reading, "tom", Seen.AddSeconds(-1)).Should().BeFalse("the offer was read after the line");
        VisitorParser.Forget(reading, "tom", Seen).Should().BeTrue();

        reading.Offers.Should().BeEmpty();
    }

    [TestCase("1d 7h", 31 * 3600)]
    [TestCase("2m 59s", 179)]
    [TestCase("3d", null)]
    [TestCase("99999999999999999999s", null)]
    [TestCase("40h 40h", null)]
    public void ParseDuration_RejectsAbsurdValues(string text, int? seconds)
    {
        BankParser.ParseDuration(text)?.TotalSeconds.Should().Be(seconds);
        (BankParser.ParseDuration(text) == null).Should().Be(seconds == null);
    }

    [TestCase(0, 179, 491)]
    [TestCase(1, 356, 900)]
    public void Logbook_ReadsTheCountdownAndTheInterval(int sample, int nextSeconds, int intervalSeconds)
    {
        var reading = new VisitorsReading();

        VisitorParser.ApplyLogbook(reading, ComposterParserTests.Sample("visitorLogbook", sample), Seen).Should().BeTrue();

        (reading.NextVisitorAt, reading.VisitorIntervalSeconds, reading.LogbookSeenAt)
            .Should().Be((Seen.AddSeconds(nextSeconds), intervalSeconds, Seen));
    }

    [Test]
    public void Logbook_OlderViewDoesNotReplaceANewerOne()
    {
        var reading = new VisitorsReading();
        VisitorParser.ApplyLogbook(reading, ComposterParserTests.Sample("visitorLogbook", 0), Seen);

        VisitorParser.ApplyLogbook(reading, ComposterParserTests.Sample("visitorLogbook", 1), Seen.AddMinutes(-1)).Should().BeFalse();

        reading.VisitorIntervalSeconds.Should().Be(491);
    }

    [Test]
    public void Store_ReplacesTheSameVisitorAndKeepsOthers()
    {
        var reading = new VisitorsReading();
        VisitorParser.Store(reading, Offer(0));
        VisitorParser.Store(reading, Offer(3));
        var newer = Offer(1);
        newer.SeenAt = Seen.AddMinutes(1);

        VisitorParser.Store(reading, newer).Should().BeTrue();

        reading.Offers.Select(o => (o.Name, o.Copper)).Should().BeEquivalentTo(new[] { ("Tom", 24), ("Duncan", 101) });
    }

    [Test]
    public void Store_OlderViewOfTheSameVisitor_IsIgnored()
    {
        var reading = new VisitorsReading();
        VisitorParser.Store(reading, Offer(1));
        var older = Offer(0);
        older.SeenAt = Seen.AddMinutes(-1);

        VisitorParser.Store(reading, older).Should().BeFalse();

        reading.Offers.Single().Copper.Should().Be(24);
    }

    [Test]
    public void Store_ANewView_DropsTheOffersThatAgedOut()
    {
        var reading = new VisitorsReading();
        VisitorParser.Store(reading, Offer(0));
        var later = Offer(3);
        later.SeenAt = Seen + VisitorParser.OfferLifetime + TimeSpan.FromSeconds(1);

        VisitorParser.Store(reading, later);

        reading.Offers.Select(o => o.Name).Should().Equal("Duncan");
    }

    [Test]
    public void Store_KeepsAtMostMaxOffers_Newest()
    {
        var reading = new VisitorsReading();
        for (var i = 0; i < VisitorParser.MaxOffers + 3; i++)
            VisitorParser.Store(reading, new VisitorOffer { Name = "V" + i, SeenAt = Seen.AddSeconds(i) });

        reading.Offers.Should().HaveCount(VisitorParser.MaxOffers);
        reading.Offers.Select(o => o.Name).Should().NotContain("V0");
    }
}
