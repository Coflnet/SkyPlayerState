using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class BazaarTaskPriceTests
{
    [Test]
    public void Weighs70PercentMedianSellOfferAnd30PercentCurrentInstaSell()
    {
        BazaarTaskPrice.Of(sellOfferMedian: 12_000_000, currentSellOffer: 12_460_000, currentInstaSell: 11_200_000)
            .Should().BeApproximately(0.7 * 12_000_000 + 0.3 * 11_200_000, 0.001);
    }

    [Test]
    public void WithoutMedian_TheCurrentSellOfferStandsInForIt()
    {
        BazaarTaskPrice.Of(null, currentSellOffer: 980_000, currentInstaSell: 800_000)
            .Should().BeApproximately(0.7 * 980_000 + 0.3 * 800_000, 0.001);
        BazaarTaskPrice.Of(0, currentSellOffer: 980_000, currentInstaSell: 800_000)
            .Should().BeApproximately(0.7 * 980_000 + 0.3 * 800_000, 0.001, "a non-positive median is no median");
    }

    [Test]
    public void NeverAboveTwiceTheInstaSellPrice()
    {
        // X 2026-12-08: instant-sell 10k, sell offers 100k
        BazaarTaskPrice.Of(100_000, 100_000, 10_000).Should().Be(20_000);
    }

    [Test]
    public void SackItem_NeverAbove120PercentOfTheInstaSellPrice()
    {
        // Brown Mushroom style spread: sack contents are usually instant-sold
        BazaarTaskPrice.Of(12, 12, 1, isSackItem: true).Should().BeApproximately(1.2, 1e-9);
        BazaarTaskPrice.Of(1.1, 1.1, 1, isSackItem: true).Should().BeApproximately(0.7 * 1.1 + 0.3, 1e-9, "below the cap the weighting stands");
    }

    [Test]
    public void WithoutAnySellOffer_TheCurrentInstaSellAlone()
    {
        BazaarTaskPrice.Of(null, 0, 800).Should().Be(800);
    }

    [Test]
    public void WithoutAnInstaSellPrice_TheSellOfferReferenceAlone_NothingToCapAgainst()
    {
        BazaarTaskPrice.Of(1_000, 1_200, 0, isSackItem: true).Should().Be(1_000);
        BazaarTaskPrice.Of(null, 1_200, 0).Should().Be(1_200);
    }

    [Test]
    public void WithoutAnyPrice_Zero_SoTheCallerFallsBackToTheAuctionPrice()
    {
        BazaarTaskPrice.Of(null, 0, 0).Should().Be(0);
    }
}
