using System.Collections.Generic;
using AwesomeAssertions;
using Coflnet.Sky.Bazaar.Client.Model;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class PriceMergeTests
{
    private static ItemPrice Bazaar(string tag, double sell) => new() { ProductId = tag, SellPrice = sell };

    [Test]
    public void BazaarSellPriceZero_IsSkippedAndCleanPriceUsed()
    {
        var result = PriceMerge.Merge(new[] { Bazaar("A", 0) }, new Dictionary<string, double> { { "A", 500 } }, 1);

        result["A"].Should().Be(500);
    }

    [Test]
    public void BazaarSellPriceZeroWithoutCleanPrice_IsAbsentInsteadOfZero()
    {
        PriceMerge.Merge(new[] { Bazaar("A", 0) }, new Dictionary<string, double>(), 1).Should().NotContainKey("A");
    }

    [Test]
    public void CleanPrice_DoesNotOverrideBazaar()
    {
        var result = PriceMerge.Merge(new[] { Bazaar("A", 10) }, new Dictionary<string, double> { { "A", 500 }, { "B", 7 } }, 1);

        result["A"].Should().Be(10);
        result["B"].Should().Be(7);
    }

    [Test]
    public void BazaarProduct_IsValuedAt70PercentWeeklyMedianSellOfferAnd30PercentCurrentInstaSell()
    {
        // Magma Urchin 2026-12-08: instant-sell 11.2M, sell offers 12.46M; one cheap listing this week does not move the median
        var bazaar = new[] { new ItemPrice { ProductId = "MAGMA_URCHIN", SellPrice = 11_200_000, BuyPrice = 12_460_000 } };
        var medians = new Dictionary<string, double> { ["MAGMA_URCHIN"] = 12_100_000 };

        PriceMerge.Merge(bazaar, null, 1, medians)["MAGMA_URCHIN"].Should().BeApproximately(0.7 * 12_100_000 + 0.3 * 11_200_000, 0.01);
    }

    [Test]
    public void BazaarProduct_WithoutWeeklyMedian_UsesTheCurrentSellOffer()
    {
        var bazaar = new[] { new ItemPrice { ProductId = "HEAVY_PEARL", SellPrice = 300_000, BuyPrice = 320_000 } };

        PriceMerge.Merge(bazaar, null, 1, new Dictionary<string, double>())["HEAVY_PEARL"]
            .Should().BeApproximately(0.7 * 320_000 + 0.3 * 300_000, 0.01);
    }

    [Test]
    public void SackItem_IsCappedAt120PercentOfInstaSell_OtherItemsAt200Percent()
    {
        // Corleonite (Crystal Hollows Sack) and Magma Urchin (no sack), each with sell offers 3x the instant-sell price
        var bazaar = new[]
        {
            new ItemPrice { ProductId = "CORLEONITE", SellPrice = 800_000, BuyPrice = 2_400_000 },
            new ItemPrice { ProductId = "MAGMA_URCHIN", SellPrice = 800_000, BuyPrice = 2_400_000 },
        };

        var prices = PriceMerge.Merge(bazaar, null, 1);

        prices["CORLEONITE"].Should().BeApproximately(1.2 * 800_000, 0.01);
        prices["MAGMA_URCHIN"].Should().BeApproximately(2 * 800_000, 0.01);
    }

    [Test]
    public void BazaarProduct_WithoutAnyOrder_FallsBackToTheCleanPrice()
    {
        var bazaar = new[] { new ItemPrice { ProductId = "A", SellPrice = 0, BuyPrice = 0 } };

        PriceMerge.Merge(bazaar, new Dictionary<string, double> { ["A"] = 500 }, 1)["A"].Should().Be(500);
    }

    [Test]
    public void Copper_IsStillSet()
    {
        PriceMerge.Merge(null, null, 1234)[PseudoItems.COPPER].Should().Be(1234);
    }
}
