using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.Bazaar.Client.Model;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class PrepStepsTests
{
    private static readonly HashSet<string> Bazaar = ["MOONDEW", "ABYSMAL_LASSO"];

    private static TaskResult Task(string source = "formula", RequiredItem[] items = null, DropInfo[] costs = null) => new()
    {
        Name = "Test",
        Breakdown = new MethodBreakdown
        {
            Source = source,
            RequiredItems = (items ?? []).ToList(),
            Costs = (costs ?? []).ToList()
        }
    };

    private static RequiredItem Gear(string tag, string name, bool? owned, bool placeable = false, ItemSource from = null)
        => new() { ItemTag = tag, Name = name, Owned = owned, Placeable = placeable, Source = from };

    private static StateObject WithCookie(StateObject state = null)
    {
        state ??= State();
        state.ExtractedInfo.BoosterCookieExpires = Now.AddDays(1);
        return state;
    }

    /// <summary>Steps with a booster cookie by default (clicks work from anywhere); <paramref name="state"/> overrides.</summary>
    private static List<GuideStep> Prep(TaskResult task, StateObject state = null, HashSet<string> bazaar = null, bool doing = false)
        => PrepSteps.For(task, Context(state ?? WithCookie()), bazaar ?? Bazaar, doing);

    [Test]
    public void OwnedGear_AndUnknownGear_ProduceNoStep()
    {
        var task = Task(items: [Gear("A", "Owned Thing", true), Gear("B", "Unknown Thing", null)]);

        Prep(task).Should().BeEmpty();
    }

    [Test]
    public void MissingGear_OnTheBazaar_GetsABazaarClick()
    {
        var steps = Prep(Task(items: [Gear("ABYSMAL_LASSO", "Abysmal Lasso", false)]));

        var step = steps.Single();
        (step.Text, step.OnClick, step.Status).Should().Be(("Get Abysmal Lasso", "/bz Abysmal Lasso", GuideStepStatus.Todo));
    }

    [Test]
    public void MissingGear_NotOnTheBazaar_GetsAnAuctionSearch()
    {
        var steps = Prep(Task(items: [Gear("RETIA_BASICA", "Small Huntrap", false)]));

        steps.Single().OnClick.Should().Be("/ahs Small Huntrap");
    }

    [Test]
    public void MissingGear_WithASource_ShowsTheSourceAndItsClick()
    {
        var source = new ItemSource { Text = "Pesthunter Phillip in the Garden, 50 Pests", Click = "/warp garden" };
        var noClick = new ItemSource { Text = "Craft it from Vinesap" };

        var steps = Prep(Task(items: [Gear("PEST_TRAP", "Pest Trap", false, from: source), Gear("ABYSMAL_LASSO", "Abysmal Lasso", false, from: noClick)]));

        steps.Select(s => (s.Text, s.OnClick)).Should().Equal(
            ("Get Pest Trap: Pesthunter Phillip in the Garden, 50 Pests", "/warp garden"),
            ("Get Abysmal Lasso: Craft it from Vinesap", null));
    }

    [Test]
    public void MissingPlaceableGear_ForANewcomer_IsAskedAboutIfNonePlaced()
    {
        var trap = Gear("PEST_TRAP", "Pest Trap", false, placeable: true);

        Prep(Task("formula", [trap])).Single().Text.Should().Be("Get a Pest Trap (if none is placed yet)");
        Prep(Task("community_estimate", [trap])).Should().ContainSingle();
    }

    [Test]
    public void PlayerWithHistory_OrDoingTheTask_GetsNoPrepSteps()
    {
        var items = new[] { Gear("PEST_TRAP", "Pest Trap", false, placeable: true), Gear("ABYSMAL_LASSO", "Abysmal Lasso", false) };
        var costs = new[] { new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 12 } };

        Prep(Task("player_data", items, costs)).Should().BeEmpty("their tracked periods show gear and consumables");
        Prep(Task("formula", items, costs), doing: true).Should().BeEmpty();
        Prep(Task("formula", items, costs)).Should().HaveCount(3);
        var experienced = Task("community_estimate", items, costs);
        experienced.HasPersonalHistory = true;
        Prep(experienced).Should().BeEmpty();
    }

    [Test]
    public void Consumable_OnTheBazaar_IsABuyStepWithTheRoundedUpCount()
    {
        var cost = new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 44.8 };

        var step = Prep(Task(costs: [cost])).Single();

        (step.Text, step.OnClick, step.Status).Should().Be(("Buy 12× Moondew (enough for 15 minutes)", "/bz Moondew", GuideStepStatus.Todo));
    }

    [Test]
    public void Consumable_BuyStep_CarriesTheStructuredPurchase()
    {
        var cost = new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 44.8 };

        Prep(Task(costs: [cost])).Single().Purchase.Should().BeEquivalentTo(
            new StepPurchase { Tag = "MOONDEW", Name = "Moondew", Amount = 12, Market = PurchaseMarkets.Bazaar });
    }

    [Test]
    public void Consumable_HaveReadyStep_HasNoPurchase()
    {
        var cost = new DropInfo { ItemTag = "KUUDRA_KEY", Name = "Kuudra Key", RatePerHour = 8 };

        Prep(Task(costs: [cost])).Single().Purchase.Should().BeNull();
    }

    [Test]
    public void Consumable_NotOnTheBazaar_IsAHaveReadyStepWithoutAClick()
    {
        var cost = new DropInfo { ItemTag = "KUUDRA_KEY", Name = "Kuudra Key", RatePerHour = 8 };

        var step = Prep(Task(costs: [cost])).Single();

        (step.Text, step.OnClick).Should().Be(("Have 2× Kuudra Key ready", null));
    }

    [Test]
    public void Consumable_IsDone_WhenTheInventoryHoldsAny()
    {
        var cost = new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 48 };
        var some = State();
        some.Inventory = [new Item { Tag = "MOONDEW", Count = 3 }, new Item { Tag = "OTHER", Count = 100 }];

        var step = Prep(Task(costs: [cost]), WithCookie(some)).Single();

        step.Text.Should().Be("Buy 12× Moondew (enough for 15 minutes)");
        step.Status.Should().Be(GuideStepStatus.Done, "the count dropped below 12 but is not 0");
        Prep(Task(costs: [cost]), WithCookie(State())).Single().Status.Should().Be(GuideStepStatus.Todo);
    }

    [Test]
    public void Consumable_IsDone_WhenTheSacksHoldSome()
    {
        // regression: consumables in sacks were not counted, so the player was told to buy what they already had
        var cost = new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 48 };
        var sacks = State();
        sacks.ExtractedInfo.SackCounts = new() { ["MOONDEW"] = 40 };

        Prep(Task(costs: [cost]), WithCookie(sacks)).Single().Status.Should().Be(GuideStepStatus.Done);
    }

    [Test]
    public void FishingSupplies_RecommendOneObservedBaitAndOneObservedSalt_AlongsideIndependentInputs()
    {
        var task = Task("community_estimate", costs:
        [
            new() { ItemTag = "WHALE_BAIT", RatePerHour = 35 },
            new() { ItemTag = "MOONDEW", RatePerHour = 8 },
            new() { ItemTag = "FISH_BAIT", RatePerHour = 65 },
            new() { ItemTag = "SPOOKY_BAIT", RatePerHour = 200, AccountingOnly = true },
            new() { ItemTag = "LUSHLILAC_BONBON", RatePerHour = 0.1 },
            new() { ItemTag = "PRIME_LUSHLILAC_BONBON", RatePerHour = 0.25 },
        ]);

        var steps = Prep(task, bazaar: ["FISH_BAIT", "WHALE_BAIT", "MOONDEW", "PRIME_LUSHLILAC_BONBON"]);

        steps.Select(s => s.Text).Should().Equal(
            "Buy 25× Fish Bait (enough for 15 minutes)",
            "Buy 2× Moondew (enough for 15 minutes)",
            "Have 1× Prime Lushlilac Bonbon ready");
        steps[0].Purchase.Should().BeEquivalentTo(
            new StepPurchase { Tag = "FISH_BAIT", Name = "Fish Bait", Amount = 25, Market = PurchaseMarkets.Bazaar });
    }

    [Test]
    public void FishingSupplies_UseOwnedAlternativesWithoutSuggestingAPurchase()
    {
        var task = Task("community_estimate", costs:
        [
            new() { ItemTag = "WHALE_BAIT", RatePerHour = 100 },
            new() { ItemTag = "FISH_BAIT", RatePerHour = 50 },
            new() { ItemTag = "EXALTED_LUSHLILAC_BONBON", RatePerHour = 0.1 },
        ]);
        var state = WithCookie();
        state.Inventory = [new Item { Tag = "FISH_BAIT", Count = 1 }];
        state.ExtractedInfo.SackCounts = new() { ["LUSHLILAC_BONBON"] = 1 };

        var steps = Prep(task, state, bazaar: ["WHALE_BAIT", "FISH_BAIT"]);

        steps.Select(s => (s.Text, s.Status)).Should().Equal(
            ("Use your Fish Bait", GuideStepStatus.Done),
            ("Use your Lushlilac Bonbon", GuideStepStatus.Done));
        steps.Should().OnlyContain(s => s.Purchase == null && s.OnClick == null);
    }

    [Test]
    public void AFormulaThatRequiresHotspotBaitDoesNotAcceptUnrelatedBait()
    {
        var state = WithCookie();
        state.Inventory = [new Item { Tag = "FISH_BAIT", Count = 30 }];
        var task = Task("formula", costs: [new() { ItemTag = "HOTSPOT_BAIT", RatePerHour = 100 }]);

        var step = Prep(task, state, bazaar: ["HOTSPOT_BAIT"]).Single();

        step.Purchase.Tag.Should().Be("HOTSPOT_BAIT");
        step.Status.Should().Be(GuideStepStatus.Todo);
    }

    [Test]
    public void FishingSupplies_UseAnExistingBuyOrderForAnObservedAlternative()
    {
        var task = Task("community_estimate", costs:
        [
            new() { ItemTag = "WHALE_BAIT", RatePerHour = 35 },
            new() { ItemTag = "FISH_BAIT", RatePerHour = 65 },
        ]);
        var state = OpenBuyOrdersTests.WithOrders(OpenBuyOrdersTests.BuyOrder(25, tag: "WHALE_BAIT", name: "Whale Bait"));
        var item = new Recommendation { Steps = Prep(task, state, bazaar: ["FISH_BAIT", "WHALE_BAIT"]) };

        OpenBuyOrders.Apply(item, Context(state));

        var step = item.Steps.Single();
        (step.Purchase.Tag, step.Purchase.Amount, step.Purchase.OnOrder, step.Status)
            .Should().Be(("WHALE_BAIT", 0, 25, GuideStepStatus.Doing));
    }

    [Test]
    public void ConsumableBelowOneIn15Minutes_IsHaveOne()
    {
        var cost = new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 0.25 };

        Prep(Task(costs: [cost])).Single().Text.Should().Be("Have 1× Moondew ready");
    }

    [Test]
    public void Newcomer_BuysFor15Minutes_NotAnHour([Values(3.0, 4.0, 10.0)] double ratePerHour)
    {
        // regression: a player who never did the task was told to buy an hour of consumables up front
        var step = Prep(Task(costs: [new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = ratePerHour }])).Single();

        var expected = ratePerHour switch
        {
            3.0 => ("Have 1× Moondew ready", (int?)null),
            4.0 => ("Buy 1× Moondew (enough for 15 minutes)", 1),
            _ => ("Buy 3× Moondew (enough for 15 minutes)", 3),
        };
        (step.Text, step.Purchase?.Amount).Should().Be(expected);
    }

    [Test]
    public void WithoutACookie_MarketStepsNameTheHubAndHaveNoClick()
    {
        var cost = new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 48 };
        var items = new[]
        {
            Gear("ABYSMAL_LASSO", "Abysmal Lasso", false), Gear("RETIA_BASICA", "Small Huntrap", false),
            Gear("PEST_TRAP", "Pest Trap", false, from: new ItemSource { Text = "Pesthunter Phillip in the Garden", Click = "/ahs Pest Trap" }),
            Gear("X", "NPC Thing", false, from: new ItemSource { Text = "Talk to the NPC", Click = "/warp hub" })
        };

        var steps = Prep(Task(items: items, costs: [cost]), State());

        steps.Select(s => (s.Text, s.OnClick)).Should().Equal(
            ("Get Abysmal Lasso at the Bazaar in the Hub", null),
            ("Get Small Huntrap at the Auction House in the Hub", null),
            ("Get Pest Trap: Pesthunter Phillip in the Garden (the Auction House is in the Hub)", null),
            ("Get NPC Thing: Talk to the NPC", "/warp hub"),
            ("Buy 12× Moondew (enough for 15 minutes) at the Bazaar in the Hub", null));
    }

    [Test]
    public void Consumable_WithoutARate_OrAPseudoItem_IsSkipped()
    {
        var none = new DropInfo { ItemTag = "MOONDEW", RatePerHour = 0 };
        var pseudo = new DropInfo { ItemTag = PseudoItems.BAZAAR_PURCHASE, RatePerHour = 50 };

        Prep(Task(costs: [none, pseudo])).Should().BeEmpty();
    }

    [Test]
    public void Consumable_WithATagAsName_UsesTheReadableName()
    {
        var cost = new DropInfo { ItemTag = "ENCHANTED_COBBLESTONE", Name = "ENCHANTED_COBBLESTONE", RatePerHour = 2 };

        Prep(Task(costs: [cost])).Single().Text.Should().Be("Have 1× Enchanted Cobblestone ready");
    }

    [Test]
    public void StepsComeInOrder_GearThenConsumables()
    {
        var task = Task(items: [Gear("A", "Rod", false)], costs: [new DropInfo { ItemTag = "OTHER", Name = "Moondew", RatePerHour = 1 }]);

        Prep(task).Select(s => s.Text).Should().Equal("Get Rod", "Have 1× Moondew ready");
    }

    [Test]
    public void NoBreakdown_OrNoBazaarList_DoesNotThrow()
    {
        PrepSteps.For(new TaskResult(), Context(State()), null, false).Should().BeEmpty();
        PrepSteps.For(null, Context(State()), null, false).Should().BeEmpty();
        PrepSteps.BazaarTags(new TaskParams()).Should().BeEmpty();
        PrepSteps.BazaarTags(new TaskParams { BazaarPrices = [new ItemPrice { ProductId = "MOONDEW" }] }).Should().Equal("MOONDEW");
    }

    [Test]
    public void MissingGear_CarriesAPurchaseWithTheRawName_AlsoForPlaceableAndInTheHub([Values] bool cookie)
    {
        var state = cookie ? WithCookie() : State();
        var task = Task(items: [Gear("MOONDEW", "Moondew", false, placeable: true), Gear("SWORD", "Shiny Sword", false)]);

        var steps = Prep(task, state);

        steps.Select(s => s.Purchase).Should().BeEquivalentTo(new[]
        {
            new StepPurchase { Tag = "MOONDEW", Name = "Moondew", Amount = 1, Market = PurchaseMarkets.Bazaar },
            new StepPurchase { Tag = "SWORD", Name = "Shiny Sword", Amount = 1, Market = PurchaseMarkets.AuctionHouse },
        }, o => o.WithStrictOrdering());
        steps[0].Text.Should().Contain("(if none is placed yet)");
    }

    [Test]
    public void Consumable_WithoutACookie_InTheHub_CarriesThePurchase()
    {
        var task = Task(costs: [new DropInfo { ItemTag = "MOONDEW", Name = "Moondew", RatePerHour = 48 }]);

        var step = Prep(task, State()).Single();

        step.OnClick.Should().BeNull();
        step.Purchase.Should().BeEquivalentTo(new StepPurchase { Tag = "MOONDEW", Name = "Moondew", Amount = 12, Market = PurchaseMarkets.Bazaar });
    }

    [Test]
    public void BazaarClick_WithAKnownName_GivesAPurchase_OtherwiseNone()
    {
        var tags = new Dictionary<string, string> { ["Enchanted Gunpowder"] = "ENCHANTED_SULPHUR" };

        ClickPurchases.For("/bz Enchanted Gunpowder", tags).Tag.Should().Be("ENCHANTED_SULPHUR");
        ClickPurchases.For("/bz Unknown", tags).Should().BeNull();
        ClickPurchases.For("/ah x", tags).Should().BeNull();
    }
}
