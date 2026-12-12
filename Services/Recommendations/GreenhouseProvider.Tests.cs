#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class GreenhouseProviderTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly GreenhouseCatalog Catalog = GreenhouseCatalog.Embedded;
    private static readonly double Net = 1 - PassiveBudget.BazaarSellTax;

    [SetUp]
    [TearDown]
    public void ResetCopper() => CopperValue.Reset();

    private static GreenhouseReading Reading(string[] known = null, double? cycleSeconds = null) => new()
    {
        SeenAt = Now.AddHours(-1), KnownMutations = known?.ToList() ?? new(), MutationsSeenAt = known == null ? default : Now.AddHours(-1),
        CycleSeconds = cycleSeconds, CycleSeenAt = cycleSeconds == null ? default : Now.AddHours(-1)
    };

    /// <summary>Dustgrain: sells for 300, instant-buy 450; Choconut 600 and 700. Crops are valued by their NPC price (wheat 2.5, cocoa 1).</summary>
    private static (Dictionary<string, long> Sell, Dictionary<string, long> Buy) Market(params (string Tag, long Sell, long Buy)[] more)
    {
        var sell = new Dictionary<string, long> { ["DUSTGRAIN"] = 300, ["CHOCONUT"] = 600 };
        var buy = new Dictionary<string, long> { ["DUSTGRAIN"] = 450, ["CHOCONUT"] = 700 };
        foreach (var (tag, s, b) in more)
        {
            sell[tag] = s;
            buy[tag] = b;
        }
        return (sell, buy);
    }

    private static RecommendationContext Context(GreenhouseReading reading, (Dictionary<string, long> Sell, Dictionary<string, long> Buy)? market = null,
        DateTime? now = null, Action<StateObject> adjust = null)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        if (reading != null)
            state.ExtractedInfo.Greenhouse[Profile] = reading;
        adjust?.Invoke(state);
        var (sell, buy) = market ?? Market();
        return new RecommendationContext(Player, state, now ?? Now, new RecommendationPreferences(), sell, null, buy);
    }

    private static async Task<IReadOnlyList<Recommendation>> Evaluate(GreenhouseReading reading, (Dictionary<string, long>, Dictionary<string, long>)? market = null,
        DateTime? now = null, Action<StateObject> adjust = null)
        => await new GreenhouseProvider().Evaluate(Context(reading, market, now, adjust), default);

    private static GreenhouseMutation Mutation(string tag) => Catalog.ByTag(tag);

    [Test]
    public async Task NoGreenhouseSignal_GivesNothing_NotEvenAScan()
    {
        (await Evaluate(null)).Should().BeEmpty();
    }

    [Test]
    public async Task SignalFromBeforeTheFirstLogin_GivesNothing()
    {
        var items = await Evaluate(Reading(), adjust: s => s.AuthenticatedSince = Now.AddMinutes(-10));

        items.Should().BeEmpty("an anonymous session may have written the reading");
    }

    [Test]
    public async Task BestMutation_WinsByCoinsPerPlantSlotAndHour()
    {
        var items = await Evaluate(Reading(["DUSTGRAIN", "CHOCONUT"]));

        // sell offer value = instant-buy price after tax, plus the drops at NPC prices; both spawn at 30% and are instant
        var dustgrain = (450 * Net + 100 * 2.5) / (1 / 0.30 * 4);
        var choconut = (700 * Net + 200 * 1) / (1 / 0.30 * 4);
        items.Select(i => i.Id).Should().Equal("greenhouse:grow:CHOCONUT", "greenhouse:grow:DUSTGRAIN");
        items[0].Value.CoinsPerHour.Should().BeApproximately(choconut, choconut * 0.05, "rounded to two significant digits");
        items[1].Value.CoinsPerHour.Should().BeApproximately(dustgrain, dustgrain * 0.05);
        items.Should().OnlyContain(i => i.Type == RecommendationTypes.Investment && i.Value.Basis == "formula" && i.Value.Confidence == "low");
    }

    [Test]
    public async Task OnlyTheTopThree_AreAdvised()
    {
        var market = Market(("ASHWREATH", 1500, 1700), ("GLOOMGOURD", 800, 900), ("SCOURROOT", 500, 600));
        var reading = Reading(["DUSTGRAIN", "CHOCONUT"]);
        var items = await Evaluate(reading, market);
        items.Should().HaveCount(3);

        var ctx = Context(reading, market);
        ctx.Preferences.Entries.Add(new() { Kind = GreenhouseProvider.Kind, ItemId = items[0].Id, Disabled = true });
        (await new GreenhouseProvider().Evaluate(ctx, default)).Should().HaveCount(4, "the hidden crop leaves room for a third visible suggestion");
    }

    [Test]
    public void SubOneRawCropPrices_StillValueTheCrop()
    {
        var sunflower = new GreenhouseCrop { Id = "X", EnchantedTag = "ENCHANTED_X" }; // no NPC price
        var wheat = Catalog.Crop("WHEAT");

        // 80 coins for 160 pieces: half a coin each, which a whole-coin price list could not hold
        GreenhouseProvider.CropValue(sunflower, new Dictionary<string, long> { [sunflower.EnchantedTag] = 80 }).Should().Be(0.5);
        GreenhouseProvider.CropValue(wheat, new Dictionary<string, long> { [wheat.EnchantedTag] = 160 }).Should().Be(2.5, "the NPC price is higher than 1 per piece");
        GreenhouseProvider.CropValue(wheat, new Dictionary<string, long> { [wheat.EnchantedTag] = 1600 }).Should().Be(10, "the enchanted item pays more than the NPC");
        GreenhouseProvider.CropValue(sunflower, new Dictionary<string, long>()).Should().BeNull("no NPC price and no enchanted price");
    }

    [Test]
    public void ThinMarket_UsesTheInstantSellPrice()
    {
        var dustgrain = Mutation("DUSTGRAIN");
        var thin = Context(Reading(), (new() { ["DUSTGRAIN"] = 40 }, new() { ["DUSTGRAIN"] = 400 }));
        var normal = Context(Reading(), (new() { ["DUSTGRAIN"] = 40 }, new() { ["DUSTGRAIN"] = 100 }));
        var noBuy = Context(Reading(), (new() { ["DUSTGRAIN"] = 40 }, new()));
        var noSell = Context(Reading(), (new(), new() { ["DUSTGRAIN"] = 100 }));

        GreenhouseProvider.ItemValue(dustgrain, thin).Should().Be(new GreenhouseProvider.Valued(40, "at insta-sell"));
        GreenhouseProvider.ItemValue(dustgrain, normal).Should().Be(new GreenhouseProvider.Valued(100 * Net, "if sold via sell offer"));
        GreenhouseProvider.ItemValue(dustgrain, noBuy).Should().Be(new GreenhouseProvider.Valued(40, "at insta-sell"));
        GreenhouseProvider.ItemValue(dustgrain, noSell).Should().BeNull();
    }

    [Test]
    public async Task Text_SaysHowTheMutationIsSold()
    {
        var item = (await Evaluate(Reading(["CHOCONUT"]))).First();

        item.Summary.Should().Contain("the mutation if sold via sell offer").And.Contain("per plant slot");
    }

    [Test]
    public void Copper_CountsWhenItBeatsSelling_AndOnlyWhenDerived()
    {
        var dustgrain = Mutation("DUSTGRAIN");
        var ctx = Context(Reading());

        CopperValue.Set(new CopperValueInfo { CoinsPerCopper = 5000, IsFallback = false, DerivedAt = Now });
        // 5 copper x (5000 - 2000 fee) = 15000 beats the 444 of a sale
        GreenhouseProvider.ItemValue(dustgrain, ctx).Should().Be(new GreenhouseProvider.Valued(15000, "analyzed for copper"));

        CopperValue.Set(new CopperValueInfo { CoinsPerCopper = 1500, IsFallback = false, DerivedAt = Now });
        GreenhouseProvider.ItemValue(dustgrain, ctx).How.Should().Be("if sold via sell offer", "below the fee copper loses coins");

        CopperValue.Set(new CopperValueInfo { CoinsPerCopper = 9000, IsFallback = true, DerivedAt = Now });
        GreenhouseProvider.ItemValue(dustgrain, ctx).How.Should().Be("if sold via sell offer", "the fallback is no derived value");
    }

    [Test]
    public void Copper_GivesAnUnpricedMutationItsValue()
    {
        CopperValue.Set(new CopperValueInfo { CoinsPerCopper = 5000, IsFallback = false, DerivedAt = Now });

        GreenhouseProvider.ItemValue(Mutation("DUSTGRAIN"), Context(Reading(), (new(), new()))).Coins.Should().Be(15000);
    }

    [Test]
    public async Task ParentsOfTheMutation_AreItsCost_AndOnlyKnownOnesQualify()
    {
        var market = Market(("DUSKBLOOM", 900, 1000), ("LONELILY", 400, 500), ("NOCTILUME", 8000, 9000));
        var unknown = await Evaluate(Reading(["DUSKBLOOM"]), market);
        var known = await Evaluate(Reading(["DUSKBLOOM", "LONELILY"]), market);

        unknown.Should().NotContain(i => i.Id.EndsWith("NOCTILUME"), "Lonelily was not discovered");
        var noctilume = known.Single(i => i.Id == "greenhouse:grow:NOCTILUME");
        // 6 Duskbloom at 1000 + 6 Lonelily at 500, instant-buy
        noctilume.Value.UpfrontCost.Should().Be(9000);
        noctilume.Value.PaybackHours.Should().BeApproximately(9000 / noctilume.Value.CoinsPerHour.Value, 0.01);
        noctilume.Summary.Should().Contain("parents cost about 9k");
    }

    [Test]
    public async Task ParentWithoutAnInstantBuyPrice_LeavesTheMutationOut()
    {
        var market = Market(("DUSKBLOOM", 900, 1000), ("NOCTILUME", 8000, 9000));

        var items = await Evaluate(Reading(["DUSKBLOOM", "LONELILY"]), market);

        items.Should().NotContain(i => i.Id.EndsWith("NOCTILUME"));
    }

    [Test]
    public void BigMutation_SharesItsRateAcrossTheSlotsItCovers()
    {
        var noctilume = Mutation("NOCTILUME");

        noctilume.Size.Should().Be(2);
        // 4 stages and a 25% spawn chance: 8 cycles of 4 h for one harvest worth 3200 on 4 slots
        GreenhouseProvider.PerHour(3200, noctilume, TimeSpan.FromHours(4)).Should().Be(3200 / (8.0 * 4) / 4);
    }

    [Test]
    public void MagicJellybean_IsHarvestedAtStageTwelve()
    {
        GreenhouseProvider.PerHour(1200, Mutation("MAGIC_JELLYBEAN"), TimeSpan.FromHours(4)).Should().Be(1200 / ((12 + 4) * 4.0));
    }

    [Test]
    public async Task UnknownUnlocks_ConsiderEveryAdvisableMutation_AndSayWhy()
    {
        var market = Market(("NOCTILUME", 8000, 9000), ("DUSKBLOOM", 900, 1000), ("LONELILY", 400, 500));

        var items = await Evaluate(Reading(), market);

        items.Should().Contain(i => i.Id.EndsWith("NOCTILUME"));
        items.Should().OnlyContain(i => i.Summary.StartsWith("Of all mutations (your discovered ones are not known yet)"));
    }

    [Test]
    public async Task UnpricedDrop_LeavesTheMutationOut_NeverValuedZero()
    {
        var json = """
            {"baseCrops":[{"id":"WHEAT","name":"Wheat","bazaarTag":"WHEAT","stages":8,"npcPrice":2.5},{"id":"MYSTERY","name":"Mystery","bazaarTag":"MYSTERY","stages":8}],
             "mutations":[
              {"tag":"A","name":"A","stages":0,"spawnChance":0.3,"drops":[{"item":"WHEAT","amount":100000}]},
              {"tag":"B","name":"B","stages":0,"spawnChance":0.3,"drops":[{"item":"WHEAT","amount":1000},{"item":"MYSTERY","amount":1}]}]}
            """;
        var ctx = Context(Reading(), Market(("A", 100, 120), ("B", 100, 120)));

        var items = await new GreenhouseProvider(GreenhouseCatalog.Load(json)).Evaluate(ctx, default);

        items.Select(i => i.Id).Should().Equal("greenhouse:grow:A");
        items.Should().OnlyContain(i => i.Value.CoinsPerHour > 0);
    }

    [Test]
    public async Task CheapMutations_UnderTheMinimumPerSlotAndDay_AreLeftOut()
    {
        var cheap = Market(("DUSTGRAIN", 10, 12), ("CHOCONUT", 10, 12));

        // Dustgrain: (12 x 0.9875 + 250) / 13.3 h = 19.6 coins per hour, 470 per day
        (await Evaluate(Reading(["DUSTGRAIN"]), cheap)).Should().BeEmpty();
    }

    [Test]
    public async Task WithoutBazaarBuyPrices_NothingIsAdvised()
    {
        var (sell, _) = Market();

        (await Evaluate(Reading(["CHOCONUT"]), (sell, new Dictionary<string, long>()))).Should().BeEmpty();
    }

    [Test]
    public async Task BoughtIngredients_CountTowardTheCost()
    {
        var market = Market(("CHEESEBITE", 20000, 22000), ("CREAMBLOOM", 5000, 6000), ("FERMENTO", 250000, 250000));

        var cheesebite = (await Evaluate(Reading(["CREAMBLOOM"]), market)).Single(i => i.Id.EndsWith("CHEESEBITE"));

        // 4 Creambloom at 6000 + 4 Fermento at 250000 = 1,024,000, shown with two significant digits
        cheesebite.Value.UpfrontCost.Should().Be(1_000_000);
    }

    [Test]
    public async Task UnpricedBoughtIngredient_LeavesTheMutationOut()
    {
        var market = Market(("CHEESEBITE", 20000, 22000), ("CREAMBLOOM", 5000, 6000));

        (await Evaluate(Reading(["CREAMBLOOM"]), market)).Should().NotContain(i => i.Id.EndsWith("CHEESEBITE"));
    }

    [Test]
    public async Task MultiSlotParents_CostTheirPlantsNotTheirBlocks()
    {
        var market = Market(("PUFFERCLOUD", 50000, 55000), ("SNOOZLING", 9000, 10000), ("DO_NOT_EAT_SHROOM", 900, 1000));

        var puffercloud = (await Evaluate(Reading(["SNOOZLING", "DO_NOT_EAT_SHROOM"]), market)).Single(i => i.Id.EndsWith("PUFFERCLOUD"));

        // "2x Snoozling" in the lore is 2 blocks = 1 plant of 10000, plus 6 Do-not-eat-shroom at 1000
        puffercloud.Value.UpfrontCost.Should().Be(16000);
    }

    [Test]
    public async Task ZeroCostMutation_IsAPassiveSlotWithNoPayback()
    {
        var item = (await Evaluate(Reading(["CHOCONUT"]))).Single(i => i.Id.EndsWith("CHOCONUT"));

        (item.Value.UpfrontCost, item.Value.PaybackHours, item.Value.RateBasis).Should().Be((0.0, null, "wall_hour"));
        item.Value.CoinsPerHour.Should().BeGreaterThan(0);
        item.Summary.Should().Contain("Its parents are base crops you grow yourself").And.NotContain("cost about 0");
    }

    [Test]
    public async Task CostlyMutation_HasNoRateBasis_SoThePaybackShows()
    {
        var market = Market(("NOCTILUME", 8000, 9000), ("DUSKBLOOM", 900, 1000), ("LONELILY", 400, 500));

        var item = (await Evaluate(Reading(["DUSKBLOOM", "LONELILY"]), market)).Single(i => i.Id.EndsWith("NOCTILUME"));

        item.Value.RateBasis.Should().BeNull();
        item.Value.PaybackHours.Should().BeGreaterThan(0);
        item.Summary.Should().Contain("At today's prices its parents cost about");
    }

    [Test]
    public async Task NothingPriced_GivesNoAdvice()
    {
        (await Evaluate(Reading(["CHOCONUT"]), (new(), new()))).Should().BeEmpty();
        (await Evaluate(Reading(["CHOCONUT"]), (new() { ["CHOCONUT"] = 0 }, new() { ["CHOCONUT"] = 0 }))).Should().BeEmpty("a price of 0 is no price");
    }

    [Test]
    public async Task MutationsNoPlainRecipeSpreads_AreNeverAdvised()
    {
        var market = Market(("JERRYFLOWER", 99_000_000, 99_000_001), ("SHELLFRUIT", 99_000_000, 99_000_001), ("GODSEED", 99_000_000, 99_000_001));

        var items = await Evaluate(Reading(["JERRYFLOWER", "SHELLFRUIT", "GODSEED", "DUSTGRAIN"]), market);

        items.Should().NotContain(i => i.Id.EndsWith("JERRYFLOWER") || i.Id.EndsWith("SHELLFRUIT") || i.Id.EndsWith("GODSEED"));
    }

    [Test]
    public async Task MeasuredCycle_ReplacesTheBaseline_AndOnlyTheBaselineIsCalledTheDefault()
    {
        var slow = (await Evaluate(Reading(["CHOCONUT"]))).Single(i => i.Id.EndsWith("CHOCONUT"));
        var fast = (await Evaluate(Reading(["CHOCONUT"], cycleSeconds: 7200))).Single(i => i.Id.EndsWith("CHOCONUT"));

        fast.Value.CoinsPerHour.Should().BeApproximately(slow.Value.CoinsPerHour.Value * 2, slow.Value.CoinsPerHour.Value * 0.02);
        fast.Summary.Should().Contain("of 2h 0m;").And.NotContain("the default");
        slow.Summary.Should().Contain("of 4h 0m, the default;");
    }

    [TestCase(60.0)]
    [TestCase(90000.0)]
    public async Task ImplausibleCycle_FallsBackToTheBaseline_AndSaysSo(double seconds)
    {
        var item = (await Evaluate(Reading(["CHOCONUT"], seconds))).Single(i => i.Id.EndsWith("CHOCONUT"));

        item.Summary.Should().Contain("of 4h 0m, the default;");
    }

    [Test]
    public async Task Text_HasNoCountdown_SoItStaysTheSameMinutesApart()
    {
        var first = (await Evaluate(Reading(["CHOCONUT"]))).First();
        var later = (await Evaluate(Reading(["CHOCONUT"]), now: Now.AddMinutes(7))).First();

        (later.Title, later.Summary).Should().Be((first.Title, first.Summary));
        RecommendationFocusService.FocusHash(new FocusSnapshot { Focus = later, Status = FocusStatuses.Ok })
            .Should().Be(RecommendationFocusService.FocusHash(new FocusSnapshot { Focus = first, Status = FocusStatuses.Ok }));
    }
}
