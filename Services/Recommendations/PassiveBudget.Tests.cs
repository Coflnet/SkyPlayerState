using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class PassiveBudgetTests
{
    private static readonly PassiveSlotProvider Provider = new();
    private const long Purse = 76_800_000;

    /// <summary>A pick whose single ingredient costs <paramref name="craftCost"/> per craft and sells for 15% more (not risky).</summary>
    private static ForgePick Pick(string name, double craftCost, double margin = 0.15, double volume = 500, string ingredient = "GLOSSY_GEMSTONE", int count = 32) => new()
    {
        ItemId = name.ToUpperInvariant().Replace(' ', '_'), ItemName = name, DurationSeconds = 3 * 3600, VolumePerDay = volume,
        CraftCost = craftCost, SellPrice = craftCost * (1 + margin), MedianPrice = craftCost * (1 + margin), SellsOn = "bazaar", ProfitPerHour = 1_000_000,
        Ingredients = [new MaterialNeed { ItemId = ingredient, Name = "Glossy Gemstone", Count = count, Cost = craftCost }]
    };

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
    public async Task Budget_NothingFits_NoForgeStartItem()
    {
        var fill = await Fill(ForgeState(6, Purse), null, Pick("Jade Belt", 48_000_000), Pick("Other", 40_000_000));

        fill.Should().BeNull();
    }

    [Test]
    public async Task Budget_UnknownPurse_DoesNotCap_AndSaysSo()
    {
        var fill = await Fill(ForgeState(6, 0), null, Pick("Jade Belt", 48_000_000));

        fill.Title.Should().Be("Forge 6× Jade Belt");
        fill.Summary.Should().Contain("purse unknown");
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
        fill.Summary.Should().Contain("Risky: margin is only 3.0% (under 10%)");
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
        lines[1].Should().Be("Sells for 5.75M each (bazaar, ~500/day)");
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

    private static async Task<Recommendation> KatStart(KatPick pick, long purse, RecommendationPreferences prefs = null, bool petOwned = false)
    {
        var state = State();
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
    public async Task Kat_OverBudget_IsDropped() => (await KatStart(Kat(purchase: 60_000_000), Purse)).Should().BeNull();

    [Test]
    public async Task Kat_OwnedPet_CostsOnlyMaterials() => (await KatStart(Kat(purchase: 60_000_000, profit: 10_000_000), Purse, petOwned: true)).Should().NotBeNull();

    [Test]
    public async Task Kat_UnknownPurse_NoCap() => (await KatStart(Kat(purchase: 60_000_000, profit: 10_000_000), 0)).Summary.Should().Contain("purse unknown");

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
