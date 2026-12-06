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
    internal static Offer BuyOrder(long amount, long filled = 0, long? claimed = null, string tag = "MOONDEW", string name = "Moondew", bool expired = false) => new()
    {
        IsSell = false, ItemTag = tag, ItemName = name, Amount = amount, FilledAmount = filled, ClaimedAmount = claimed, IsExpired = expired
    };

    internal static StateObject WithOrders(params Offer[] orders)
    {
        var state = State();
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);
        state.BazaarOffers = orders.ToList();
        return state;
    }

    internal static GuideStep BuyStep(int? amount, string text = "Buy 64× Moondew (enough for 15 minutes)") => new()
    {
        Text = text, OnClick = "/bz Moondew", Status = GuideStepStatus.Todo,
        Purchase = new StepPurchase { Tag = "MOONDEW", Name = "Moondew", Amount = amount, Market = PurchaseMarkets.Bazaar }
    };

    private static Recommendation Buying(params GuideStep[] steps)
    {
        var item = Item("a", "first");
        item.Steps = [.. steps, new GuideStep { Text = "Start it", Status = GuideStepStatus.Todo }];
        return item;
    }

    private static Recommendation Applied(StateObject state, params GuideStep[] steps)
    {
        var item = Buying(steps);
        OpenBuyOrders.Apply(item, Context(state));
        return item;
    }

    // ── totals ──

    [Test]
    public void Totals_CountUnfilledOfOpenOrders_AndUnclaimedOfAll()
    {
        var state = WithOrders(
            BuyOrder(64, filled: 40, claimed: 10),
            BuyOrder(100, filled: 30, expired: true),
            new Offer { IsSell = true, ItemTag = "MOONDEW", ItemName = "Moondew", Amount = 500 },
            BuyOrder(7, tag: "OTHER", name: "Other"));

        OpenBuyOrders.For(state, "MOONDEW", "Moondew").Should().Be(new OpenBuyOrders.Totals(24, 64, 60),
            "24 left on the open order; the expired one fills no more but its 30 can still be claimed; sell offers do not count");
    }

    [Test]
    public void Totals_MatchAnOrderWithoutTag_ByNameIgnoringCase()
    {
        var state = WithOrders(BuyOrder(64, tag: null, name: "§aMOONDEW"));

        OpenBuyOrders.For(state, "MOONDEW", "Moondew").Unfilled.Should().Be(64);
        OpenBuyOrders.For(state, "OTHER_TAG", "Other").Any.Should().BeFalse();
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
    public void FilledButUnclaimed_CountsAsOwned_AndAddsAClaimStep()
    {
        var item = Applied(WithOrders(BuyOrder(64, filled: 40)), BuyStep(64));

        item.Steps.Select(s => (s.Text, s.Status)).Should().Equal(
            ("Claim 40× Moondew from your Bazaar orders", GuideStepStatus.Todo),
            ("Waiting for your buy order: 24 of 64 Moondew left", GuideStepStatus.Doing),
            ("Start it", GuideStepStatus.Todo));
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

        item.Steps.Select(s => s.Text).Should().Equal("Claim 64× Moondew from your Bazaar orders", "Start it");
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
    public void UnknownAmount_IsCoveredByAnyOrder()
    {
        var item = Applied(WithOrders(BuyOrder(1)), BuyStep(null, "Get Moondew"));

        (item.Steps[0].Purchase.Amount, item.Steps[0].Purchase.OnOrder).Should().Be((0, 1));
        OpenBuyOrders.IsWaiting(item).Should().BeTrue();
    }

    [Test]
    public void AnotherThingToBuy_KeepsTheItemActionable()
    {
        var other = new GuideStep
        {
            Text = "Buy 3× Other", Status = GuideStepStatus.Todo,
            Purchase = new StepPurchase { Tag = "OTHER", Name = "Other", Amount = 3, Market = PurchaseMarkets.Bazaar }
        };

        var item = Applied(WithOrders(BuyOrder(64)), BuyStep(64), other);

        OpenBuyOrders.IsWaiting(item).Should().BeFalse();
        item.DueAt.Should().BeNull();
    }

    [Test]
    public void DoneAuctionAndRepeatedSteps_AreLeftAlone()
    {
        var done = BuyStep(64);
        done.Status = GuideStepStatus.Done;
        var auction = BuyStep(1, "Buy the pet");
        auction.Purchase.Market = PurchaseMarkets.AuctionHouse;
        var item = Applied(WithOrders(BuyOrder(64)), done, auction, BuyStep(64), BuyStep(64, "Buy 64× Moondew again"));

        item.Steps.Select(s => s.Text).Should().Equal("Buy 64× Moondew (enough for 15 minutes)", "Buy the pet",
            "Waiting for your buy order: 64 of 64 Moondew left", "Buy 64× Moondew again", "Start it");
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
        now.Steps[0].Text.Should().Be("Claim 64× Moondew from your Bazaar orders");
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

        now.Steps.Select(s => s.Text).Should().StartWith(
            "Claim 40× Moondew from your Bazaar orders", "Waiting for your buy order: 24 of 64 Moondew left");
        now.IsDue(Now).Should().BeTrue();
    }

    [Test]
    public void Recheck_OrderGone_StepDone_ItemDue()
    {
        var state = WithOrders(BuyOrder(64));
        var waiting = Applied(state, BuyStep(64));
        state.BazaarOffers.Clear();

        var now = OpenBuyOrders.Recheck(waiting, Context(state));

        now.Steps[0].Status.Should().Be(GuideStepStatus.Done);
        now.IsDue(Now).Should().BeTrue();
    }

    [Test]
    public void Recheck_WithoutWaitingSteps_ReturnsTheSameItem()
    {
        var item = Buying(BuyStep(64));

        OpenBuyOrders.Recheck(item, Context(WithOrders())).Should().BeSameAs(item);
    }
}
