#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class AuctionSlotsProviderTests
{
    private static readonly Guid Profile = Guid.NewGuid();

    private static async Task<IReadOnlyList<Recommendation>> Evaluate(int active, int sold = 0, int expired = 0, TimeSpan? age = null,
        RecommendationPreferences prefs = null, Action<StateObject> adjust = null, bool cookie = true, int ended = 0, int others = 0, ICoopMembers coop = null)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.AuctionSlots[Profile] = new AuctionSlotsReading
        { Active = active, Sold = sold, Expired = expired, Ended = ended, Others = others, SeenAt = Now - (age ?? TimeSpan.FromMinutes(5)) };
        state.ExtractedInfo.BoosterCookieExpires = cookie ? Now.AddDays(1) : default;
        adjust?.Invoke(state);
        return await new AuctionSlotsProvider(coop).Evaluate(Context(state, prefs: prefs), default);
    }

    [Test]
    public async Task FewerThanHalfUsed_RecommendsListingWithCraftAndAuctionHousePointers()
    {
        var item = (await Evaluate(active: 6)).Should().ContainSingle().Subject;

        item.Kind.Should().Be("auction_slots");
        item.Id.Should().Be("auction_slots:list");
        item.Type.Should().Be(RecommendationTypes.Housekeeping);
        item.OnClick.Should().Be("/cofl craft ah");
        item.Steps.Select(s => s.OnClick).Should().Equal("/cofl craft ah", "/ah");
        item.Summary.Should().Contain("6 of 14");
        item.Value.Should().BeNull("no coins can be derived from slot usage");
        item.DataState.Should().Be(DataStates.Fresh);
        item.DataSeenAt.Should().Be(Now - TimeSpan.FromMinutes(5));
    }

    [Test]
    public async Task EndedAuctionsStillHoldSlots_SoNoListingIsAsked()
    {
        // 5 running + 8 sold: 13 of 14 slots are blocked until claimed
        var items = await Evaluate(active: 5, sold: 8);

        items.Select(i => i.Id).Should().Equal("auction_slots:claim");
    }

    [Test]
    public async Task ListSummary_CountsEndedAuctionsAsUsed()
    {
        var item = (await Evaluate(active: 2, ended: 3)).Single(i => i.Id == "auction_slots:list");

        item.Summary.Should().Contain("5 of 14");
    }

    [Test]
    public async Task CoopMemberAuctions_BlockListingButAreNothingToClaim()
    {
        (await Evaluate(active: 1, others: 13)).Should().BeEmpty("14 of 14 slots may be taken, and the others' auctions are not ours to claim");
        (await Evaluate(active: 1, others: 3)).Select(i => i.Id).Should().Equal("auction_slots:list");
    }

    [TestCase(7)]
    [TestCase(14)]
    [TestCase(27)]
    public async Task HalfOrMoreUsed_RecommendsNothing(int active) => (await Evaluate(active)).Should().BeEmpty();

    [Test]
    public async Task SoldAuctions_AreAClaimItem()
    {
        var item = (await Evaluate(active: 9, sold: 2)).Should().ContainSingle().Subject;

        item.Id.Should().Be("auction_slots:claim");
        item.Type.Should().Be(RecommendationTypes.Collect);
        item.Title.Should().Be("Claim 2 sold auctions");
        item.Steps.Last().Total.Should().Be(2);
    }

    [TestCase(0, 0, "Claim 1 ended auction", 1)]
    [TestCase(1, 1, "Claim 2 ended auctions", 0)]
    [TestCase(1, 0, "Claim 1 sold auction")]
    [TestCase(0, 3, "Take back 3 expired auctions")]
    [TestCase(2, 1, "Claim 3 ended auctions")]
    public async Task ClaimTitle_FollowsWhatEnded(int sold, int expired, string title, int ended = 0)
        => (await Evaluate(active: 9, sold, expired, ended: ended)).Single().Title.Should().Be(title);

    [Test]
    public async Task ClaimSummary_DropsZeroParts()
    {
        (await Evaluate(active: 9, sold: 2)).Single().Summary.Should().Be("2 sold auctions are waiting in Manage Auctions.");
        (await Evaluate(active: 9, sold: 1, expired: 1)).Single().Summary.Should().Be("1 sold and 1 expired auctions are waiting in Manage Auctions.");
    }

    [Test]
    public async Task WithoutBoosterCookie_NoAhClickAndTheHubIsNamed()
    {
        var items = await Evaluate(active: 2, sold: 1, cookie: false);

        items.SelectMany(i => i.Steps).Select(s => s.OnClick).Should().NotContain("/ah");
        items.Single(i => i.Id == "auction_slots:claim").OnClick.Should().Be("/warp hub");
        items.Single(i => i.Id == "auction_slots:claim").Steps[0].Text.Should().Be("Open Manage Auctions at the Auction House in the Hub");
        items.Single(i => i.Id == "auction_slots:list").Steps[1].Text.Should().Be("Create the auction at the Auction House in the Hub");
    }

    [Test]
    public async Task WithBoosterCookie_AhIsTheClick()
    {
        var item = (await Evaluate(active: 9, sold: 1, cookie: true)).Single();

        item.OnClick.Should().Be("/ah");
        item.Steps[0].OnClick.Should().Be("/ah");
        item.Steps[0].Text.Should().Be("Open Manage Auctions");
    }

    [Test]
    public async Task ScanWithoutCookie_PointsToTheHub()
    {
        var item = (await Evaluate(active: 1, age: TimeSpan.FromDays(1), cookie: false)).Single();

        item.OnClick.Should().Be("/warp hub");
        item.Steps.Single().OnClick.Should().BeNull();
    }

    [Test]
    public async Task ClaimAndFewSlotsUsed_GiveBothItems()
        => (await Evaluate(active: 2, sold: 1)).Select(i => i.Id).Should().Equal("auction_slots:claim", "auction_slots:list");

    [Test]
    public async Task NoReading_IsAScan()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;

        var item = (await new AuctionSlotsProvider().Evaluate(Context(state), default)).Should().ContainSingle().Subject;

        item.Type.Should().Be(RecommendationTypes.Scan);
        item.DataState.Should().Be(DataStates.Missing);
        item.DataSeenAt.Should().BeNull();
        item.Steps.Single().Text.Should().Be("Open Manage Auctions at the Auction House in the Hub");
    }

    [Test]
    public async Task ReadingOlderThanTheMaximumAge_IsAScan()
    {
        var item = (await Evaluate(active: 1, sold: 1, age: AuctionSlotsProvider.MaxReadingAge + TimeSpan.FromMinutes(1))).Should().ContainSingle().Subject;

        item.Id.Should().Be("auction_slots:scan");
        item.DataState.Should().Be(DataStates.Stale);
    }

    [Test]
    public async Task ReadingBeforeTheFirstLogin_IsAScanNotATrustedValue()
    {
        var item = (await Evaluate(active: 1, adjust: s => s.AuthenticatedSince = Now - TimeSpan.FromMinutes(1))).Should().ContainSingle().Subject;

        item.Id.Should().Be("auction_slots:scan");
        item.DataState.Should().Be(DataStates.Stale);
    }

    [Test]
    public async Task ScanStep_IsDoneWhenTheMenuWasJustOpened()
    {
        var item = (await Evaluate(active: 1, age: TimeSpan.FromDays(1), adjust: s =>
            s.RecentViews.Enqueue(new ChestView { Name = "Manage Auctions", OpenedAt = Now - TimeSpan.FromMinutes(1) }))).Single();

        item.Steps.Single().Status.Should().Be(GuideStepStatus.Done);
    }

    [Test]
    public async Task ReadingOfAnotherProfile_IsAScan()
        => (await Evaluate(active: 1, adjust: s => s.ExtractedInfo.CurrentProfileId = Guid.NewGuid())).Single().Id.Should().Be("auction_slots:scan");

    [Test]
    public async Task UnknownProfile_RecommendsNothing()
        => (await Evaluate(active: 1, adjust: s => s.ExtractedInfo.CurrentProfileId = Guid.Empty)).Should().BeEmpty();

    [Test]
    public async Task HiddenKind_RecommendsNothing()
    {
        var prefs = new RecommendationPreferences();
        prefs.Entries.Add(new RecommendationPreference { Kind = "auction_slots", ItemId = "", Disabled = true });

        (await Evaluate(active: 1, sold: 1, prefs: prefs)).Should().BeEmpty();
    }

    private sealed class FixedMembers(int? count) : ICoopMembers
    {
        public Guid AskedPlayer, AskedProfile;
        public int? Cached(Guid playerUuid, Guid profileId)
        {
            (AskedPlayer, AskedProfile) = (playerUuid, profileId);
            return count;
        }
    }

    [Test]
    public async Task CoopOfThree_HasTwentyAuctionSlots_SharedByTheMembers()
    {
        // 14 + 3 * (3 - 1) = 20: 4 own + 5 of the other members = 9 of 20 is below half
        var members = new FixedMembers(3);

        var item = (await Evaluate(active: 4, others: 5, coop: members)).Should().ContainSingle().Subject;

        item.Id.Should().Be("auction_slots:list");
        item.Summary.Should().Contain("9 of 20").And.Contain("3-player co-op").And.NotContain("assumed");
        members.AskedProfile.Should().Be(Profile);
        members.AskedPlayer.Should().NotBe(Guid.Empty);
    }

    [Test]
    public async Task CoopMembersAuctions_CountAsInUse_AgainstTheSharedLimit()
    {
        // 6 own + 5 of others = 11 of 20 is more than half, so no listing is asked
        (await Evaluate(active: 6, others: 5, coop: new FixedMembers(3))).Should().BeEmpty();
    }

    [Test]
    public async Task UnknownMemberCount_AssumesALonePlayer()
    {
        var item = (await Evaluate(active: 6, coop: new FixedMembers(null))).Should().ContainSingle().Subject;

        item.Summary.Should().Contain("6 of 14");
    }

    [Test]
    public async Task UnknownMemberCount_WithAuctionsOfOthers_AssumesAtLeastTwoMembers()
    {
        var item = (await Evaluate(active: 2, others: 1, coop: new FixedMembers(null))).Should().ContainSingle().Subject;

        item.Summary.Should().Contain("3 of 17");
    }

    [Test]
    public void Limit_Is14PlusThreePerFurtherMember()
    {
        var reading = new AuctionSlotsReading { Active = 1 };

        AuctionSlotsProvider.LimitOf(reading, 1).Should().Be(14);
        AuctionSlotsProvider.LimitOf(reading, 2).Should().Be(17);
        AuctionSlotsProvider.LimitOf(reading, 5).Should().Be(26);
        AuctionSlotsProvider.LimitOf(reading, 0).Should().Be(14, "a nonsensical count does not shrink the limit");
    }

    [Test]
    public void LimitNeverDropsBelowWhatWasSeen()
    {
        AuctionSlotsProvider.LimitOf(new AuctionSlotsReading { Active = 20, Sold = 3 }).Should().Be(23);
        AuctionSlotsProvider.LimitOf(new AuctionSlotsReading { Active = 2 }).Should().Be(AuctionSlotsProvider.SlotLimit);
    }

    [Test]
    public void Kind_IsATradingKindShownByDefault()
    {
        var kind = new AuctionSlotsProvider().Kinds.Single();

        kind.Group.Should().Be("Trading");
        kind.DefaultEnabled.Should().BeTrue();
        kind.NeedsTaskList.Should().BeFalse();
    }
}
