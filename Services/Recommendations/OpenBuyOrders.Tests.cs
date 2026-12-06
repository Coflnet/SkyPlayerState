using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class OpenBuyOrdersTests
{
    internal static Offer BuyOrder(long amount, long filled = 0, long? claimed = null, string tag = "MOONDEW", string name = "Moondew",
        bool expired = false, DateTime? created = null) => new()
    {
        IsSell = false, ItemTag = tag, ItemName = name, Amount = amount, FilledAmount = filled, ClaimedAmount = claimed, IsExpired = expired,
        Created = created ?? Now.AddMinutes(-5)
    };

    internal static StateObject WithOrders(params Offer[] orders)
    {
        var state = State();
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);
        state.BazaarOffers = orders.ToList();
        return state;
    }

    internal static GuideStep BuyStep(int? amount, string text = "Buy 64× Moondew (enough for 15 minutes)", string tag = "MOONDEW", string name = "Moondew") => new()
    {
        Text = text, OnClick = $"/bz {name}", Status = GuideStepStatus.Todo,
        Purchase = new StepPurchase { Tag = tag, Name = name, Amount = amount, Market = PurchaseMarkets.Bazaar }
    };

    private static Recommendation Buying(params GuideStep[] steps)
    {
        var item = Item("a", "first");
        item.Steps = [.. steps, new GuideStep { Text = "Start it", Status = GuideStepStatus.Todo }];
        return item;
    }

    private static Recommendation Applied(StateObject state, params GuideStep[] steps) => AppliedAt(state, Now, steps);

    private static Recommendation AppliedAt(StateObject state, DateTime now, params GuideStep[] steps)
    {
        var item = Buying(steps);
        OpenBuyOrders.Apply(item, Context(state, now: now));
        return item;
    }

    private static List<string> Texts(Recommendation item) => item.Steps.Select(s => s.Text).ToList();

    // ── totals ──

    [Test]
    public void Totals_CountUnfilledOfOpenOrders_AndUnclaimedOfAll()
    {
        var state = WithOrders(
            BuyOrder(64, filled: 40, claimed: 10),
            BuyOrder(100, filled: 30, expired: true),
            new Offer { IsSell = true, ItemTag = "MOONDEW", ItemName = "Moondew", Amount = 500, Created = Now },
            BuyOrder(7, tag: "OTHER", name: "Other"));

        BuyOrderTotals.For(state, "MOONDEW", "Moondew", Now).Should().Be(new BuyOrderTotals(24, 64, 60),
            "24 left on the open order; the expired one fills no more but its 30 can still be claimed; sell offers do not count");
    }

    [Test]
    public void Totals_MatchAnOrderWithoutTag_ByNameIgnoringCase()
    {
        var state = WithOrders(BuyOrder(64, tag: null, name: "§aMOONDEW"));

        BuyOrderTotals.For(state, "MOONDEW", "Moondew", Now).Unfilled.Should().Be(64);
        BuyOrderTotals.For(state, "OTHER_TAG", "Other", Now).Any.Should().BeFalse();
    }

    [Test]
    public void Totals_AnOrderOlderThanSevenDays_NoLongerFills_ButItsFilledItemsCanBeClaimed()
    {
        // regression: an order that expired without a chat line (or a cancel whose refund did not match) waited forever
        var state = WithOrders(BuyOrder(64, filled: 10, created: Now.AddDays(-8)));

        BuyOrderTotals.For(state, "MOONDEW", "Moondew", Now).Should().Be(new BuyOrderTotals(0, 0, 10));
    }

    [Test]
    public void IncomingByTag_CountsUnfilledAndUnclaimed_PerTag()
    {
        var state = WithOrders(BuyOrder(64, filled: 40, claimed: 10), BuyOrder(5, tag: null, name: "Untagged"));

        BuyOrderTotals.IncomingByTag(state, Now).Should().BeEquivalentTo(new Dictionary<string, int> { ["MOONDEW"] = 54 });
    }

    // ── fresh steps ──

    [Test]
    public void NoOrders_StepUnchanged()
    {
        var item = Applied(WithOrders(), BuyStep(64));

        item.Steps[0].Text.Should().Be("Buy 64× Moondew (enough for 15 minutes)");
        item.Steps[0].Purchase.OnOrder.Should().BeNull();
        item.DueAt.Should().BeNull();
    }

    [Test]
    public void PartlyOnOrder_BuysTheRest_AndNamesTheOrder()
    {
        var item = Applied(WithOrders(BuyOrder(24)), BuyStep(64));

        var step = item.Steps[0];
        step.Text.Should().Be("Buy 40× Moondew (enough for 15 minutes), 24 on order");
        (step.Purchase.Amount, step.Purchase.OnOrder, step.Status).Should().Be((40, 24, GuideStepStatus.Todo));
        OpenBuyOrders.IsWaiting(item).Should().BeFalse();
        item.DueAt.Should().BeNull();
    }

    [Test]
    public void AllOnOrder_Waits_AndTheItemIsDueLater()
    {
        var item = Applied(WithOrders(BuyOrder(64, filled: 40, claimed: 40)), BuyStep(24, "Buy 24× Moondew"));

        var step = item.Steps[0];
        step.Text.Should().Be("Waiting for your buy order: 24 of 64 Moondew left");
        (step.Purchase.Amount, step.Purchase.OnOrder, step.Status).Should().Be((0, 24, GuideStepStatus.Doing));
        step.OnClick.Should().Be("/bz Moondew", "the rest can still be bought instantly");
        OpenBuyOrders.IsWaiting(item).Should().BeTrue();
        item.DueAt.Should().Be(Now + OpenBuyOrders.WaitingRecheck);
        item.IsDue(Now).Should().BeFalse();
        item.LiveStatus.Should().Be(step.Text, "a pinned item shows that it waits");
    }

    [Test]
    public void BigFlipOrder_OnOrderIsCappedAtWhatTheStepNeeds()
    {
        // regression: a 71,680 coal flip order made OnOrder 71,680 for a 64 coal step, which a display offers to instant-buy
        var item = Applied(WithOrders(BuyOrder(71_680, tag: "COAL", name: "Coal")), BuyStep(64, "Buy 64× Coal", "COAL", "Coal"));

        item.Steps[0].Purchase.OnOrder.Should().Be(64);
        item.Steps[0].Text.Should().Be("Waiting for your buy order: 71680 of 71680 Coal left");
    }

    [Test]
    public void FilledButUnclaimed_CountsAsOwned_AndAddsAClaimStep()
    {
        var item = Applied(WithOrders(BuyOrder(64, filled: 40)), BuyStep(64));

        item.Steps.Select(s => (s.Text, s.Status)).Should().Equal(
            ("Claim 40× Moondew from your Bazaar orders", GuideStepStatus.Todo),
            ("Waiting for your buy order: 24 of 64 Moondew left", GuideStepStatus.Doing),
            ("Start it", GuideStepStatus.Todo));
        item.Steps[1].Purchase.OnOrder.Should().Be(24);
        item.Steps[0].OnClick.Should().Be("/bz");
        item.OnClick.Should().Be("/bz", "the claim comes first");
        OpenBuyOrders.IsWaiting(item).Should().BeFalse("there is something to claim");
        OpenBuyOrders.IsResumable(item).Should().BeTrue();
        item.DueAt.Should().BeNull();
    }

    [Test]
    public void UnclaimedCoveringTheNeed_ReplacesTheBuyStep()
    {
        var item = Applied(WithOrders(BuyOrder(64, filled: 64)), BuyStep(10, "Buy 10× Moondew"));

        Texts(item).Should().Equal("Claim 64× Moondew from your Bazaar orders", "Start it");
    }

    [Test]
    public void ClaimStep_WithoutACookie_NamesTheHub()
    {
        var state = WithOrders(BuyOrder(64, filled: 64));
        state.ExtractedInfo.BoosterCookieExpires = default;

        var item = Applied(state, BuyStep(64));

        (item.Steps[0].Text, item.Steps[0].OnClick).Should().Be(("Claim 64× Moondew from your Bazaar orders at the Bazaar in the Hub", null));
    }

    [Test]
    public void Gear_OfAmountOne_WaitsForItsOrder()
    {
        var item = Applied(WithOrders(BuyOrder(1)), BuyStep(1, "Get Moondew"));

        (item.Steps[0].Purchase.Amount, item.Steps[0].Purchase.OnOrder).Should().Be((0, 1));
        OpenBuyOrders.IsWaiting(item).Should().BeTrue();
    }

    [Test]
    public void UnknownAmount_KeepsTheInstruction_SaysWhatIsOnOrder_AndNeverWaits()
    {
        // regression: a composter fill step became "Waiting for your buy order" and made the whole item wait
        var item = Applied(WithOrders(BuyOrder(64)), BuyStep(null, "Fill it with Moondew"));

        var step = item.Steps[0];
        (step.Text, step.Status, step.Purchase.Amount, step.Purchase.OnOrder).Should().Be(
            ("Fill it with Moondew (64 on order)", GuideStepStatus.Todo, (int?)null, (int?)null));
        OpenBuyOrders.IsWaiting(item).Should().BeFalse();
        item.DueAt.Should().BeNull();
    }

    [Test]
    public void AnotherThingToBuy_KeepsTheItemActionable()
    {
        var item = Applied(WithOrders(BuyOrder(64)), BuyStep(64), BuyStep(3, "Buy 3× Other", "OTHER", "Other"));

        OpenBuyOrders.IsWaiting(item).Should().BeFalse();
        item.DueAt.Should().BeNull();
    }

    [Test]
    public void OrdersAreSharedOut_OverAllStepsOfTheSameItem()
    {
        var item = Applied(WithOrders(BuyOrder(80)), BuyStep(64), BuyStep(32, "Buy 32× Moondew"));

        Texts(item).Should().Equal("Waiting for your buy order: 80 of 80 Moondew left", "Buy 16× Moondew, 16 on order", "Start it");
        item.Steps.Select(s => s.Purchase?.OnOrder).Should().Equal(64, 16, null);
    }

    [Test]
    public void NameOnlyStep_GetsTheTagOfTheSameItem_SoTheOrderCountsOnce()
    {
        // regression: a tag step and a name-only step of the same item both counted the same order
        var item = Applied(WithOrders(BuyOrder(64)), BuyStep(64), BuyStep(64, "Buy 64× Moondew", tag: null, name: "moondew"));

        Texts(item).Should().Equal("Waiting for your buy order: 64 of 64 Moondew left", "Buy 64× Moondew", "Start it");
        item.Steps[1].Purchase.Amount.Should().Be(64);
    }

    [Test]
    public void TheTasksOwnBzStep_DoesNotKeepAWaitingPrepStepFromWaiting()
    {
        // regression: a prep "Buy X" plus the task's own /bz X step meant the task never counted as waiting
        var item = Applied(WithOrders(BuyOrder(64)), BuyStep(64), BuyStep(null, "Buy Moondew and use it"));

        OpenBuyOrders.IsWaiting(item).Should().BeTrue();
        item.Steps[1].Text.Should().Be("Buy Moondew and use it", "the order is used up by the step that knows its need");
    }

    [Test]
    public void DoneAndAuctionSteps_AreLeftAlone()
    {
        var done = BuyStep(64);
        done.Status = GuideStepStatus.Done;
        var auction = BuyStep(1, "Buy the pet");
        auction.Purchase.Market = PurchaseMarkets.AuctionHouse;
        var item = Applied(WithOrders(BuyOrder(64)), done, auction, BuyStep(64));

        Texts(item).Should().Equal("Buy 64× Moondew (enough for 15 minutes)", "Buy the pet",
            "Waiting for your buy order: 64 of 64 Moondew left", "Start it");
    }

    [Test]
    public void WaitingItem_HashesTheSame_OneMinuteLater()
    {
        // regression: the waiting due time moved with every evaluation, so the revision changed every minute
        var state = WithOrders(BuyOrder(64));
        var first = AppliedAt(state, Now, BuyStep(64));
        var later = AppliedAt(state, Now.AddMinutes(1), BuyStep(64));

        later.DueAt.Should().NotBe(first.DueAt);
        Hashes(first).Should().Be(Hashes(later));
    }

    private static (string Content, string Focus) Hashes(Recommendation focus)
    {
        var snapshot = new FocusSnapshot { Focus = focus, Status = FocusStatuses.Ok, Queue = [focus] };
        return (RecommendationFocusService.ContentHash(snapshot), RecommendationFocusService.FocusHash(snapshot));
    }

    // ── recheck ──

    [Test]
    public void Recheck_FilledOrder_BecomesAClaim_AndDueNow_WithoutChangingThePlanItem()
    {
        var state = WithOrders(BuyOrder(64));
        var waiting = Applied(state, BuyStep(64));
        state.BazaarOffers[0].FilledAmount = 64;

        var now = OpenBuyOrders.Recheck(waiting, Context(state));

        now.Should().NotBeSameAs(waiting);
        Texts(now).Should().Equal("Claim 64× Moondew from your Bazaar orders", "Start it");
        now.DueAt.Should().BeNull();
        now.LiveStatus.Should().BeNull();
        OpenBuyOrders.IsResumable(now).Should().BeTrue();
        waiting.Steps[0].Status.Should().Be(GuideStepStatus.Doing, "the cached plan item stays as it was");
        waiting.DueAt.Should().NotBeNull();
    }

    [Test]
    public void Recheck_StillOpen_StaysWaiting_AndExtendsAPassedDueTime()
    {
        var state = WithOrders(BuyOrder(64, filled: 16, claimed: 16));
        var waiting = Applied(state, BuyStep(48, "Buy 48× Moondew"));

        var later = OpenBuyOrders.Recheck(waiting, Context(state, now: Now.AddMinutes(10)));

        later.Steps[0].Text.Should().Be("Waiting for your buy order: 48 of 64 Moondew left");
        later.DueAt.Should().Be(Now.AddMinutes(10) + OpenBuyOrders.WaitingRecheck);
        OpenBuyOrders.Recheck(waiting, Context(state)).DueAt.Should().Be(waiting.DueAt, "a due time still ahead is kept");
    }

    [Test]
    public void Recheck_PartlyFilled_ClaimsWhatFilled_AndIsActionableAgain()
    {
        var state = WithOrders(BuyOrder(64));
        var waiting = Applied(state, BuyStep(64));
        state.BazaarOffers[0].FilledAmount = 40;

        var now = OpenBuyOrders.Recheck(waiting, Context(state));

        Texts(now).Should().Equal("Claim 40× Moondew from your Bazaar orders", "Waiting for your buy order: 24 of 64 Moondew left", "Start it");
        now.Steps[1].Purchase.OnOrder.Should().Be(24);
        now.IsDue(Now).Should().BeTrue();
    }

    [Test]
    public void Recheck_ClaimFromTheBuild_IsReplaced_NotRepeated()
    {
        var state = WithOrders(BuyOrder(64, filled: 40));
        var waiting = Applied(state, BuyStep(64));
        state.BazaarOffers[0].FilledAmount = 64;

        var now = OpenBuyOrders.Recheck(waiting, Context(state));

        Texts(now).Should().Equal("Claim 64× Moondew from your Bazaar orders", "Start it");
    }

    [Test]
    public void Recheck_OrderGone_WithoutItsItems_IsToBuyAgain()
    {
        // regression: a cancelled order turned the step into a done "no longer open" step, as if nothing was missing
        var state = WithOrders(BuyOrder(64, filled: 16, claimed: 16));
        var waiting = Applied(state, BuyStep(48, "Buy 48× Moondew"));
        state.BazaarOffers.Clear();

        var now = OpenBuyOrders.Recheck(waiting, Context(state));

        var step = now.Steps[0];
        (step.Text, step.Status, step.Purchase.Amount, step.OnClick).Should().Be(("Buy 48× Moondew", GuideStepStatus.Todo, (int?)48, "/bz Moondew"));
        now.IsDue(Now).Should().BeTrue();
        OpenBuyOrders.IsWaiting(now).Should().BeFalse();
    }

    [Test]
    public void Recheck_WithoutWaitingSteps_ReturnsTheSameItem()
    {
        var item = Buying(BuyStep(64));

        OpenBuyOrders.Recheck(item, Context(WithOrders())).Should().BeSameAs(item);
    }

    [Test]
    public void Recheck_WorksOnAQueueEntry_ThatKeptOnlyItsOrderSteps()
    {
        var state = WithOrders(BuyOrder(64));
        var waiting = Applied(state, BuyStep(64));
        var slim = Item("a", "first");
        slim.DueAt = Now.AddMinutes(-1);
        slim.Steps = OpenBuyOrders.OrderSteps(waiting.Steps);

        slim.Steps.Should().ContainSingle("the start step is not about orders");
        OpenBuyOrders.Recheck(slim, Context(state)).IsDue(Now).Should().BeFalse("its due time passed but the order is still open");
    }
}
