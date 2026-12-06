using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Bazaar.Client.Model;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>A plan that is applied again later (focus scope, partial plan, push) must still fit the CURRENT purse and risky_picks.</summary>
public class PassivePlanGateTests
{
    private static readonly PassiveSlotProvider Provider = new();
    private const long Rich = 400_000_000, Poor = 70_000_000;

    private static StateObject State(long purse, int freeForgeSlots = 2)
    {
        var state = RecommendationFixtures.State();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = false };
        state.ExtractedInfo.ForgeItems = Enumerable.Range(0, freeForgeSlots).Select(_ => new ForgeItem()).ToList();
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);
        state.ExtractedInfo.Purse = purse;
        return state;
    }

    private static KatPick Kat(double purchase = 150_000_000, double profit = 60_000_000) => new()
    {
        ItemTag = "PET_BEE", Rarity = "COMMON", OriginAuction = "01234567-89ab-cdef-0123-456789abcdef", PurchaseCost = purchase,
        MaterialCost = 0, UpgradeCost = 0, Profit = profit, Hours = 2
    };

    private static ForgePick ForgePick(double craftCost = 100_000_000, double margin = 0.15) => new()
    {
        ItemId = "GEMSTONE_CHAMBER", ItemName = "Gemstone Chamber", DurationSeconds = 3600, VolumePerDay = 500, CraftCost = craftCost,
        SellPrice = craftCost * (1 + margin), MedianPrice = craftCost * (1 + margin), SellsOn = "bazaar", ProfitPerHour = 1_000_000,
        Ingredients = [new MaterialNeed { ItemId = "GLOSSY_GEMSTONE", Name = "Glossy Gemstone", Count = 10, Cost = craftCost }]
    };

    private static async Task<Recommendation> Planned(string id, StateObject state, RecommendationPreferences prefs = null)
    {
        var tasks = new FakeTaskSource();
        tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 1, KatPick = Kat(), Message = "kat" };
        tasks.Results["Forge"] = new TaskResult { Name = "Forge", ProfitPerHour = 1, ForgePicks = [ForgePick()], Message = "forge" };
        var items = await Provider.Evaluate(Context(state, tasks, prefs), default);
        return items.Single(i => i.Id == id);
    }

    /// <summary>The focus scope's item: what the provider returns without task parameters, no plan, no value.</summary>
    private static async Task<Recommendation> Skeleton(string id, StateObject state, RecommendationPreferences prefs = null)
    {
        var items = await Provider.Evaluate(Context(state, null, prefs).WithoutTasks(), default);
        return items.Single(i => i.Id == id);
    }

    private static void ShouldCarryNothingOfThePlan(Recommendation item)
    {
        item.Plan.Should().BeNull();
        item.Value.Should().BeNull();
        item.Summary.Should().BeNull();
        item.OnClick.Should().BeNull();
    }

    [Test]
    public async Task Borrow_KatPlanOf150M_AtALowerPurse_IsRefused()
    {
        var planned = await Planned("kat:start", State(Rich));
        planned.Plan.Should().NotBeNull("150M fits half of 400M");
        var item = await Skeleton("kat:start", State(Poor));

        var kept = TaskValues.Borrow(item, planned, Context(State(Poor)).WithoutTasks());

        kept.Should().BeFalse("150M is more than half of 70M");
        ShouldCarryNothingOfThePlan(item);
    }

    [Test]
    public async Task Borrow_ForgePlan_AtALowerPurse_IsRefused_AndKeepsNoOldSummaryOrClick()
    {
        var planned = await Planned("forge:fill", State(Rich));
        planned.Summary.Should().Contain("Plan:");
        var item = await Skeleton("forge:fill", State(10_000_000));

        var kept = TaskValues.Borrow(item, planned, Context(State(10_000_000)).WithoutTasks());

        kept.Should().BeFalse();
        ShouldCarryNothingOfThePlan(item);
    }

    [Test]
    public async Task Borrow_PlanThatStillFits_IsKept()
    {
        var planned = await Planned("kat:start", State(Rich));
        var item = await Skeleton("kat:start", State(Rich));

        TaskValues.Borrow(item, planned, Context(State(Rich)).WithoutTasks()).Should().BeTrue();
        item.Plan.Should().NotBeNull();
        item.Value.CoinsPerHour.Should().Be(1);
    }

    [Test]
    public async Task Borrow_RiskyPickPlan_AfterRiskyPicksWasTurnedOffAgain_IsRefused()
    {
        var on = new RecommendationPreferences { Entries = [new RecommendationPreference { Kind = PassiveSlotProvider.RiskyPicks, Disabled = false }] };
        var tasks = new FakeTaskSource();
        tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 1, KatPick = Kat(profit: 1_000_000), Message = "kat" };
        var planned = (await Provider.Evaluate(Context(State(Rich), tasks, on), default)).Single(i => i.Id == "kat:start");
        planned.Plan.Should().NotBeNull("the thin margin is allowed while risky_picks is on");
        var item = await Skeleton("kat:start", State(Rich));

        var kept = TaskValues.Borrow(item, planned, Context(State(Rich)).WithoutTasks());

        kept.Should().BeFalse("risky_picks is off again");
        ShouldCarryNothingOfThePlan(item);
    }

    [Test]
    public async Task BorrowAll_RemovesTheItemsWhosePlanNoLongerFits()
    {
        var planned = await Planned("kat:start", State(Rich));
        var item = await Skeleton("kat:start", State(Poor));
        var items = new List<Recommendation> { item };

        TaskValues.BorrowAll(items, new Dictionary<string, Recommendation> { [planned.Id] = planned }, Context(State(Poor)).WithoutTasks());

        items.Should().BeEmpty();
    }
}

/// <summary>Ingredient costs, the Kat pet and materials, and the value basis of the hover.</summary>
public class PassiveCostTests
{
    private static ForgePick Pick(params MaterialNeed[] ingredients) => new()
    {
        ItemId = "X", ItemName = "X", DurationSeconds = 3600, VolumePerDay = 1000, CraftCost = 10_000_000, SellPrice = 12_000_000,
        MedianPrice = 12_000_000, SellsOn = "bazaar", Ingredients = ingredients.ToList()
    };

    [TestCase("craft")]
    [TestCase("npc")]
    [TestCase(null)]
    public void Assign_CountsEveryCoinCostIngredient_NotOnlyBazaarOnes(string type)
    {
        var pick = Pick(new MaterialNeed { ItemId = "INPUT", Count = 2, Cost = 10_000_000, Type = type });

        PassiveSlotSteps.Assign([pick], 4, budget: 25_000_000).Single().Slots.Should().Be(2, "5M each: 25M buys two crafts of 10M? no, 10M a craft");
    }

    [Test]
    public void Assign_BitsIngredients_AreNotCoins()
    {
        var pick = Pick(new MaterialNeed { ItemId = "BIT_ITEM", Count = 2, Cost = 50_000_000, Type = "bits" });

        PassiveSlotSteps.Assign([pick], 4, budget: 1_000_000).Single().Slots.Should().Be(4);
    }

    [Test]
    public void Assign_UnpricedIngredient_FallsBackToTheCraftCost_SoItDoesNotPassTheCapSilently()
    {
        var pick = Pick(new MaterialNeed { ItemId = "INPUT", Count = 2, Cost = 0, Type = "craft" });

        PassiveSlotSteps.Assign([pick], 4, budget: 25_000_000).Single().Slots.Should().Be(2, "10M a craft by the craft cost");
    }

    [Test]
    public void Assign_UnpricedIngredient_WithoutCraftCost_IsUnaffordable()
    {
        var pick = Pick(new MaterialNeed { ItemId = "INPUT", Count = 2, Cost = 0, Type = "npc" });
        pick.CraftCost = 0;

        PassiveSlotSteps.Assign([pick], 4, budget: 25_000_000).Should().BeEmpty();
    }

    [Test]
    public void Assign_InventoryCoversACraftedIngredient()
    {
        var pick = Pick(new MaterialNeed { ItemId = "INPUT", Count = 2, Cost = 10_000_000, Type = "craft" });

        PassiveSlotSteps.Assign([pick], 4, budget: 1_000_000, have: new Dictionary<string, int> { ["INPUT"] = 8 }).Single().Slots.Should().Be(4);
    }

    private static KatPick KatWithMaterials() => new()
    {
        ItemTag = "PET_BEE", Rarity = "COMMON", PurchaseCost = 1_000_000, UpgradeCost = 0, MaterialCost = 10_010_000, Profit = 5_000_000, Hours = 1,
        Materials =
        [
            new MaterialNeed { ItemId = "EXPENSIVE", Count = 1, Cost = 10_000_000 },
            new MaterialNeed { ItemId = "CHEAP", Count = 10, Cost = 10_000 },
        ]
    };

    private static async Task<Recommendation> KatStart(KatPick pick, long purse, params Item[] inventory)
    {
        var state = RecommendationFixtures.State();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = false };
        state.ExtractedInfo.Purse = purse;
        state.Inventory = inventory.ToList();
        var tasks = new FakeTaskSource();
        tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 1, KatPick = pick, Message = "kat" };
        return (await new PassiveSlotProvider().Evaluate(Context(state, tasks), default)).SingleOrDefault(i => i.Id == "kat:start");
    }

    [Test]
    public async Task Kat_MaterialsArePricedIndividually_NotByTheItemCountShare()
    {
        // 10 of 11 items are missing, but the missing cheap ones cost 10k: the expensive one is in the inventory
        var start = await KatStart(KatWithMaterials(), 8_000_000, InventoryItem("EXPENSIVE", 1));

        start.Should().NotBeNull("the expensive material is owned, only 10k of materials + 1M pet are left");
        start.Summary.Should().Contain("Plan: you spend 1.01M");
    }

    [Test]
    public async Task Kat_ExpensiveMaterialMissing_CountsItsOwnPrice()
    {
        var start = await KatStart(KatWithMaterials(), 8_000_000, InventoryItem("CHEAP", 10));

        start.Should().BeNull("the 10M material is missing and half of 8M is 4M");
    }

    [Test]
    public async Task Kat_PetOfAnotherRarityInTheInventory_DoesNotCountAsOwned()
    {
        var pick = KatWithMaterials();
        pick.PurchaseCost = 50_000_000;
        pick.Materials = [];
        pick.MaterialCost = 0;
        pick.Profit = 20_000_000;

        (await KatStart(pick, 60_000_000, InventoryItem("PET_BEE", 1, "UNCOMMON"))).Should().BeNull("a wrong rarity is not the pet to upgrade");
        (await KatStart(pick, 60_000_000, InventoryItem("PET_BEE", 1, "COMMON"))).Should().NotBeNull();
    }

    [Test]
    public async Task Kat_PetWithUnknownRarity_DoesNotCountAsOwned()
    {
        var pick = KatWithMaterials();
        pick.PurchaseCost = 50_000_000;
        pick.Materials = [];
        pick.MaterialCost = 0;
        pick.Profit = 20_000_000;

        (await KatStart(pick, 60_000_000, new Item { Tag = "PET_BEE", Count = 1 })).Should().BeNull();
    }

    [Test]
    public void KatToPick_PricesEachMaterial_AndUsesTheTaskValueBasisForProfit()
    {
        var result = Newtonsoft.Json.JsonConvert.DeserializeObject<Coflnet.Sky.Crafts.Client.Model.KatUpgradeResult>(
            "{\"coreData\":{\"itemTag\":\"PET_BEE\",\"material\":\"A\",\"amount\":2,\"material2\":\"B\",\"amount2\":4},\"purchaseCost\":1,\"materialCost\":100,\"profit\":1000}");
        var parameters = new TaskParams
        {
            BazaarPrices = [new ItemPrice { ProductId = "A", BuyPrice = 30 }, new ItemPrice { ProductId = "B", BuyPrice = 10 }],
            CleanPrices = new Dictionary<string, long>(), Names = new Dictionary<string, string>()
        };

        var pick = KatTask.ToPick(result, 2, parameters, profit: 900);

        pick.Materials.Select(m => m.Cost).Should().Equal(60, 40);
        pick.Profit.Should().Be(900);
    }
}

public class PickRiskBasisTests
{
    private static ForgePick Pick(double sell = 11_500_000, double volume = 500, string sellsOn = "bazaar") => new()
    {
        ItemId = "X", ItemName = "X", CraftCost = 10_000_000, SellPrice = sell, MedianPrice = sell, VolumePerDay = volume, SellsOn = sellsOn, DurationSeconds = 3600
    };

    [Test]
    public void VolumeZero_IsRisky_AsTheDocsSay() => PickRisk.Reasons(Pick(volume: 0)).Should().ContainSingle(r => r.Contains("sell per day"));

    [Test]
    public void AuctionFee_IsSubtractedFromTheMargin()
    {
        PickRisk.Reasons(Pick(sellsOn: "bazaar")).Should().BeEmpty("15% margin");
        PickRisk.Reasons(Pick(sell: 10_800_000, sellsOn: "auction")).Should().ContainSingle(r => r.StartsWith("margin"), "8% is 3.9% after the fee");
    }

    [Test]
    public void HoverProfit_IsNetOfTheAuctionFee()
    {
        var pick = Pick(sell: 12_000_000, sellsOn: "auction");
        var summary = PassiveSummary.Forge([new PassiveSlotSteps.SlotShare(pick, 1)], null, false);

        summary.Should().Contain("Profit 1.58M per craft", "12M * 0.965 - 10M");
    }
}

public class PassiveHoverTests
{
    [Test]
    public void HoverWithTheSacksHint_NeverExceedsTheLineCap()
    {
        var shares = Enumerable.Range(0, 7).Select(i => new PassiveSlotSteps.SlotShare(new ForgePick
        {
            ItemId = "I" + i, ItemName = "Item " + i, CraftCost = 1_000_000, SellPrice = 1_200_000, VolumePerDay = 100, DurationSeconds = 3600, SellsOn = "bazaar",
            Ingredients = [new MaterialNeed { ItemId = "ING" + i, Count = 1, Cost = 1_000_000 }]
        }, 1)).ToList();

        var summary = PassiveSummary.Forge(shares, null, false, reservedLines: 1);

        summary.Split('\n').Length.Should().BeLessThanOrEqualTo(PassiveSummary.MaxLines - 1);
    }

    [Test]
    public async Task ForgeFill_WithManyPicksAndMissingMaterials_HasAtMostEightLines()
    {
        var state = RecommendationFixtures.State();
        state.ExtractedInfo.ForgeItems = Enumerable.Range(0, 7).Select(_ => new ForgeItem()).ToList();
        state.ExtractedInfo.Purse = 1_000_000_000;
        var picks = Enumerable.Range(0, 7).Select(i => new ForgePick
        {
            ItemId = "I" + i, ItemName = "Item " + i, CraftCost = 1_000_000, SellPrice = 1_200_000, VolumePerDay = 1, DurationSeconds = 86400, SellsOn = "bazaar",
            ProfitPerHour = 100 - i, Ingredients = [new MaterialNeed { ItemId = "ING" + i, Count = 1, Cost = 1_000_000 }]
        }).ToList();
        var tasks = new FakeTaskSource();
        tasks.Results["Forge"] = new TaskResult { Name = "Forge", ProfitPerHour = 1, ForgePicks = picks, Message = "forge" };

        var riskyOn = new RecommendationPreferences { Entries = [new RecommendationPreference { Kind = PassiveSlotProvider.RiskyPicks, Disabled = false }] };

        var fill = (await new PassiveSlotProvider().Evaluate(Context(state, tasks, riskyOn), default)).Single(i => i.Id == "forge:fill");

        fill.Title.Should().Contain("Item 6", "every slot got its own pick");
        fill.Summary.Should().Contain("/gfs");
        fill.Summary.Split('\n').Length.Should().BeLessThanOrEqualTo(PassiveSummary.MaxLines);
    }

    [Test]
    public async Task AlignValue_UsesTheRateOfTheChosenPick_EvenWhenItIsTheBestOne()
    {
        var state = RecommendationFixtures.State();
        state.ExtractedInfo.ForgeItems = [new ForgeItem()];
        var best = new ForgePick
        {
            ItemId = "A", ItemName = "A", CraftCost = 1_000_000, SellPrice = 1_200_000, VolumePerDay = 100, DurationSeconds = 3600, SellsOn = "bazaar",
            ProfitPerHour = 250_000
        };
        var tasks = new FakeTaskSource();
        // the task's own rate (rounded, older) differs from the pick's exact rate
        tasks.Results["Forge"] = new TaskResult { Name = "Forge", ProfitPerHour = 999, ForgePicks = [best], Message = "forge" };

        var fill = (await new PassiveSlotProvider().Evaluate(Context(state, tasks), default)).Single(i => i.Id == "forge:fill");

        fill.Value.CoinsPerHour.Should().Be(250_000);
    }
}

public class FocusContentHashTests
{
    [Test]
    public void ContentAndFocusHash_ChangeWhenOnlyTheSummaryChanges()
    {
        FocusSnapshot Snapshot(string summary) => new()
        {
            Focus = new Recommendation { Kind = "forge", Id = "forge:fill", Type = RecommendationTypes.Slot, Title = "Forge", Summary = summary },
            Queue = []
        };

        RecommendationFocusService.ContentHash(Snapshot("Plan: you spend 10M")).Should().NotBe(RecommendationFocusService.ContentHash(Snapshot("Plan: you spend 20M")));
        RecommendationFocusService.FocusHash(Snapshot("Plan: you spend 10M")).Should().NotBe(RecommendationFocusService.FocusHash(Snapshot("Plan: you spend 20M")));
    }
}

public class ClickPurchasesTests
{
    [Test]
    public void TagsByName_PrefersTheBazaarProduct_OfSeveralTagsWithOneDisplayName()
    {
        var parameters = new TaskParams
        {
            Names = new Dictionary<string, string> { ["ENCHANTED_PUMPKIN_ITEM"] = "Pumpkin", ["PUMPKIN"] = "Pumpkin", ["OTHER"] = "Other" },
            BazaarPrices = [new ItemPrice { ProductId = "PUMPKIN" }]
        };

        ClickPurchases.TagsByName(parameters)["pumpkin"].Should().Be("PUMPKIN");
    }

    [Test]
    public void TagsByName_IsBuiltOncePerRefresh()
    {
        var parameters = new TaskParams { Names = new Dictionary<string, string> { ["A"] = "Alpha" }, BazaarPrices = [] };

        ClickPurchases.TagsByName(parameters).Should().BeSameAs(ClickPurchases.TagsByName(parameters));
        ClickPurchases.TagsByName(new TaskParams { Names = new Dictionary<string, string> { ["A"] = "Alpha" }, BazaarPrices = [] })
            .Should().NotBeSameAs(ClickPurchases.TagsByName(parameters), "a new names dictionary is a new refresh");
    }

    [Test]
    public void TagsByName_WithoutNames_IsEmpty() => ClickPurchases.TagsByName(null).Should().BeEmpty();

    [Test]
    public void Purchase_OfABazaarClick_HasNoKnownAmount()
        => ClickPurchases.For("/bz Pumpkin", new Dictionary<string, string> { ["Pumpkin"] = "PUMPKIN" }).Amount.Should().BeNull();
}
