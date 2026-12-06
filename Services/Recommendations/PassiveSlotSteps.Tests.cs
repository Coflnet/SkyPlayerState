using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class PassiveSlotStepsTests
{
    private const string Auction = "0123456789abcdef0123456789abcdef";
    private static readonly PassiveSlotProvider Provider = new();

    /// <summary>Every ingredient costs 1 coin each: an unpriced one never fits the purse cap (an unknown purse counts as 10M).</summary>
    private static ForgePick Pick(string name, double volumePerDay = 1_000_000, params (string Id, int Count)[] ingredients) => new()
    {
        ItemId = name.ToUpperInvariant().Replace(' ', '_'), ItemName = name, DurationSeconds = 3600, VolumePerDay = volumePerDay,
        Ingredients = ingredients.Select(i => new MaterialNeed { ItemId = i.Id, Count = i.Count, Cost = i.Count }).ToList()
    };

    private static StateObject ForgeState(int freeSlots, bool cookie = false, params (string Tag, int Count)[] inventory)
    {
        var state = State();
        state.ExtractedInfo.ForgeItems = Enumerable.Range(0, freeSlots).Select(_ => new ForgeItem()).ToList();
        state.ExtractedInfo.BoosterCookieExpires = cookie ? Now.AddDays(1) : default;
        state.Inventory = inventory.Select(i => InventoryItem(i.Tag, i.Count)).ToList();
        return state;
    }

    private static async Task<Recommendation> Fill(StateObject state, params ForgePick[] picks)
    {
        var tasks = new FakeTaskSource();
        tasks.Results["Forge"] = new TaskResult { Name = "Forge", ProfitPerHour = 1, ForgePicks = picks.ToList(), Message = "Forge it" };
        return (await Provider.Evaluate(Context(state, tasks), default)).Single(i => i.Id == "forge:fill");
    }

    [Test]
    public void InventoryCounts_AddsTheSackLedgerToTheInventory()
    {
        var state = ForgeState(1, inventory: ("MOONDEW", 4));
        state.ExtractedInfo.SackCounts = new() { ["MOONDEW"] = 8, ["COMPOST"] = 3 };

        var counts = PassiveSlotSteps.InventoryCounts(state);

        counts["MOONDEW"].Should().Be(12);
        counts["COMPOST"].Should().Be(3);
    }

    [Test]
    public void InventoryCounts_IgnoresTheSackLedgerOfAnotherProfile()
    {
        // regression: after a profile switch the old profile's sacks counted until the next [Sacks] message
        var state = ForgeState(1, inventory: ("MOONDEW", 4));
        state.ExtractedInfo.SackCounts = new() { ["MOONDEW"] = 8 };
        state.ExtractedInfo.SackProfileId = System.Guid.NewGuid();
        state.ExtractedInfo.CurrentProfileId = System.Guid.NewGuid();

        PassiveSlotSteps.InventoryCounts(state)["MOONDEW"].Should().Be(4);
    }

    [Test]
    public async Task ForgeFill_CountsSackContentsAsOwned()
    {
        var state = ForgeState(2);
        state.ExtractedInfo.SackCounts = new() { ["ENCHANTED_MITHRIL"] = 1000 };

        var fill = await Fill(state, Pick("Refined Mithril", ingredients: ("ENCHANTED_MITHRIL", 100)));

        fill.Steps.Where(s => s.Text.StartsWith("Buy")).Should().OnlyContain(s => s.Status == GuideStepStatus.Done);
    }

    [Test]
    public async Task ForgeFill_NamesTheItem_AndStartsItInEveryFreeSlot()
    {
        var fill = await Fill(ForgeState(6, inventory: ("ENCHANTED_MITHRIL", 600)), Pick("Refined Mithril", ingredients: ("ENCHANTED_MITHRIL", 100)));

        fill.Title.Should().Be("Forge 6× Refined Mithril");
        fill.Steps.Last().Text.Should().Be("Start Refined Mithril in 6 slot(s)");
        fill.Steps.Last().Total.Should().Be(6);
    }

    [Test]
    public void Assign_CapsAnItemByItsMarket_AndFillsTheRestWithTheNextBest()
    {
        // 48 per day over a 1 hour craft = 2 units
        var shares = PassiveSlotSteps.Assign([Pick("A", 48), Pick("B")], 6);

        shares.Select(s => (s.Pick.ItemName, s.Slots)).Should().Equal(("A", 2), ("B", 4));
    }

    [Test]
    public void Assign_AlwaysAllowsOneUnit_EvenForAnAlmostDeadMarket()
        => PassiveSlotSteps.Assign([Pick("A", 0.1)], 3).Select(s => s.Slots).Should().Equal(1);

    [Test]
    public async Task ForgeFill_TwoItems_TitleAndOneStartStepPerItem()
    {
        var fill = await Fill(ForgeState(6), Pick("A", 96), Pick("B"));

        fill.Title.Should().Be("Forge 4× A, 2× B");
        fill.Steps.Where(s => s.Text.StartsWith("Start ")).Select(s => s.Text).Should().Equal("Start A in 4 slot(s)", "Start B in 2 slot(s)");
    }

    [Test]
    public async Task ForgeFill_MissingMaterials_NoCookie_GoesViaTheHubBazaar()
    {
        var fill = await Fill(ForgeState(2, inventory: ("ENCHANTED_MITHRIL", 50)), Pick("Refined Mithril", ingredients: ("ENCHANTED_MITHRIL", 100)));

        fill.Steps.Select(s => s.Text).Should().Equal("Warp to the Hub", "Buy 150× Enchanted Mithril at the Bazaar in the Hub", "Warp to the Forge", "Open the Forge",
            "Start Refined Mithril in 2 slot(s)");
        fill.Steps[1].OnClick.Should().BeNull("/bz does not work without a cookie outside the Hub");
        fill.Steps[1].Status.Should().Be(GuideStepStatus.Todo);
        fill.Summary.Should().Contain("/gfs ENCHANTED_MITHRIL 150");
        fill.OnClick.Should().Be("/warp hub");
    }

    [Test]
    public async Task ForgeFill_MissingMaterials_WithCookie_BuysFromTheForge()
    {
        var fill = await Fill(ForgeState(2, cookie: true), Pick("Refined Mithril", ingredients: ("ENCHANTED_MITHRIL", 100)));

        fill.Steps.Select(s => s.Text).Should().Equal("Warp to the Forge", "Buy 200× Enchanted Mithril", "Open the Forge",
            "Start Refined Mithril in 2 slot(s)");
        fill.Steps[1].OnClick.Should().Be("/bz Enchanted Mithril");
    }

    [Test]
    public async Task ForgeFill_MaterialsAllOnOrder_WaitsForTheOrder_AndIsDueLater()
    {
        var state = ForgeState(2, cookie: true);
        state.BazaarOffers = [OpenBuyOrdersTests.BuyOrder(200, tag: "ENCHANTED_MITHRIL", name: "Enchanted Mithril")];

        var fill = await Fill(state, Pick("Refined Mithril", ingredients: ("ENCHANTED_MITHRIL", 100)));

        fill.Steps[1].Text.Should().Be("Waiting for your buy order: 200 of 200 Enchanted Mithril still to fill");
        (fill.Steps[1].Purchase.Amount, fill.Steps[1].Purchase.OnOrder).Should().Be((0, 200));
        fill.IsDue(Now).Should().BeFalse("nothing can be started before the order fills");
        fill.LiveStatus.Should().Be(fill.Steps[1].Text);
    }

    [Test]
    public async Task ForgeFill_MaterialBuyStep_CarriesTheBazaarPurchase()
    {
        var fill = await Fill(ForgeState(2, cookie: true), Pick("Refined Mithril", ingredients: ("ENCHANTED_MITHRIL", 100)));

        fill.Steps[1].Purchase.Should().BeEquivalentTo(
            new StepPurchase { Tag = "ENCHANTED_MITHRIL", Name = "Enchanted Mithril", Amount = 200, Market = PurchaseMarkets.Bazaar });
        fill.Steps.Where(s => s.Purchase != null).Should().ContainSingle();
    }

    [Test]
    public async Task Kat_PetAndMaterialSteps_CarryPurchases([Values] bool cookie)
    {
        var start = await KatStart(cookie, KatPickOf(("ENCHANTED_RAW_FISH", 20)), ("ENCHANTED_RAW_FISH", 5));

        var purchases = start.Steps.Where(s => s.Purchase != null).Select(s => s.Purchase).ToList();
        purchases.Should().BeEquivalentTo(new[]
        {
            new StepPurchase { Tag = "PET_BEE", Name = "Bee", Amount = 1, Market = PurchaseMarkets.AuctionHouse },
            new StepPurchase { Tag = "ENCHANTED_RAW_FISH", Name = "Enchanted Raw Fish", Amount = 15, Market = PurchaseMarkets.Bazaar },
        }, o => o.WithStrictOrdering());
    }

    [Test]
    public async Task ForgeFill_NothingMissing_HasNoHubDetour_AndTheBuyStepIsDone()
    {
        var fill = await Fill(ForgeState(2, false, ("ENCHANTED_MITHRIL", 150), ("ENCHANTED_MITHRIL", 50)),
            Pick("Refined Mithril", ingredients: ("ENCHANTED_MITHRIL", 100)));

        fill.Steps.Select(s => s.Text).Should().Equal("Warp to the Forge", "Buy 200× Enchanted Mithril at the Bazaar in the Hub", "Open the Forge", "Start Refined Mithril in 2 slot(s)");
        fill.Steps[1].Status.Should().Be(GuideStepStatus.Done);
        fill.Summary.Should().NotContain("/gfs");
    }

    [Test]
    public async Task ForgeFill_WithoutPicks_KeepsTheGenericStep()
    {
        var fill = await Fill(ForgeState(2));

        fill.Title.Should().Be("Start 2 free forge slot(s)");
        fill.Steps.Last().Text.Should().Be("Start a craft in every free slot");
    }

    // ── focus scope: no tasks, the plan item carries the picks ──

    [Test]
    public async Task FocusScope_RebuildsTheStepsFromThePlanItem_WithTheCurrentInventory()
    {
        var planned = await Fill(ForgeState(2), Pick("Refined Mithril", ingredients: ("ENCHANTED_MITHRIL", 100)));
        var state = ForgeState(2, inventory: ("ENCHANTED_MITHRIL", 200));
        var focus = (await Provider.Evaluate(Context(state, tasks: null), default)).Single(i => i.Id == "forge:fill");

        TaskValues.Borrow(focus, planned, Context(state, tasks: null));

        focus.Title.Should().Be("Forge 2× Refined Mithril");
        focus.Steps.Select(s => s.Text).Should().Equal("Warp to the Forge", "Buy 200× Enchanted Mithril at the Bazaar in the Hub", "Open the Forge", "Start Refined Mithril in 2 slot(s)");
        focus.Steps[1].Status.Should().Be(GuideStepStatus.Done, "the inventory is read from the current state, not the plan");
    }

    // ── Kat ──

    private static KatPick KatPickOf(params (string Id, int Count)[] materials) => new()
    {
        ItemTag = "PET_BEE", Rarity = "COMMON", OriginAuction = "01234567-89ab-cdef-0123-456789abcdef",
        Materials = materials.Select(m => new MaterialNeed { ItemId = m.Id, Count = m.Count }).ToList()
    };

    private static async Task<Recommendation> KatStart(bool cookie, KatPick pick, params (string Tag, int Count)[] inventory)
    {
        var state = State();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = false };
        state.ExtractedInfo.BoosterCookieExpires = cookie ? Now.AddDays(1) : default;
        state.Inventory = inventory.Select(i => InventoryItem(i.Tag, i.Count)).ToList();
        var tasks = new FakeTaskSource();
        tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 1, KatPick = pick, BuyCommand = "ignored", Message = "Upgrade" };
        return (await Provider.Evaluate(Context(state, tasks), default)).Single(i => i.Id == "kat:start");
    }

    [Test]
    public async Task Kat_NoCookie_WarpsFirst_AndBuysPetThenMaterials()
    {
        var start = await KatStart(false, KatPickOf(("ENCHANTED_RAW_FISH", 20)), ("ENCHANTED_RAW_FISH", 5));

        start.Steps.Select(s => (s.Text, s.OnClick)).Should().Equal(
            ("Warp to the Hub", "/warp hub"),
            ("Buy the Bee (common) at the Auction House in the Hub", $"/cofl op buy PET_BEE COMMON {Auction}"),
            ("Buy 15× Enchanted Raw Fish at the Bazaar in the Hub", null),
            ("Give it to Kat at Pet Care", null));
    }

    [Test]
    public async Task Kat_WithCookie_BuysBeforeWarping()
    {
        var start = await KatStart(true, KatPickOf(("ENCHANTED_RAW_FISH", 20)));

        start.Steps.Select(s => s.Text).Should().Equal("Buy the pet for the upgrade", "Buy 20× Enchanted Raw Fish", "Warp to the Hub", "Give it to Kat at Pet Care");
        start.OnClick.Should().StartWith("/cofl op buy PET_BEE COMMON");
    }

    [Test]
    public async Task Kat_WithoutMaterials_HasNoMaterialStep()
    {
        var start = await KatStart(false, KatPickOf());

        start.Steps.Select(s => s.Text).Should().Equal("Warp to the Hub", "Buy the Bee (common) at the Auction House in the Hub", "Give it to Kat at Pet Care");
    }

    [Test]
    public async Task Forge_CoinsAndNonBazaarIngredients_NeverBecomeBuySteps_NorTheHubDetour()
    {
        // regression: "Buy 5000000× Skyblock Coin" could never be finished and bounced the player between Hub and Forge
        var pick = Pick("Gemstone Chamber", ingredients: ("SKYBLOCK_COIN", 5_000_000));
        pick.Ingredients.Add(new MaterialNeed { ItemId = "REFINED_MITHRIL", Count = 3, Type = "craft", Cost = 3 });
        pick.Ingredients.Add(new MaterialNeed { ItemId = "BITS_ITEM", Count = 3, Type = "bits" });
        var state = ForgeState(1);
        state.ExtractedInfo.Purse = 1_000_000_000;

        var fill = await Fill(state, pick);

        fill.Steps.Select(s => s.Text).Should().Equal("Warp to the Forge", "Open the Forge", "Start Gemstone Chamber in 1 slot(s)");
    }

    [Test]
    public async Task Kat_CoinMaterial_IsNotABuyStep()
    {
        var start = await KatStart(true, KatPickOf(("SKYBLOCK_COIN", 1_000_000)));

        start.Steps.Select(s => s.Text).Should().NotContain(t => t.Contains("Coin"));
    }

    [Test]
    public async Task ForgeFill_NoCookie_AtTheForge_DoesNotLeaveForTheHub()
    {
        var state = ForgeState(1);
        state.ExtractedInfo.CurrentLocation = "The Forge";
        state.ExtractedInfo.CurrentLocationSeenAt = Now.AddSeconds(-5);

        var fill = await Fill(state, Pick("Refined Mithril", ingredients: ("ENCHANTED_MITHRIL", 100)));

        fill.Steps.Select(s => s.Text).Should().Equal("Warp to the Forge", "Buy 100× Enchanted Mithril at the Bazaar in the Hub",
            "Open the Forge", "Start Refined Mithril in 1 slot(s)");
        fill.Steps[0].Status.Should().Be(GuideStepStatus.Done);
    }

    [Test]
    public async Task Kat_WithCookie_PetInInventory_BuyIsDone_AndTheNextClickIsTheHub()
    {
        // regression: the always-todo buy step kept the click on /cofl op buy after the purchase
        var start = await KatStart(true, KatPickOf(), ("PET_BEE", 1));

        start.Steps[0].Status.Should().Be(GuideStepStatus.Done);
        start.OnClick.Should().Be("/warp hub");
    }

    [Test]
    public async Task Kat_NoCookie_AtTheHub_WithMaterialsToBuy_HasNoClickInsteadOfAWarpAway()
    {
        var state = State();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = false };
        state.ExtractedInfo.CurrentLocation = "Village";
        state.ExtractedInfo.CurrentLocationSeenAt = Now.AddSeconds(-5);
        state.Inventory = [InventoryItem("PET_BEE", 1)];
        var tasks = new FakeTaskSource();
        tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 1, KatPick = KatPickOf(("ENCHANTED_RAW_FISH", 2)), OnClick = "/viewauction x" };

        var start = (await Provider.Evaluate(Context(state, tasks), default)).Single(i => i.Id == "kat:start");

        start.OnClick.Should().BeNull();
    }

    [Test]
    public async Task Plan_SurvivesTheStoredSnapshot_AndRebuildsTheStepsFromIt()
    {
        // the push runs on the pod that owns the live state and only has the stored snapshot, so the plan must be serialized
        var planned = await Fill(ForgeState(2), Pick("Refined Mithril", ingredients: ("ENCHANTED_MITHRIL", 100)));
        var restored = System.Text.Json.JsonSerializer.Deserialize<Recommendation>(System.Text.Json.JsonSerializer.Serialize(planned));
        var state = ForgeState(2, true, ("ENCHANTED_MITHRIL", 200));
        var focus = (await Provider.Evaluate(Context(state, tasks: null), default)).Single(i => i.Id == "forge:fill");

        TaskValues.Borrow(focus, restored, Context(state, tasks: null));

        focus.Title.Should().Be("Forge 2× Refined Mithril");
        focus.Steps[1].Status.Should().Be(GuideStepStatus.Done);
    }

    [TestCase("PET_BEE", "COMMON", "01234567-89AB-CDEF-0123-456789ABCDEF", "/cofl op buy PET_BEE COMMON 0123456789abcdef0123456789abcdef")]
    [TestCase("PET_BEE", "COMMON", "0123456789abcdef0123456789abcdef", "/cofl op buy PET_BEE COMMON 0123456789abcdef0123456789abcdef")]
    [TestCase("PET_BEE", "COMMON", "not-a-uuid; /op", "/cofl op buy PET_BEE COMMON")]
    [TestCase("PET_BEE", "COMMON", "", "/cofl op buy PET_BEE COMMON")]
    [TestCase("PET_BEE", "COMMON", null, "/cofl op buy PET_BEE COMMON")]
    [TestCase("PET BEE", "COMMON", "0123456789abcdef0123456789abcdef", null)]
    public void BuyPetCommand_AddsOnlyAValidAuctionUuid(string tag, string rarity, string auction, string expected)
        => KatTask.BuyPetCommand(tag, rarity, auction).Should().Be(expected);
}
