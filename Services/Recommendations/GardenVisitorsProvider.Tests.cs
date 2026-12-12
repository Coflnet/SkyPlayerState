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

/// <summary>Offers are the real samples of Mock/visitorOffers.json, prices and the copper value are test values.</summary>
public class GardenVisitorsProviderTests
{
    private static readonly Guid Profile = Guid.NewGuid();

    [SetUp]
    public void SetCopperValue() => CopperValue.Set(new CopperValueInfo { CoinsPerCopper = 1000, IsFallback = false, DerivedAt = DateTime.UtcNow });

    [TearDown]
    public void ResetCopperValue() => CopperValue.Reset();

    /// <summary>Market (sell) prices.</summary>
    private static readonly Dictionary<string, long> Prices = new()
    {
        ["ENCHANTED_SUGAR_CANE"] = 1000, ["DUNG"] = 500, ["ENCHANTED_MELON"] = 250, ["CHEESE_FUEL"] = 100, ["FINE_FLOUR"] = 100,
        ["ENCHANTED_BROWN_MUSHROOM"] = 400, ["MUTANT_NETHER_STALK"] = 9_000_000,
    };

    /// <summary>Instant-buy prices of the bazaar products; 0 would mean no buy offer.</summary>
    private static readonly Dictionary<string, long> Buy = new()
    {
        ["ENCHANTED_SUGAR_CANE"] = 1200, ["DUNG"] = 600, ["ENCHANTED_MELON"] = 300, ["CHEESE_FUEL"] = 130, ["FINE_FLOUR"] = 120,
        ["ENCHANTED_BROWN_MUSHROOM"] = 450, ["MUTANT_NETHER_STALK"] = 9_500_000,
    };

    private static readonly double Net = 1 - PassiveBudget.BazaarSellTax;

    private static VisitorOffer Offer(int sample, string name, DateTime seenAt)
        => VisitorParser.ReadOffer(name, ComposterParserTests.Sample("visitorOffers", sample), seenAt);

    private static VisitorsReading Reading(params VisitorOffer[] offers) => new() { Offers = offers.ToList() };

    private static async Task<IReadOnlyList<Recommendation>> Evaluate(VisitorsReading reading, RecommendationPreferences prefs = null,
        Action<StateObject> adjust = null, DateTime? now = null, Dictionary<string, long> prices = null, Dictionary<string, long> buyPrices = null)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        if (reading != null)
            state.ExtractedInfo.Visitors[Profile] = reading;
        adjust?.Invoke(state);
        var ctx = new RecommendationContext(Player, state, now ?? Now, prefs ?? new RecommendationPreferences(), prices ?? Prices, null, buyPrices ?? Buy);
        return await new GardenVisitorsProvider().Evaluate(ctx, default);
    }

    private static DateTime Ago(int minutes) => Now.AddMinutes(-minutes);

    private static void OnGarden(StateObject state)
    {
        state.ExtractedInfo.CurrentIsland = "Garden";
        state.ExtractedInfo.CurrentIslandAt = Ago(1);
    }

    [Test]
    public async Task ProfitableOffers_AreAcceptedBestFirst_AndLosersRefused()
    {
        // Tom (items missing: instant-buy): 20 copper * 1000 + (Dung 500 + Fine Flour 100) after the sell tax - 2 * 1200
        // Duncan (has the items: sell price given up): 101000 + (Cheese 100 + 3 Fine Flour 300) after tax - 10 * 250
        // Fann (has the items): 101000 + (3 Fine Flour 300) after tax - 418 * 400 = -65904
        var reading = Reading(Offer(0, "Tom", Ago(2)), Offer(3, "Duncan", Ago(3)), Offer(8, "Fann", Ago(1)));

        var item = (await Evaluate(reading)).Should().ContainSingle().Subject;

        item.Id.Should().Be("garden_visitors:offers");
        item.Title.Should().Be("Accept 2 profitable Garden visitor offers");
        item.Value.OneOffProfit.Should().BeApproximately(20_000 + 600 * Net - 2_400 + 101_000 + 400 * Net - 2_500, 0.001);
        item.Value.Confidence.Should().Be("medium");
        item.Summary.Split('\n').Select(l => l.Split(':')[0]).Should().Equal("Accept Duncan", "Accept Tom", "Refuse Fann");
        item.Summary.Should().Contain("+98k").And.Contain("-65k");
        item.Steps.Select(s => s.Text).Should().Contain("Refuse Fann's offer");
    }

    [Test]
    public async Task ItemsToBuy_AreCostedAtTheBuyPrice_ItemsInHand_AtTheSellPrice()
    {
        var tom = Offer(0, "Tom", Ago(1));
        var inHand = Offer(0, "Tom", Ago(1));
        inHand.CanAccept = true;

        var toBuy = (await Evaluate(Reading(tom))).Single().Value.OneOffProfit;
        var have = (await Evaluate(Reading(inHand))).Single().Value.OneOffProfit;

        (have - toBuy).Should().BeApproximately(2 * (1200 - 1000), 0.001);
    }

    [Test]
    public async Task ItemToBuy_WithoutABuyOffer_HasNoPrice_AndTheOfferIsNotAdvised()
    {
        var noBuyOffer = new Dictionary<string, long>(Buy) { ["ENCHANTED_SUGAR_CANE"] = 0 };

        (await Evaluate(Reading(Offer(0, "Tom", Ago(1))), buyPrices: noBuyOffer)).Should().BeEmpty();
    }

    [Test]
    public async Task ItemInHand_IsNotAffectedByMissingBuyOffers()
    {
        var noBuyOffer = new Dictionary<string, long>(Buy) { ["ENCHANTED_MELON"] = 0 };

        var item = (await Evaluate(Reading(Offer(3, "Duncan", Ago(1))), buyPrices: noBuyOffer)).Should().ContainSingle().Subject;

        item.Title.Should().Be("Accept 1 profitable Garden visitor offer");
    }

    [Test]
    public async Task SmallLoss_IsNotRefused()
    {
        // 11 * 1000 sell price for 10 copper (10000): loses 1000, below the threshold
        var offer = Offer(8, "Fann", Ago(1));
        offer.Required = [new VisitorItemAmount { Name = "Enchanted Sugar Cane", Count = 11 }];
        offer.Copper = 10;

        (await Evaluate(Reading(offer))).Should().BeEmpty();
    }

    [Test]
    public async Task LossWithAnUnpricedReward_IsNotRefused()
    {
        var withoutFlour = Prices.Where(p => p.Key != "FINE_FLOUR").ToDictionary(p => p.Key, p => p.Value);

        (await Evaluate(Reading(Offer(8, "Fann", Ago(1))), prices: withoutFlour)).Should().BeEmpty();
    }

    [Test]
    public async Task Offers_AreEvaluatedAgainWhenTheyAgeOut()
    {
        var item = (await Evaluate(Reading(Offer(3, "Duncan", Ago(3)), Offer(8, "Fann", Ago(1))))).Single();

        item.RefreshAt.Should().Be(Ago(3) + VisitorParser.OfferLifetime);
    }

    [Test]
    public async Task ItemsToBuy_AddTimeToTheEstimate()
    {
        var inHand = Offer(0, "Tom", Ago(1));
        inHand.CanAccept = true;

        var toBuy = (await Evaluate(Reading(Offer(0, "Tom", Ago(1))))).Single();
        var have = (await Evaluate(Reading(inHand))).Single();

        toBuy.Value.ActiveMinutesMax.Should().BeGreaterThan(have.Value.ActiveMinutesMax.Value);
    }

    [Test]
    public async Task OfferWithMissingItems_StillCountsButSaysSo()
    {
        var item = (await Evaluate(Reading(Offer(0, "Tom", Ago(2))))).Should().ContainSingle().Subject;

        item.Summary.Should().Contain("missing items");
        item.Steps.Should().Contain(s => s.Text.StartsWith("Get 2× Enchanted Sugar Cane"));
    }

    [Test]
    public async Task OfferWithoutPriceForARequestedItem_HasNoProfit_AndIsNotAdvised()
    {
        // Compacted Moonflower has no price: the value is unknown, not 0 (and so neither accepted nor refused)
        (await Evaluate(Reading(Offer(13, "Old Shaman Nyko", Ago(2))))).Should().BeEmpty();
    }

    [Test]
    public async Task UnpricedOffer_DoesNotHideThePricedOnes()
    {
        var item = (await Evaluate(Reading(Offer(13, "Old Shaman Nyko", Ago(1)), Offer(3, "Duncan", Ago(1))))).Should().ContainSingle().Subject;

        item.Title.Should().Be("Accept 1 profitable Garden visitor offer");
        item.Summary.Should().NotContain("Nyko");
    }

    [Test]
    public async Task OnlyLosingOffers_AreARefuseItemWithoutValue()
    {
        var item = (await Evaluate(Reading(Offer(8, "Fann", Ago(1))))).Should().ContainSingle().Subject;

        item.Title.Should().Be("Refuse 1 losing Garden visitor offer");
        item.Value.OneOffProfit.Should().BeNull("refusing earns nothing, not 0");
    }

    [Test]
    public void NamesWithADifferentTag_ResolveThroughAliasesAndReadableNames()
    {
        var prices = new Dictionary<string, long> { ["ENCHANTED_COCOA"] = 100, ["INK_SACK"] = 7, ["ENCHANTED_HUGE_MUSHROOM_2"] = 50 };
        var valuation = new VisitorValuation(prices, new Dictionary<string, long>(), 1000);

        valuation.RequiredPrice("Enchanted Cocoa Beans", false).Should().Be(100, "alias");
        valuation.RequiredPrice("Ink Sac", false).Should().Be(7, "the readable name of the INK_SACK tag");
        valuation.RequiredPrice("Enchanted Red Mushroom Block", false).Should().Be(50, "alias");
        valuation.RequiredPrice("Enchanted Brown Mushroom", false).Should().BeNull("no price");
    }

    [Test]
    public void EnchantedCactus_IsNotEnchantedCactusGreen()
    {
        var prices = new Dictionary<string, long> { ["ENCHANTED_CACTUS"] = 160, ["ENCHANTED_CACTUS_GREEN"] = 5 };
        var valuation = new VisitorValuation(prices, new Dictionary<string, long>(), 1000);

        valuation.TagOf("Enchanted Cactus").Should().Be("ENCHANTED_CACTUS");
        valuation.TagOf("Enchanted Cactus Green").Should().Be("ENCHANTED_CACTUS_GREEN");
        valuation.RequiredPrice("Enchanted Cactus", false).Should().Be(160);
    }

    [Test]
    public async Task NoReading_OnTheGarden_IsAScan()
    {
        var item = (await Evaluate(null, adjust: OnGarden)).Should().ContainSingle().Subject;

        (item.Id, item.Type, item.DataState, item.OnClick).Should().Be(("garden_visitors:scan", RecommendationTypes.Scan, DataStates.Missing, null));
        item.DueAt.Should().BeNull();
        item.DataSeenAt.Should().BeNull();
    }

    [Test]
    public async Task NoReading_AwayFromTheGarden_IsNothing_SoNonGardenPlayersAreNotNagged()
    {
        (await Evaluate(null)).Should().BeEmpty();
    }

    [Test]
    public async Task EarlierGardenUse_AwayFromTheGarden_IsAScanToTheGarden()
    {
        var item = (await Evaluate(new VisitorsReading { LogbookSeenAt = Ago(600) })).Should().ContainSingle().Subject;

        (item.Id, item.OnClick).Should().Be(("garden_visitors:scan", "/warp garden"));
    }

    [Test]
    public async Task ExpiredOffers_AreAScan_SoAnAcceptedVisitorDoesNotLinger()
    {
        var old = Offer(3, "Duncan", Now - VisitorParser.OfferLifetime - TimeSpan.FromMinutes(1));

        var item = (await Evaluate(Reading(old))).Should().ContainSingle().Subject;

        (item.Id, item.DataState, item.DataSeenAt).Should().Be(("garden_visitors:scan", DataStates.Stale, old.SeenAt));
    }

    [Test]
    public async Task OfferFromBeforeTheFirstLogin_IsAScan()
    {
        var item = (await Evaluate(Reading(Offer(3, "Duncan", Ago(5))), adjust: s => s.AuthenticatedSince = Ago(2))).Should().ContainSingle().Subject;

        item.Id.Should().Be("garden_visitors:scan");
    }

    [Test]
    public async Task Scan_WaitsForTheNextVisitorOfTheLogbook()
    {
        var reading = new VisitorsReading { LogbookSeenAt = Ago(1), NextVisitorAt = Now.AddMinutes(4) };

        var item = (await Evaluate(reading)).Should().ContainSingle().Subject;

        item.Id.Should().Be("garden_visitors:scan");
        item.DueAt.Should().Be(Now.AddMinutes(4));
        item.IsDue(Now).Should().BeFalse();
    }

    [Test]
    public async Task Scan_IsDueOnceTheLogbooksArrivalPassed()
    {
        var reading = new VisitorsReading { LogbookSeenAt = Ago(10), NextVisitorAt = Ago(5) };

        (await Evaluate(reading)).Single().DueAt.Should().BeNull();
    }

    [Test]
    public async Task InTheGarden_NoWarpClick_ElsewhereWarps()
    {
        var reading = Reading(Offer(3, "Duncan", Ago(2)));
        var there = (await Evaluate(reading, adjust: OnGarden)).Single();
        var away = (await Evaluate(reading)).Single();

        there.OnClick.Should().BeNull();
        there.Steps[0].Status.Should().Be(GuideStepStatus.Done);
        away.OnClick.Should().Be("/warp garden");
        away.Value.ActiveMinutesMax.Should().BeGreaterThan(there.Value.ActiveMinutesMax.Value, "the warp adds time");
    }

    [Test]
    public async Task WaitingOffers_HaveTheSameFocusHash_MinutesApart()
    {
        var reading = Reading(Offer(3, "Duncan", Ago(2)), Offer(8, "Fann", Ago(2)));

        var first = (await Evaluate(reading)).Single();
        var later = (await Evaluate(reading, now: Now.AddMinutes(5))).Single();

        FocusHashOf(later).Should().Be(FocusHashOf(first), "no countdown in the title or summary");
    }

    private static string FocusHashOf(Recommendation item)
        => RecommendationFocusService.FocusHash(new FocusSnapshot { Focus = item, Status = FocusStatuses.Ok });

    [Test]
    public async Task HiddenKindAndUnknownProfile_RecommendNothing()
    {
        var prefs = new RecommendationPreferences();
        prefs.Entries.Add(new RecommendationPreference { Kind = "garden_visitors", ItemId = "", Disabled = true });

        (await Evaluate(Reading(Offer(3, "Duncan", Ago(2))), prefs: prefs)).Should().BeEmpty();
        (await Evaluate(null, adjust: s => s.ExtractedInfo.CurrentProfileId = Guid.Empty)).Should().BeEmpty();
    }

    [Test]
    public async Task FallbackCopperValue_LowersTheConfidence()
    {
        var reading = Reading(Offer(3, "Duncan", Ago(2))); // every item and reward is priced
        (await Evaluate(reading)).Single().Value.Confidence.Should().Be("medium");

        CopperValue.Reset();

        (await Evaluate(reading)).Single().Value.Confidence.Should().Be("low");
    }

    [Test]
    public void Valuation_IsNull_NotZero_ForUnknownRequiredPrices()
    {
        var value = new VisitorValuation(Prices, Buy, 1000).Value(Offer(13, "Old Shaman Nyko", Ago(1)));

        (value.Cost, value.Profit).Should().Be((null, null));
        value.UnpricedRequired.Should().Equal("Compacted Moonflower");
    }

    [Test]
    public void ContextScopes_KeepTheBuyPrices()
    {
        var ctx = new RecommendationContext(Player, State(), Now, new RecommendationPreferences(), Prices, null, Buy);

        ctx.WithoutTasks().BuyPrices.Should().BeSameAs(Buy);
        ctx.WithTaskList(false).BuyPrices.Should().BeSameAs(Buy);
    }

    [Test]
    public void SamePriceSet_SharesTheConvertedDictionaries_ANewSetGetsNewOnes()
    {
        var set = new PriceSet(new Dictionary<string, double> { ["A"] = 1.9 }, true, DateTime.UtcNow, DateTime.UtcNow, TimeSpan.FromMinutes(1),
            PriceFingerprint.Of(null, DateTime.UtcNow), new Dictionary<string, double> { ["A"] = 2 });
        var other = new PriceSet(set.Prices, true, DateTime.UtcNow, DateTime.UtcNow, TimeSpan.FromMinutes(1), set.Fingerprint, set.BazaarBuyPrices);

        var first = RecommendationContextFactory.Converted(set);
        var second = RecommendationContextFactory.Converted(set);

        second.Prices.Should().BeSameAs(first.Prices);
        second.BuyPrices.Should().BeSameAs(first.BuyPrices);
        first.Prices["A"].Should().Be(1);
        RecommendationContextFactory.Converted(other).Prices.Should().NotBeSameAs(first.Prices);
    }
}
