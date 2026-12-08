#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Recommendations;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tests;
using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Batch 4 audit, Garden Visitors: items bought for a visitor or taken from the sacks never reached the task as a cost
/// (production 2026-12-08: "686670x BAZAAR_PURCHASE, 665x SKYBLOCK_COPPER" and nothing else). The accepted offer's requested
/// items are charged at their market value now, and the inventory or sack decrease of the same hand-in is not charged again.
/// Offers are the real menu samples of Mock/visitorOffers.json (sample 4: Duncan asks for 7 Enchanted Melon).
/// </summary>
public class VisitorHandInTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly DateTime At = new(2026, 12, 7, 15, 50, 0, DateTimeKind.Utc);
    private const string Melon = "ENCHANTED_MELON";
    private const string Accepted = "OFFER ACCEPTED with Duncan (RARE)";

    [TearDown]
    public void Reset()
    {
        ScheduledChanges.SetNowForTest(null);
        TaskRateOptions.FullValueRates = false;
    }

    [Test]
    public async Task BoughtHandIn_IsChargedAtTheOffer_AndThePurchaseCoinsStayOut()
    {
        var state = State();
        // the realistic period of the audit: copper and purchase coins, the bought melons never showed as a count
        state.ItemsCollectedRecently[PseudoItems.BAZAAR_PURCHASE] = 686_670;
        state.ItemsCollectedRecently[PseudoItems.COPPER] = 665;
        await View(state, Menu(4), At);

        await Chat(state, At.AddSeconds(2), Accepted);

        state.ItemsCollectedRecently[Melon].Should().Be(-7);
        TaskRateOptions.FullValueRates = true;
        var owned = TaskPeriodFolder.FilterOwnedItems(state.ItemsCollectedRecently, new GardenVisitorsTask());
        owned.Should().BeEquivalentTo(new Dictionary<string, int> { [Melon] = -7, [PseudoItems.COPPER] = 665 },
            "the hand-in is the cost, the purchase coins are not charged on top");
    }

    [Test]
    public async Task InventoryHandIn_DiffedAfterTheChatLine_IsChargedOnce()
    {
        var state = State();
        await View(state, Menu(4, MelonStack(9)), At);
        await Chat(state, At.AddSeconds(2), Accepted);

        // minutes later the next view (another visitor's menu) shows 7 of the 9 melons gone
        await View(state, Menu(0, MelonStack(2)), At.AddMinutes(4));

        state.ItemsCollectedRecently[Melon].Should().Be(-7);
        Reading(state).HandInCredits.Should().NotContainKey(Melon, "the inventory held all of it, nothing is left for the sacks");
        Reading(state).HandInInventory.Should().BeEmpty("the diff added the inventory part back");
    }

    /// <summary>
    /// Review finding: the next view's diff also holds what was farmed meanwhile. 3 melons handed in (and 4 from the sacks),
    /// then 8 picked up: the view shows 8, a diff of +5. The inventory part is added back, so the period books the 8 gained
    /// and the 7 handed in, not 5 and 7 plus another 3.
    /// </summary>
    [Test]
    public async Task StackThatGrewAfterTheAcceptance_BooksTheGainAndTheHandInOnce()
    {
        var state = State();
        await View(state, Menu(4, MelonStack(3)), At);
        await Chat(state, At.AddSeconds(2), Accepted);

        await View(state, Menu(0, MelonStack(8)), At.AddSeconds(20));
        await Chat(state, At.AddSeconds(30), "Removed items:\n -4 Enchanted Melon (Sack)\nfiller\nfiller");

        state.ItemsCollectedRecently[Melon].Should().Be(8 - 7);
    }

    /// <summary>
    /// The next view was uploaded before the chat batch with the acceptance and still shows 2 of the 7 melons: its diff booked
    /// -5. The menu held all 7, so the inventory part was booked (2 picked up after the hand-in) and nothing more is charged.
    /// </summary>
    [Test]
    public async Task InventoryHandIn_DiffedBeforeTheChatLine_IsNotChargedAgain()
    {
        var state = State();
        await View(state, Menu(4, MelonStack(7)), At);
        await View(state, Menu(0, MelonStack(2)), At.AddSeconds(1));
        state.ItemsCollectedRecently[Melon].Should().Be(-5, "the diff booked what left the inventory");

        await Chat(state, At.AddSeconds(2), Accepted);

        state.ItemsCollectedRecently[Melon].Should().Be(-5);
    }

    /// <summary>If the game took 2 of them from the sacks instead, the sack line says so and is booked: still -7 in total.</summary>
    [Test]
    public async Task InventoryHandIn_DiffedBeforeTheChatLine_SackLineBooksTheRest()
    {
        var state = State();
        await View(state, Menu(4, MelonStack(7)), At);
        await View(state, Menu(0, MelonStack(2)), At.AddSeconds(1));
        await Chat(state, At.AddSeconds(2), Accepted);

        await Chat(state, At.AddSeconds(30), "Removed items:\n -2 Enchanted Melon (Sack)\nfiller\nfiller");

        state.ItemsCollectedRecently[Melon].Should().Be(-7);
    }

    /// <summary>Review finding: a sack line in the same batch after the acceptance must find the credits (it was booked first).</summary>
    [Test]
    public async Task SackLineInTheSameBatch_IsChargedOnce()
    {
        var state = State();
        await View(state, Menu(4), At);

        await Chat(state, At.AddSeconds(2), Accepted, "Removed items:\n -7 Enchanted Melon (Sack)\nfiller\nfiller");

        state.ItemsCollectedRecently[Melon].Should().Be(-7);
    }

    /// <summary>
    /// The inventory diff only compares tags the newer view still holds, so a stack handed in completely was never booked
    /// (why hand-ins rarely showed as negative counts): the acceptance charges all of it.
    /// </summary>
    [Test]
    public async Task WholeStackHandedIn_DiffedBeforeTheChatLine_IsChargedByTheOffer()
    {
        var state = State();
        await View(state, Menu(4, MelonStack(7)), At);
        await View(state, Menu(0), At.AddSeconds(1));
        state.ItemsCollectedRecently.Should().NotContainKey(Melon);

        await Chat(state, At.AddSeconds(2), Accepted);

        state.ItemsCollectedRecently[Melon].Should().Be(-7);
    }

    [Test]
    public async Task PartlyFromTheInventory_PartlyFromTheSacks_IsChargedOnce()
    {
        var state = State();
        await View(state, Menu(4, MelonStack(3)), At);
        await Chat(state, At.AddSeconds(2), Accepted);
        await View(state, Menu(0), At.AddSeconds(5));

        await Chat(state, At.AddSeconds(30), "Removed items:\n -4 Enchanted Melon (Sack)\nfiller\nfiller");

        state.ItemsCollectedRecently[Melon].Should().Be(-7);
    }

    [Test]
    public async Task SackLineLongAfterTheAcceptance_IsAnotherDecrease()
    {
        var state = State();
        await View(state, Menu(4), At);
        await Chat(state, At.AddSeconds(2), Accepted);
        await View(state, Menu(0), At.AddSeconds(5));

        await Chat(state, At.AddSeconds(2) + VisitorHandIn.SackCreditWindow + TimeSpan.FromSeconds(1),
            "Removed items:\n -4 Enchanted Melon (Sack)\nfiller\nfiller");

        state.ItemsCollectedRecently[Melon].Should().Be(-11);
    }

    [Test]
    public async Task CreditsSurviveTheNextVisitorMenu()
    {
        var state = State();
        await View(state, Menu(4), At);
        await Chat(state, At.AddSeconds(2), Accepted);

        await View(state, Menu(0), At.AddSeconds(5));

        Reading(state).HandInCredits.Should().ContainKey(Melon).WhoseValue.Should().Be(7);
        Reading(state).HandInViewPending.Should().BeFalse();
    }

    [Test]
    public async Task RefusedOffer_ChargesNothing_ButForgetsIt()
    {
        var state = State();
        await View(state, Menu(4, MelonStack(7)), At);

        await Chat(state, At.AddSeconds(2), "OFFER REFUSED with Duncan (RARE)");

        state.ItemsCollectedRecently.Should().NotContainKey(Melon);
        Reading(state).Offers.Should().NotContain(o => o.Name == "Duncan");
    }

    [Test]
    public async Task BeforeTheStart_TheAcceptanceChargesNothing()
    {
        var state = State();
        ScheduledChanges.SetNowForTest(ScheduledChanges.VisitorHandInChargeFrom.AddTicks(-1));
        await View(state, Menu(4), At);

        await Chat(state, At.AddSeconds(2), Accepted);

        state.ItemsCollectedRecently.Should().NotContainKey(Melon);
    }

    [Test]
    public async Task AnItemNameWithoutATag_IsNotCharged()
    {
        var state = State();
        await View(state, Menu(4), At);

        await Chat(state, At.AddSeconds(2), withNames: false, Accepted);

        state.ItemsCollectedRecently.Should().NotContainKey(Melon);
    }

    [Test]
    public void AliasNames_ResolveWithoutTheItemList()
    {
        var state = State();
        var reading = new VisitorsReading();
        var offer = new VisitorOffer { Name = "Old Shaman Nyko", SeenAt = At, Required = [new() { Name = "Enchanted Cocoa Beans", Count = 392 }] };

        var charged = VisitorHandIn.Charge(state, reading, offer, VisitorValuation.AliasOf, At);

        charged.Should().BeEquivalentTo(new Dictionary<string, int> { ["ENCHANTED_COCOA"] = 392 });
        reading.HandInViewPending.Should().BeTrue("no menu view was seen, the next view may still carry the inventory part");
    }

    [TestCase("OFFER ACCEPTED with Duncan (RARE)", true)]
    [TestCase("§6§lOFFER ACCEPTED §8with §9Duncan §8(§9§lRARE§8)", true)]
    [TestCase("OFFER REFUSED with Duncan (RARE)", false)]
    [TestCase("Duncan: OFFER ACCEPTED with Duncan (RARE)", false)]
    public void IsAcceptLine(string line, bool expected) => VisitorHandIn.IsAcceptLine(line).Should().Be(expected);

    private static VisitorsReading Reading(StateObject state) => state.ExtractedInfo.Visitors[Profile];

    /// <summary>A player on the Garden profile, from the start of the change on (pinned per test: the clock is an async local).</summary>
    private static StateObject State()
    {
        ScheduledChanges.SetNowForTest(ScheduledChanges.VisitorHandInChargeFrom);
        var state = new StateObject { PlayerId = "p1", McInfo = new McInfo { Uuid = Guid.NewGuid(), Name = "p1" }, ExtractedInfo = new ExtractedInfo() };
        state.ExtractedInfo.CurrentProfileId = Profile;
        return state;
    }

    private static Item MelonStack(int count) => new() { Tag = Melon, ItemName = "§9Enchanted Melon", Count = count };

    /// <summary>The sample menu with <paramref name="inventory"/> in the player slots after its 54 menu slots.</summary>
    private static ChestView Menu(int sample, params Item[] inventory)
    {
        // uploads carry empty slots as empty items, the sample leaves them null
        var items = ComposterParserTests.Sample("visitorOffers", sample).Select(i => i ?? new Item()).ToList();
        for (var i = 0; i < inventory.Length; i++)
            items[54 + i] = inventory[i];
        var title = Newtonsoft.Json.Linq.JArray.Parse(System.IO.File.ReadAllText("Mock/visitorOffers.json"))[sample]["title"]!.ToString();
        return new ChestView { Name = title, Items = items };
    }

    private static MockedUpdateArgs Args(StateObject state, UpdateMessage msg, bool withNames = true)
    {
        var args = new MockedUpdateArgs { currentState = state, msg = msg };
        args.AddService<ILogger<CollectionListener>>(Microsoft.Extensions.Logging.Abstractions.NullLogger<CollectionListener>.Instance);
        if (!withNames)
            return args;
        var itemsApi = new Mock<Coflnet.Sky.Items.Client.Api.IItemsApi>();
        itemsApi.Setup(i => i.ItemNamesGetAsync(It.IsAny<int>(), It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new List<Coflnet.Sky.Items.Client.Model.ItemPreview> { new() { Name = "Enchanted Melon", Tag = Melon } });
        args.AddService(itemsApi.Object);
        return args;
    }

    /// <summary>An inventory upload through the production handler order: RecentViewsUpdate, CollectionListener, VisitorListener.</summary>
    private static async Task View(StateObject state, ChestView chest, DateTime at)
    {
        var args = Args(state, new UpdateMessage { Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = "p1", UserId = "u", Chest = chest, ReceivedAt = at });
        await new RecentViewsUpdate().Process(args);
        await new CollectionListener().Process(args);
        await new VisitorListener().Process(args);
    }

    private static Task Chat(StateObject state, DateTime at, params string[] lines) => Chat(state, at, true, lines);

    /// <summary>A chat batch through the production handler order: CollectionListener (charges), VisitorListener (forgets the offer).</summary>
    private static async Task Chat(StateObject state, DateTime at, bool withNames, params string[] lines)
    {
        var args = Args(state, new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, PlayerId = "p1", UserId = "u", ChatBatch = [.. lines], ReceivedAt = at }, withNames);
        await new CollectionListener().Process(args);
        await new VisitorListener().Process(args);
    }
}
