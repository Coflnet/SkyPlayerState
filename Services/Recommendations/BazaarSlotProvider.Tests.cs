#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tests;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class BazaarSlotProviderTests
{
    private static Offer Order(string tag, bool sell = false, TimeSpan? age = null) => new()
    {
        ItemTag = tag, ItemName = "§a" + tag, IsSell = sell, Amount = 10, Created = Now - (age ?? TimeSpan.FromHours(1))
    };

    private static StateObject StateWith(int orders, TimeSpan? readingAge = null)
    {
        var state = State();
        state.BazaarObservedProfileId = state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        state.BazaarObservedAt = Now - (readingAge ?? TimeSpan.FromMinutes(10));
        state.BazaarUpdatedAt = state.BazaarObservedAt;
        state.BazaarOffers = Enumerable.Range(0, orders).Select(i => Order($"ITEM_{i}")).ToList();
        return state;
    }

    private static StateObject WithoutMenu()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        return state;
    }

    private static StateObject WithInventory(StateObject state, params Item[] items)
    {
        state.Inventory = items.ToList();
        state.DataReceivedAt[ReceivedAtGuard.Inventory] = Now - TimeSpan.FromMinutes(5);
        return state;
    }

    private static StateObject WithCookie(StateObject state)
    {
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);
        return state;
    }

    private static async Task<IReadOnlyList<Recommendation>> Evaluate(StateObject state, RecommendationPreferences prefs = null)
        => await new BazaarSlotProvider().Evaluate(Context(state, prefs: prefs), default);

    [Test]
    public async Task OlderStateWithoutReadingTimesCanScanAndShowSlots()
    {
        var state = StateWith(3);
        state.DataReceivedAt = null;
        (await Evaluate(state)).Should().ContainSingle(x => x.Id == BazaarSlotProvider.FillId);
        state.BazaarObservedAt = default;
        (await Evaluate(state)).Should().ContainSingle(x => x.Id == BazaarSlotProvider.ScanId);
    }

    [Test]
    public async Task DifferentProfileRequiresItsOwnOrdersMenu()
    {
        var state = StateWith(3);
        state.BazaarObservedProfileId = Guid.NewGuid();
        state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        (await Evaluate(state)).Should().ContainSingle(x => x.Id == BazaarSlotProvider.ScanId);
        state.BazaarObservedProfileId = state.ExtractedInfo.CurrentProfileId;
        (await Evaluate(state)).Should().ContainSingle(x => x.Id == BazaarSlotProvider.FillId);
    }

    [Test]
    public async Task ProfileRoundTripAndDelayedMenuRequireANewScan()
    {
        var state = StateWith(3);
        var original = state.ExtractedInfo.CurrentProfileId;
        async Task Switch(Guid profile, int minutesAgo) => await new ProfileSwitchListener().Process(new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = Now.AddMinutes(-minutesAgo),
                ChatBatch = ["Profile ID: " + profile] }
        });
        await Switch(Guid.NewGuid(), 5);
        BuyOrderTotals.For(state, "ITEM_0", "ITEM_0", Now).Any.Should().BeFalse();
        var other = Order("OTHER", sell: true, age: TimeSpan.FromMinutes(4));
        state.BazaarOffers.Add(other);
        await Switch(original, 3);
        await Switch(Guid.NewGuid(), 4);
        state.ExtractedInfo.CurrentProfileId.Should().Be(original);
        (await Evaluate(state)).Single().Id.Should().Be(BazaarSlotProvider.ScanId);
        state.BazaarObservedAt = Now.AddMinutes(-4);
        (await Evaluate(state)).Single().Id.Should().Be(BazaarSlotProvider.ScanId);
        state.BazaarOffers.Should().NotContain(other);
        state.BazaarObservedAt = Now;
        WithInventory(state, InventoryItem("OTHER", 64));
        state.DataReceivedAt[ReceivedAtGuard.Inventory] = Now;
        (await Evaluate(state)).Single().Steps.Should().ContainSingle(s => s.OnClick == "/cofl bz list");
        BazaarSlots.Sellable(state, Now).Should().BeEmpty();
    }

    [Test]
    public async Task FewerThanHalfUsed_EmitsTheFillItem()
    {
        var item = (await Evaluate(StateWith(3))).Should().ContainSingle().Subject;

        item.Kind.Should().Be("bazaar_slots");
        item.Id.Should().Be("bazaar_slots:fill");
        item.Type.Should().Be(RecommendationTypes.Housekeeping);
        item.Title.Should().Be("About 18 free Bazaar order slots");
        item.OnClick.Should().Be("/cofl bz list");
        item.Value.Should().BeNull();
        item.DataState.Should().Be(DataStates.Fresh);
        item.DataSeenAt.Should().Be(Now - TimeSpan.FromMinutes(10));
    }

    [Test]
    public async Task MoreThanHalfUsed_EmitsNothing() => (await Evaluate(StateWith(11))).Should().BeEmpty();

    [Test]
    public async Task AllSlotsUsed_EmitsNothing() => (await Evaluate(StateWith(21))).Should().BeEmpty();

    [Test]
    public async Task WithoutKnownUpgradeState_AssumesTheUpgradedLimitOf21()
    {
        var item = (await Evaluate(StateWith(3))).Should().ContainSingle().Subject;

        item.Title.Should().Be("About 18 free Bazaar order slots");
        item.Summary.Should().Contain("3 of about 21").And.Contain("assumed");
    }

    [Test]
    public async Task FourteenOrdersOpen_WithoutKnownUpgradeState_IsNotFull()
        => (await Evaluate(StateWith(14))).Should().BeEmpty("14 of 21 is more than half and not full, and nothing says the player lacks the upgrade");

    private static StateObject WithObservedLimit(StateObject state, int? limit)
    {
        state.ExtractedInfo.ObservedBazaarOrderLimit = limit;
        return state;
    }

    [Test]
    public async Task PlayerKnownToHaveOnly14_IsToldToUpgradeAtElizabeth()
    {
        var items = await Evaluate(WithObservedLimit(StateWith(14), 14));

        var upgrade = items.Should().ContainSingle().Subject;
        upgrade.Id.Should().Be("bazaar_slots:upgrade");
        upgrade.Kind.Should().Be("bazaar_slots");
        upgrade.Type.Should().Be(RecommendationTypes.Housekeeping);
        upgrade.Title.Should().Be("Upgrade your Bazaar order limit to 21 at Elizabeth");
        upgrade.OnClick.Should().Be("/warp elizabeth");
        upgrade.Steps.Single().Text.Should().Contain("when your account upgrade slot is free");
        upgrade.Value.Should().BeNull();
    }

    [Test]
    public async Task PlayerKnownToHaveOnly14_UsesTheBaseLimitForTheSlotItems()
    {
        var items = await Evaluate(WithObservedLimit(StateWith(3), 14));

        items.Select(i => i.Id).Should().Equal("bazaar_slots:fill", "bazaar_slots:upgrade");
        items[0].Title.Should().Be("About 11 free Bazaar order slots");
        items[0].Summary.Should().Contain("3 of 14").And.NotContain("assumed");
    }

    [TestCase(21)]
    [TestCase(28)]
    public async Task UpgradedLimit_GetsNoFurtherUpgradeAdvice(int limit)
        => (await Evaluate(WithObservedLimit(StateWith(limit), limit))).Should().BeEmpty();

    [Test]
    public async Task PendingUpgrade_UsesTheBaseLimitWithoutUpgradeAdvice()
    {
        var state = WithObservedLimit(StateWith(3), 14);
        state.ExtractedInfo.BazaarOrderLimitPending = 21;

        (await Evaluate(state)).Should().ContainSingle().Subject.Title.Should().Be("About 11 free Bazaar order slots");
    }

    [Test]
    public void MoreThan21OrdersOpen_SuggestsTheSecondTierWithoutClaimingAnExactReading()
    {
        var known = BazaarSlots.KnownLimit(WithObservedLimit(StateWith(22), 21).ExtractedInfo, 22);
        known.Should().BeNull();
        BazaarSlots.LimitFor(22, known).Should().Be(28);
    }

    [Test]
    public async Task MoreThan14OrdersOpen_ContradictsTheObservedBaseLimit_AndDropsTheAdvice()
    {
        var items = await Evaluate(WithObservedLimit(StateWith(16), 14));

        items.Should().NotContain(i => i.Id == "bazaar_slots:upgrade");
        BazaarSlots.LimitFor(16, BazaarSlots.KnownLimit(WithObservedLimit(StateWith(16), 14).ExtractedInfo, 16)).Should().Be(21, "an outdated 14 falls back to the 21 assumption");
    }

    [Test]
    public async Task UpgradeAdvice_FollowsTheKindPreference()
    {
        var prefs = new RecommendationPreferences();
        prefs.Entries.Add(new RecommendationPreference { Kind = "bazaar_slots", ItemId = "", Disabled = true });

        (await Evaluate(WithObservedLimit(StateWith(14), 14), prefs)).Should().BeEmpty();
    }

    [Test]
    public void ExpiredOrdersCount_ButOldLeftoversAndClosedOrdersDoNot()
    {
        var state = StateWith(0);
        state.BazaarOffers = Enumerable.Range(0, 7).Select(i => Order($"ITEM_{i}")).ToList();
        state.BazaarOffers.Add(Order("OLD", age: TimeSpan.FromDays(9)));
        state.BazaarOffers.Add(new Offer { ItemTag = "CLOSED", Created = Now, ClosedAt = Now });
        state.BazaarOffers.Add(new Offer { ItemTag = "EXPIRED", Created = Now - TimeSpan.FromDays(9), IsExpired = true });

        state.BazaarObservedAt = default; // no menu stamp: only the age and expiry rules decide

        BazaarSlots.OpenOrders(state, Now).Select(o => o.ItemTag).Should().NotContain(["OLD", "CLOSED"]).And.Contain("EXPIRED");
        BazaarSlots.OpenOrders(state, Now).Should().HaveCount(8);
    }

    [Test]
    public void MoreOrdersThanTheAssumedLimit_RaisesTheLimit() => BazaarSlots.LimitFor(25).Should().Be(28);

    [Test]
    public async Task HoldingGoodsThatHaveNoSellOffer_AddsSellStepsBeforeTheFlipStep()
    {
        var state = WithCookie(StateWith(2));
        state.ClosedBazaarOffers = [Order("ENCHANTED_DIAMOND", sell: true)];
        WithInventory(state, InventoryItem("ENCHANTED_DIAMOND", 64), InventoryItem("DIAMOND_SWORD", 1));

        var item = (await Evaluate(state)).Single();

        item.Steps.Select(s => s.Text).Should().Equal("Place a sell offer for 64× ENCHANTED_DIAMOND", "Place buy orders or sell offers for the top flips");
        item.Steps[0].OnClick.Should().Be("/bz ENCHANTED_DIAMOND");
        item.OnClick.Should().Be("/bz ENCHANTED_DIAMOND");
    }

    [Test]
    public async Task GoodsWithOpenSellOffer_AreNotSuggested()
    {
        var state = StateWith(2);
        state.BazaarOffers.Add(Order("ENCHANTED_DIAMOND", sell: true));
        WithInventory(state, InventoryItem("ENCHANTED_DIAMOND", 64));

        BazaarSlots.Sellable(state, Now).Should().BeEmpty();
        (await Evaluate(state)).Single().Steps.Should().ContainSingle();
    }

    [Test]
    public async Task HalfUsedWithGoods_EmitsTheSellItem()
    {
        var state = StateWith(11);
        state.ClosedBazaarOffers = [new Offer { ItemTag = "ENCHANTED_DIAMOND", ItemName = "Enchanted Diamond", IsSell = true, ClosedAt = Now }];
        WithInventory(WithCookie(state), InventoryItem("ENCHANTED_DIAMOND", 30), InventoryItem("ENCHANTED_DIAMOND", 34));

        var item = (await Evaluate(state)).Should().ContainSingle().Subject;

        item.Id.Should().Be("bazaar_slots:sell");
        item.Steps.Single().Text.Should().Be("Place a sell offer for 64× Enchanted Diamond");
    }

    [Test]
    public async Task FullSlotsWithGoods_EmitsNothing()
    {
        var state = StateWith(21);
        WithInventory(state, InventoryItem("ITEM_0", 5));

        (await Evaluate(state)).Should().BeEmpty();
    }

    private static StateObject Seller(int orders = 2)
    {
        var state = WithCookie(StateWith(orders));
        state.ClosedBazaarOffers = [Order("ENCHANTED_DIAMOND", sell: true)];
        return WithInventory(state, InventoryItem("ENCHANTED_DIAMOND", 64));
    }

    [Test]
    public void OpenBuyOrderForTheItem_IsNotSoldBack()
    {
        var state = Seller();
        state.BazaarOffers.Add(Order("ENCHANTED_DIAMOND", sell: false));

        BazaarSlots.Sellable(state, Now).Should().BeEmpty();
    }

    [Test]
    public void UnclaimedBuyFills_AreNotSoldBack()
    {
        var state = Seller();
        var filled = Order("ENCHANTED_DIAMOND", sell: false, age: TimeSpan.FromDays(9));
        filled.FilledAmount = 10;
        state.BazaarOffers.Add(filled);

        BazaarSlots.Sellable(state, Now).Should().BeEmpty();
    }

    [Test]
    public void ItemsOnlyEverBought_AreNotOwnGoods()
    {
        var state = Seller();
        state.ClosedBazaarOffers = [Order("ENCHANTED_DIAMOND", sell: false)];

        BazaarSlots.Sellable(state, Now).Should().BeEmpty();
    }

    [Test]
    public void ChatPlacedSellOffer_WithoutTag_IsMatchedByName()
    {
        var state = Seller();
        state.BazaarOffers.Add(new Offer { IsSell = true, ItemName = "§aENCHANTED_DIAMOND", Amount = 64, Created = Now - TimeSpan.FromMinutes(5) });

        BazaarSlots.Sellable(state, Now).Should().BeEmpty();
    }

    [Test]
    public async Task ChatOnlyState_EmitsAScan_NotFreeSlots()
    {
        var state = StateWith(0);
        state.BazaarObservedAt = default;
        state.BazaarUpdatedAt = Now - TimeSpan.FromMinutes(1);

        (await Evaluate(state)).Single().Id.Should().Be("bazaar_slots:scan");
    }

    [Test]
    public void OrderOlderThanAWeek_InTheLatestMenu_StillCounts()
    {
        var state = StateWith(0);
        var old = Order("OLD", age: TimeSpan.FromDays(9));
        old.Created = state.BazaarObservedAt - TimeSpan.FromMilliseconds(3);
        state.BazaarOffers.Add(old);

        BazaarSlots.OpenOrders(state, Now).Should().ContainSingle();
    }

    [Test]
    public void OldOrderWithUnclaimedFills_StillCounts()
    {
        var state = StateWith(0);
        var old = Order("OLD", age: TimeSpan.FromDays(9));
        old.FilledAmount = 5;
        old.ClaimedAmount = 2;
        state.BazaarOffers.Add(old);

        BazaarSlots.OpenOrders(state, Now).Should().ContainSingle();
    }

    [Test]
    public async Task WithoutBoosterCookie_StepsNameTheHubAndHaveNoClick()
    {
        var state = Seller();
        state.ExtractedInfo.BoosterCookieExpires = default;

        var item = (await Evaluate(state)).Single();

        item.Steps[0].Text.Should().Be("Place a sell offer for 64× ENCHANTED_DIAMOND at the Bazaar in the Hub");
        item.Steps[0].OnClick.Should().BeNull();
    }

    [Test]
    public async Task ScanWithoutCookie_HasNoBzClick()
    {
        var item = (await Evaluate(WithoutMenu())).Single();

        item.OnClick.Should().BeNull();
        item.Steps.Single().Text.Should().Contain("in the Hub");
    }

    [Test]
    public async Task ScanWithCookie_ClicksBz()
    {
        (await Evaluate(WithCookie(WithoutMenu()))).Single().OnClick.Should().Be("/bz");
    }

    [Test]
    public async Task DisabledBazaarTracking_EmitsNothing()
    {
        var state = State();
        state.Settings = new StateSettings { DisableBazaarTracking = true };

        (await Evaluate(state)).Should().BeEmpty();
    }

    [Test]
    public async Task StaleInventory_SkipsTheSellSteps()
    {
        var state = Seller();
        state.DataReceivedAt[ReceivedAtGuard.Inventory] = Now - TimeSpan.FromHours(3);

        (await Evaluate(state)).Single().Steps.Should().ContainSingle("only the flip step stays");
    }

    [Test]
    public async Task UnknownInventoryAge_SkipsTheSellSteps()
    {
        var state = Seller();
        state.DataReceivedAt.Clear();

        (await Evaluate(state)).Single().Steps.Should().ContainSingle();
    }

    [Test]
    public async Task OrdersMenuOpenedRecently_MarksTheScanStepDone_AlsoForCoop()
    {
        var state = WithoutMenu();
        state.RecentViews.Enqueue(new ChestView { Name = "Co-op Bazaar Orders", OpenedAt = Now - TimeSpan.FromMinutes(1) });

        (await Evaluate(state)).Single().Steps.Single().Status.Should().Be(GuideStepStatus.Done);
    }

    [Test]
    public async Task UnattributedDelayedIdDoesNotCompleteTheScanOnAnUnknownProfile()
    {
        var state = State();
        var listener = new ProfileSwitchListener();
        await listener.Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, ReceivedAt = Now.AddMinutes(-2), Tab = ["Profile: Kiwi"] } });
        await listener.Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = Now.AddMinutes(-3),
                ChatBatch = ["Profile ID: " + Guid.NewGuid()] } });
        state.RecentViews.Enqueue(new ChestView { Name = "Your Bazaar Orders", OpenedAt = Now.AddMinutes(-1) });
        state.ExtractedInfo.CurrentProfileId.Should().Be(Guid.Empty);
        var step = (await Evaluate(state)).Single().Steps.Single();
        step.Status.Should().Be(GuideStepStatus.Todo);
        step.Text.Should().Contain("Rejoin SkyBlock");
    }

    [Test]
    public async Task NeverReadOrders_EmitsAMissingScan()
    {
        var state = State();

        var item = (await Evaluate(state)).Should().ContainSingle().Subject;

        item.Id.Should().Be("bazaar_slots:scan");
        item.Type.Should().Be(RecommendationTypes.Scan);
        item.DataState.Should().Be(DataStates.Missing);
        item.DataSeenAt.Should().BeNull();
        item.Value.Should().BeNull();
    }

    [Test]
    public async Task OldReading_EmitsAStaleScan_NotAFillItem()
    {
        var item = (await Evaluate(StateWith(1, readingAge: TimeSpan.FromDays(4)))).Should().ContainSingle().Subject;

        item.Id.Should().Be("bazaar_slots:scan");
        item.DataState.Should().Be(DataStates.Stale);
    }

    [Test]
    public async Task ReadingFromBeforeLogin_EmitsAScan()
    {
        var state = StateWith(1);
        state.AuthenticatedSince = Now - TimeSpan.FromMinutes(1);

        (await Evaluate(state)).Single().Id.Should().Be("bazaar_slots:scan");
    }

    [Test]
    public async Task HiddenKind_EmitsNothing()
    {
        var prefs = new RecommendationPreferences();
        prefs.Entries.Add(new RecommendationPreference { Kind = BazaarSlotProvider.Kind, ItemId = "", Disabled = true });

        (await Evaluate(StateWith(0), prefs)).Should().BeEmpty();
    }

    [Test]
    public async Task NoState_EmitsNothing() => (await new BazaarSlotProvider().Evaluate(Context(null), default)).Should().BeEmpty();

    [Test]
    public void Kind_IsInTheTradingGroup() => new BazaarSlotProvider().Kinds.Single().Group.Should().Be("Trading");
}
