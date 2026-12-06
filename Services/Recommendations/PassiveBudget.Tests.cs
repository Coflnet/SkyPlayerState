using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class PassiveBudgetTests
{
    private static readonly PassiveSlotProvider Provider = new();
    private const long Purse = 76_800_000;

    /// <summary>A Bazaar pick whose single ingredient costs <paramref name="craftCost"/> per craft and that makes <paramref name="margin"/> (15%, not risky) after the sell tax.</summary>
    private static ForgePick Pick(string name, double craftCost, double margin = 0.15, double volume = 500, string ingredient = "GLOSSY_GEMSTONE", int count = 32) => new()
    {
        ItemId = name.ToUpperInvariant().Replace(' ', '_'), ItemName = name, DurationSeconds = 3 * 3600, VolumePerDay = volume,
        CraftCost = craftCost, SellPrice = GrossFor(craftCost, margin), MedianPrice = GrossFor(craftCost, margin), SellsOn = "bazaar", ProfitPerHour = 1_000_000, ProfitPerCraft = 3_000_000,
        Ingredients = [new MaterialNeed { ItemId = ingredient, Name = "Glossy Gemstone", Count = count, Cost = craftCost }]
    };

    private static double GrossFor(double craftCost, double margin) => craftCost * (1 + margin) / (1 - PassiveBudget.BazaarSellTax);

    private static StateObject ForgeState(int freeSlots, long purse, params (string Tag, int Count)[] inventory)
    {
        var state = State();
        state.ExtractedInfo.ForgeItems = Enumerable.Range(0, freeSlots).Select(_ => new ForgeItem()).ToList();
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);
        state.ExtractedInfo.Purse = purse;
        state.Inventory = inventory.Select(i => new Item { Tag = i.Tag, Count = i.Count }).ToList();
        return state;
    }

    private static RecommendationPreferences RiskyOn() => new()
    {
        Entries = [new RecommendationPreference { Kind = PassiveSlotProvider.RiskyPicks, Disabled = false }]
    };

    private static async Task<Recommendation> Fill(StateObject state, RecommendationPreferences prefs, params ForgePick[] picks)
    {
        var tasks = new FakeTaskSource();
        tasks.Results["Forge"] = new TaskResult { Name = "Forge", ProfitPerHour = 1, ForgePicks = picks.ToList(), Message = "Forge it" };
        return (await Provider.Evaluate(Context(state, tasks, prefs), default)).SingleOrDefault(i => i.Id == "forge:fill");
    }

    // ── budget ──

    [Test]
    public async Task ForgeFill_CarriesCycleProfitOfAllSlots_AndTheCraftDuration()
    {
        var fill = await Fill(ForgeState(6, Purse), null, Pick("Cheap Thing", 10_000_000));

        var pick = Pick("Cheap Thing", 10_000_000);
        var fee = pick.SellPrice - PassiveBudget.NetSellPrice(pick);
        fill.Value.OneOffProfit.Should().BeApproximately(3 * (3_000_000 - fee), 0.01, "3 slots, 3M per craft each, minus the Bazaar sell tax");
        fill.Value.RunsAloneMinutes.Should().Be(180);
        fill.Value.ActiveMinutesMin.Should().BeGreaterThan(0);
    }

    [Test]
    public async Task ForgeFill_CycleProfit_UsesThePerCraftProfit_NotTheRateOfTheShortenedDuration()
    {
        // quick forge halves DurationSeconds but not the per-craft profit SkyCrafts computed from the full duration
        var quick = Pick("Cheap Thing", 10_000_000);
        quick.DurationSeconds = 90 * 60;
        quick.ProfitPerCraft = 3_000_000;

        var fill = await Fill(ForgeState(6, Purse), null, quick);

        var fee = quick.SellPrice - PassiveBudget.NetSellPrice(quick);
        fill.Value.OneOffProfit.Should().BeApproximately(3 * (3_000_000 - fee), 0.01);
        fill.Value.RunsAloneMinutes.Should().Be(90);
    }

    [Test]
    public async Task ForgeFill_WithoutAPerCraftProfit_ClaimsNoCycleProfit()
    {
        var fallback = Pick("Cheap Thing", 10_000_000);
        fallback.ProfitPerCraft = null; // SkyCrafts' rate was replaced by the daily volume fallback

        var fill = await Fill(ForgeState(6, Purse), null, fallback);

        fill.Value.OneOffProfit.Should().BeNull();
        fill.Value.CoinsPerHour.Should().NotBeNull();
    }

    [Test]
    public async Task ForgeFill_Minutes_CoverStartingAndCollecting()
    {
        var fill = await Fill(ForgeState(6, Purse), null, Pick("Cheap Thing", 10_000_000));

        fill.Value.ActiveMinutesMin.Should().BeGreaterThanOrEqualTo(3, "one visit to start plus one to collect");
        fill.Value.ActiveMinutes.Should().Be((fill.Value.ActiveMinutesMin + fill.Value.ActiveMinutesMax) / 2);
    }

    [Test]
    public void PassiveSlots_RankByTheirRate_NotByTheirDisplayOnlyCycleProfit()
    {
        var forge = new Recommendation
        {
            Kind = "forge", Id = "forge:fill", Type = RecommendationTypes.Slot,
            Value = new ValueEstimate { OneOffProfit = 1_000, CoinsPerHour = 100_000, RateBasis = "wall_hour", ActiveMinutes = 1 }
        };
        var composter = new Recommendation
        {
            Kind = "composter", Id = "composter:fill", Type = RecommendationTypes.Slot,
            Value = new ValueEstimate { CoinsPerHour = 500_000, RateBasis = "wall_hour" }
        };

        var order = RecommendationPlanBuilder.SortChecklist([forge, composter], new Dictionary<string, RecommendationKindInfo>(), Now);

        order.Select(i => i.Id).Should().Equal("composter:fill", "forge:fill");
    }

    [Test]
    public async Task Budget_HalfThePurse_CapsTheSlots_OfAnAffordablePick()
    {
        var fill = await Fill(ForgeState(6, Purse), null, Pick("Cheap Thing", 10_000_000));

        fill.Title.Should().Be("Forge 3× Cheap Thing", "half of 76.8M buys 3 crafts of 10M");
    }

    [Test]
    public async Task Budget_AnUnaffordablePick_IsDropped_AndTheNextAffordableOneUsed()
    {
        var jadeBelt = Pick("Jade Belt", 48_000_000);
        var fill = await Fill(ForgeState(6, Purse), null, jadeBelt, Pick("Cheap Thing", 10_000_000));

        fill.Title.Should().Be("Forge 3× Cheap Thing");
    }

    [Test]
    public async Task Budget_FitsOneCraft_WithAPurseOfTwiceTheCraftCost()
    {
        var fill = await Fill(ForgeState(6, 100_000_000), null, Pick("Jade Belt", 48_000_000));

        fill.Title.Should().Be("Forge 1× Jade Belt");
        fill.Summary.Should().Contain("Plan: 1 slot, you spend 48M of your 100M purse (cap: 50%)");
    }

    [Test]
    public async Task Budget_InventoryCountsAgainstTheCost()
    {
        var fill = await Fill(ForgeState(6, Purse, ("GLOSSY_GEMSTONE", 192)), null, Pick("Jade Belt", 48_000_000));

        fill.Title.Should().Be("Forge 6× Jade Belt", "everything is in the inventory, nothing to buy");
        fill.Summary.Should().Contain("you spend 0 of your 76.8M purse");
    }

    [Test]
    public async Task Budget_MaterialsOnOrder_CountAsStock_SoThePickStays()
    {
        // regression: placing the orders the advisor asked for locked the coins, and the lower purse dropped the pick
        var state = ForgeState(6, 10_000_000);
        state.BazaarOffers = [OpenBuyOrdersTests.BuyOrder(192, filled: 42, claimed: 0, tag: "GLOSSY_GEMSTONE", name: "Glossy Gemstone")];

        var fill = await Fill(state, null, Pick("Jade Belt", 48_000_000));

        fill.Title.Should().Be("Forge 6× Jade Belt", "all 192 gemstones are on order (150 unfilled, 42 unclaimed), nothing is left to buy");
    }

    [Test]
    public async Task Budget_AFlipOrderBiggerThanThePlan_DoesNotMakeThePickFree()
    {
        // regression: a big flip order of an ingredient zeroed the missing cost of the pick
        var state = ForgeState(6, 10_000_000);
        state.BazaarOffers = [OpenBuyOrdersTests.BuyOrder(71_680, tag: "GLOSSY_GEMSTONE", name: "Glossy Gemstone")];

        (await Fill(state, null, Pick("Jade Belt", 48_000_000))).Should().BeNull("half of 10M buys no 48M craft");
    }

    [Test]
    public async Task Budget_NothingFits_NoForgeStartItem()
    {
        var fill = await Fill(ForgeState(6, Purse), null, Pick("Jade Belt", 48_000_000), Pick("Other", 40_000_000));

        fill.Should().BeNull();
    }

    [Test]
    public async Task Budget_UnknownPurse_AssumesTenMillion_AndSaysSo()
    {
        // regression: an unknown purse used to mean no cap, so a 48M craft was suggested in every slot
        (await Fill(ForgeState(6, 0), null, Pick("Jade Belt", 48_000_000))).Should().BeNull("half of the assumed 10M is 5M");

        var fill = await Fill(ForgeState(6, 0), null, Pick("Cheap Thing", 2_000_000));

        fill.Title.Should().Be("Forge 2× Cheap Thing", "5M buys 2 crafts of 2M");
        fill.Summary.Should().Contain("Plan: 2 slots, you spend 4M (purse unknown, assuming 10M; cap: 50%)");
    }

    [Test]
    public void Limit_IsHalfThePurse_OrHalfOfTheAssumedOne()
    {
        var known = State();
        known.ExtractedInfo.Purse = 76_800_000;

        PassiveBudget.Limit(Context(known)).Should().Be(38_400_000);
        PassiveBudget.Limit(Context(State())).Should().Be(5_000_000);
        PassiveBudget.Limit(null).Should().Be(5_000_000);
    }

    [Test]
    public void Assign_SecondPick_GetsTheRemainingBudget()
    {
        var shares = PassiveSlotSteps.Assign([Pick("A", 10_000_000), Pick("B", 10_000_000)], 6, 35_000_000, null);

        shares.Select(s => (s.Pick.ItemName, s.Slots)).Should().Equal(("A", 3));
    }

    // ── risk ──

    private static ForgePick Risky() => Pick("Thin Margin", 10_000_000, margin: 0.03);

    [Test]
    public async Task RiskyPick_IsExcludedByDefault_AndTheNextPickUsed()
    {
        var fill = await Fill(ForgeState(2, Purse), null, Risky(), Pick("Solid", 5_000_000));

        fill.Title.Should().Be("Forge 2× Solid");
    }

    [Test]
    public async Task RiskyPick_OnlyOne_NoForgeStartItemByDefault()
    {
        (await Fill(ForgeState(2, Purse), null, Risky())).Should().BeNull();
    }

    [Test]
    public async Task RiskyPick_IsIncluded_WhenTheKindIsEnabled_AndHoverSaysWhy()
    {
        var fill = await Fill(ForgeState(2, Purse), RiskyOn(), Risky(), Pick("Solid", 5_000_000));

        fill.Title.Should().Be("Forge 2× Thin Margin");
        fill.Summary.Should().Contain("Risky: margin is only 3.0% (under 5%)");
    }

    [Test]
    public async Task RiskyPick_StillBudgetCapped_WhenEnabled()
    {
        var fill = await Fill(ForgeState(6, Purse), RiskyOn(), Pick("Thin Margin", 20_000_000, margin: 0.03));

        fill.Title.Should().Be("Forge 1× Thin Margin");
    }

    [Test]
    public void Risk_ThinMarket_AndPriceFarFromMedian_AreRisky()
    {
        var thin = Pick("A", 1_000_000, volume: 2);
        var spiking = Pick("B", 1_000_000);
        spiking.MedianPrice = spiking.SellPrice / 1.5;

        PickRisk.Reasons(thin).Should().ContainSingle().Which.Should().Contain("~2 sell per day");
        PickRisk.Reasons(spiking).Should().ContainSingle().Which.Should().Contain("above its usual price");
        PickRisk.Reasons(Pick("C", 1_000_000)).Should().BeEmpty();
    }

    [Test]
    public void Risk_MarginUnderFivePercent_IsRisky([Values(0.04, 0.06, 0.09)] double margin)
    {
        // regression: margins from 5% to 10% used to count as risky and hid most forge picks
        PickRisk.Reasons(Pick("A", 1_000_000, margin: margin)).Should().HaveCount(margin < 0.05 ? 1 : 0);
    }

    [Test]
    public void Risk_BazaarMargin_IsAfterTheSellTax()
    {
        // regression: the margin ignored the Bazaar sell tax, so a 6% gross margin (4.7% after the tax) passed
        var pick = Pick("A", 1_000_000);
        pick.SellPrice = pick.MedianPrice = 1_060_000;

        PickRisk.Reasons(pick).Should().Equal("margin is only 4.7% (under 5%)");
    }

    [Test]
    public void Risk_VolumeUnderFivePerDay_IsRisky_ZeroIncluded([Values(0, 4, 5)] double volume)
        => PickRisk.Reasons(Pick("A", 1_000_000, volume: volume)).Should().HaveCount(volume < 5 ? 1 : 0);

    [Test]
    public void Risk_PriceAboveMedian_ButProfitableAtTheUsualPrice_IsNotRisky_AndTheHoverSaysItWasAdjusted()
    {
        // 25% above the median, 18.5% margin at the median after the sell tax: the old 20% band called it risky
        var pick = Pick("Spiky", 1_000_000);
        pick.SellPrice = 1_500_000;
        pick.MedianPrice = 1_200_000;

        PickRisk.Reasons(pick).Should().BeEmpty();
        PickRisk.UsualPriceMargin(pick).Should().BeApproximately(0.185, 1e-9);
        PassiveSummary.Forge([new PassiveSlotSteps.SlotShare(pick, 1)], Context(State()), riskyAllowed: false)
            .Should().Contain("At its usual price (1.2M) the margin is 18.5%");
    }

    [Test]
    public void Risk_PriceAboveMedian_ThinAtTheUsualPrice_IsRisky()
    {
        // 12% above the median, which leaves 1.7% margin after the sell tax: within the old 20% band, now caught
        var pick = Pick("Spiky", 1_000_000);
        pick.SellPrice = 1_153_600;
        pick.MedianPrice = 1_030_000;

        PickRisk.Reasons(pick).Should().ContainSingle().Which.Should().Be("sell price is 12% above its usual price, where the margin is only 1.7%");
    }

    [Test]
    public void Risk_PriceBelowMedian_OnlyTheMarginCounts()
    {
        var pick = Pick("Dipped", 1_000_000);
        pick.SellPrice = 1_200_000;
        pick.MedianPrice = 1_500_000;

        PickRisk.Reasons(pick).Should().BeEmpty("it sells at the lower current price, still 20% margin");
        PickRisk.UsualPriceMargin(pick).Should().BeNull();
        PassiveSummary.Forge([new PassiveSlotSteps.SlotShare(pick, 1)], Context(State()), riskyAllowed: false).Should().NotContain("At its usual price");
    }

    [Test]
    public void Risk_AuctionPick_UsualPriceIsAfterTheFee()
    {
        var pick = Pick("Auctioned", 1_000_000);
        pick.SellsOn = "auction";
        pick.SellPrice = 1_500_000;
        pick.MedianPrice = 1_030_000; // 1.03M less 3.5% is below the craft cost

        PickRisk.UsualPriceMargin(pick).Should().BeNegative();
        PickRisk.Reasons(pick).Should().ContainSingle().Which.Should().Contain("above its usual price");
    }

    [Test]
    public void Risk_WithoutPriceData_IsNotRisky() => PickRisk.Reasons(new ForgePick { ItemId = "X", VolumePerDay = 0 }).Should().BeEmpty();

    [Test]
    public void RiskyKind_IsOffByDefault_InTradingGroup()
    {
        var kind = Provider.Kinds.Single(k => k.Kind == "risky_picks");

        kind.DefaultEnabled.Should().BeFalse();
        kind.DisplayName.Should().Be("Low-margin or volatile picks");
        kind.Group.Should().Be("Trading");
        new RecommendationPreferences().IsKindHidden(kind, Now).Should().BeTrue();
        RiskyOn().IsKindHidden(kind, Now).Should().BeFalse();
    }

    // ── hover ──

    [Test]
    public async Task Summary_HasInputOutputProfitAndSpendLines()
    {
        var fill = await Fill(ForgeState(2, Purse), null, Pick("Solid", 5_000_000));

        var lines = fill.Summary.Split('\n');
        lines.Should().HaveCountLessThanOrEqualTo(8);
        lines[0].Should().Be("Per craft: 32× Glossy Gemstone (5M) = 5M");
        lines[1].Should().Be("Sells for 5.82M each (bazaar, ~500/day)");
        lines[2].Should().Be("Profit 750K per craft (15.0%), ready in 3 h");
        lines.Should().Contain("Plan: 2 slots, you spend 10M of your 76.8M purse (cap: 50%)");
    }

    // ── Kat ──

    private static KatPick Kat(double purchase = 20_000_000, double material = 5_000_000, double profit = 5_000_000) => new()
    {
        ItemTag = "PET_BEE", Rarity = "COMMON", OriginAuction = "01234567-89ab-cdef-0123-456789abcdef", PurchaseCost = purchase,
        MaterialCost = material, UpgradeCost = 0, Profit = profit, Hours = 2,
        Materials = [new MaterialNeed { ItemId = "ENCHANTED_RAW_FISH", Count = 20, Name = "Enchanted Raw Fish" }]
    };

    private static async Task<Recommendation> KatStart(KatPick pick, long purse, RecommendationPreferences prefs = null, bool petOwned = false,
        params Offer[] orders)
    {
        var state = State();
        state.BazaarOffers = orders.ToList();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = false };
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);
        state.ExtractedInfo.Purse = purse;
        state.Inventory = petOwned ? [InventoryItem("PET_BEE", 1)] : [];
        var tasks = new FakeTaskSource();
        tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 1, KatPick = pick, Message = "Upgrade" };
        return (await Provider.Evaluate(Context(state, tasks, prefs), default)).SingleOrDefault(i => i.Id == "kat:start");
    }

    [Test]
    public async Task Kat_WithinHalfThePurse_ShowsDetails()
    {
        var start = await KatStart(Kat(), Purse);

        start.Summary.Split('\n').Take(5).Should().Equal(
            "Pet: 20M on the auction house",
            "Materials 5M + Kat fee 0",
            "Upgraded pet is worth ~30M",
            "Profit 5M (20.0%), ready in 2 h",
            "Plan: you spend 25M of your 76.8M purse (cap: 50%)");
    }

    [Test]
    public async Task Kat_Start_CarriesCycleProfit_ActiveMinutes_AndTimeItRunsAlone()
    {
        var start = await KatStart(Kat(), Purse);

        start.Value.OneOffProfit.Should().Be(5_000_000);
        start.Value.RateBasis.Should().Be("wall_hour");
        start.Value.CoinsPerHour.Should().Be(1);
        start.Value.ActiveMinutesMin.Should().BeLessThanOrEqualTo(start.Value.ActiveMinutesMax.Value);
        start.Value.ActiveMinutes.Should().BeGreaterThan(0);
        start.Value.RunsAloneMinutes.Should().Be(120);
        RecommendationPlanBuilder.ProfitPerActiveMinute(start, null).Should().BeNull("a passive slot's cycle profit is for display, its rank is its rate");
    }

    [Test]
    public async Task Kat_OverBudget_IsDropped() => (await KatStart(Kat(purchase: 60_000_000), Purse)).Should().BeNull();

    [Test]
    public async Task Kat_OwnedPet_CostsOnlyMaterials() => (await KatStart(Kat(purchase: 60_000_000, profit: 10_000_000), Purse, petOwned: true)).Should().NotBeNull();

    [Test]
    public async Task Kat_UnknownPurse_AssumesTenMillion()
    {
        (await KatStart(Kat(purchase: 60_000_000, profit: 10_000_000), 0)).Should().BeNull("half of the assumed 10M is 5M");

        var cheap = await KatStart(Kat(purchase: 2_000_000, material: 1_000_000, profit: 1_000_000), 0);

        cheap.Summary.Should().Contain("Plan: you spend 3M (purse unknown, assuming 10M; cap: 50%)");
    }

    [Test]
    public async Task Kat_MaterialsOnOrder_StillFit_AfterTheOrderLockedTheCoins()
    {
        // regression: placing the material order the advisor asked for lowered the purse and dropped the Kat start
        var pick = Kat(purchase: 2_000_000, material: 5_000_000, profit: 2_000_000);

        (await KatStart(pick, 8_000_000)).Should().BeNull("7M is over half of 8M");
        (await KatStart(pick, 8_000_000, orders: OpenBuyOrdersTests.BuyOrder(20, tag: "ENCHANTED_RAW_FISH", name: "Enchanted Raw Fish")))
            .Should().NotBeNull("the ordered fish are paid for already");
    }

    [Test]
    public async Task Kat_LowMargin_NeedsTheRiskyKind()
    {
        var thin = Kat(profit: 500_000);

        (await KatStart(thin, Purse)).Should().BeNull();
        (await KatStart(thin, Purse, RiskyOn())).Summary.Should().Contain("Risky: margin is only");
    }

    [Test]
    public async Task Kat_WithoutItemTag_HasNoPetPurchase()
    {
        var pick = Kat();
        pick.ItemTag = null;

        var start = await KatStart(pick, Purse);

        start.Steps.Where(s => s.Purchase != null).Select(s => s.Purchase.Tag).Should().Equal("ENCHANTED_RAW_FISH");
    }

    [Test]
    public async Task MaterialNames_FromTheItemNamesApi_AreUsedForStepAndPurchase()
    {
        var pick = Pick("Thing", 1_000_000, ingredient: "ENCHANTED_SULPHUR");
        pick.Ingredients[0].Name = "Enchanted Gunpowder";

        var fill = await Fill(ForgeState(1, Purse), null, pick);

        var buy = fill.Steps.Single(s => s.Purchase != null);
        buy.Purchase.Name.Should().Be("Enchanted Gunpowder");
        buy.OnClick.Should().Be("/bz Enchanted Gunpowder");
    }
}
