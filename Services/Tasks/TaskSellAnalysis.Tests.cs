using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Coflnet.Sky.Bazaar.Client.Model;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class TaskSellAnalysisTests
{
    private static TaskDropRate Drop(string tag, double rate, double price)
        => new() { ItemTag = tag, RatePerHour = rate, PriceEach = price, ContributionPerHour = rate * price };

    [Test]
    public void InstaSellRate_RevaluesTheBazaarGainsOnly_CostsAndAuctionItemsKeepTheirPrice()
    {
        var drops = new List<TaskDropRate>
        {
            Drop("MAGMA_URCHIN", 1, 12_000_000),
            Drop("RAGNAROCK_AXE", 0.5, 880_000),
            new() { ItemTag = "BAIT", RatePerHour = 10, PriceEach = 1_000, ContributionPerHour = -10_000 },
        };
        var market = new Dictionary<string, BazaarMarket>
        {
            ["MAGMA_URCHIN"] = new(11_000_000, 1_680),
            ["BAIT"] = new(900, 1_000_000),
        };

        var result = TaskSellAnalysis.For(drops, 12_430_000, 1, market);

        result.InstaSellCoinsPerHour.Should().BeApproximately(12_430_000 - 1_000_000, 0.01);
    }

    [Test]
    public void SellTime_UsesTheAssumedShareOfTheWeeklyDemand_AndNamesTheSlowestSignificantItem()
    {
        // Magma Urchin: 1,680 bought a week = 10/h, a 10% share fills 1/h, so 2 an hour take 2 h; Coal sells in minutes
        var drops = new List<TaskDropRate> { Drop("MAGMA_URCHIN", 2, 11_000_000), Drop("ENCHANTED_COAL", 1_000, 1_200) };
        var market = new Dictionary<string, BazaarMarket>
        {
            ["MAGMA_URCHIN"] = new(11_000_000, 1_680),
            ["ENCHANTED_COAL"] = new(1_200, 16_800_000),
        };

        var sellTime = TaskSellAnalysis.For(drops, 23_200_000, 1, market).SellTime;

        sellTime.SlowestItemTag.Should().Be("MAGMA_URCHIN");
        sellTime.SlowestItemHours.Should().BeApproximately(2, 1e-9);
        var expected = (22_000_000 * 2 + 1_200_000 * (1_000 / (16_800_000 / 168.0 * 0.1))) / 23_200_000;
        sellTime.Hours.Should().BeApproximately(expected, 1e-9, "value weighted over the bazaar drops");
        sellTime.AssumedMarketShare.Should().Be(TaskSellAnalysis.AssumedMarketShare);
    }

    [Test]
    public void Note_ReadsLikeTheDetailsLine()
    {
        var drops = new List<TaskDropRate> { Drop("MAGMA_URCHIN", 2, 12_000_000) };
        var market = new Dictionary<string, BazaarMarket> { ["MAGMA_URCHIN"] = new(11_000_000, 840) };

        var note = TaskSellAnalysis.For(drops, 24_000_000, 1, market).Note;

        note.Should().StartWith("At insta-sell: 22").And.Contain("(-2").And.Contain("Selling an hour's loot via sell offers takes about 4 h")
            .And.Contain("slowest: Magma Urchin, 4 h");
    }

    [Test]
    public void WithoutBazaarDrops_NoFigures()
    {
        var result = TaskSellAnalysis.For([Drop("RAGNAROCK_AXE", 1, 880_000)], 880_000, 1, new Dictionary<string, BazaarMarket>());

        result.InstaSellCoinsPerHour.Should().BeNull();
        result.SellTime.Should().BeNull();
        result.Note.Should().BeNull();
    }

    [TestCase(0.001, "under 1 min")]
    [TestCase(0.5, "30 min")]
    [TestCase(3.2, "3 h")]
    [TestCase(50, "2 days")]
    public void Duration_IsShort(double hours, string expected)
    {
        TaskSellAnalysis.Duration(hours).Should().Be(expected);
    }

    [Test]
    public void PriceSet_CarriesTheMarket_ToTheEstimatorsPriceLookup()
    {
        var bazaar = new List<ItemPrice> { new() { ProductId = "MAGMA_URCHIN", SellPrice = 11_000_000, BuyPrice = 12_000_000, DailyBuyVolume = 240 } };
        var set = TaskPriceService.Build(bazaar, DateTime.UtcNow, new Dictionary<string, double> { ["X"] = 1 }, DateTime.UtcNow, false);
        var estimate = new TaskEstimate { CoinsPerHour = 2 * set.Prices["MAGMA_URCHIN"], Drops = [Drop("MAGMA_URCHIN", 2, set.Prices["MAGMA_URCHIN"])] };

        TaskEstimator.WithSellAnalysis(estimate, 1, set.Prices);

        estimate.InstaSellCoinsPerHour.Should().BeApproximately(22_000_000, 0.01);
        estimate.SellTime.SlowestItemHours.Should().BeApproximately(2 / (240 * 7 / 168.0 * 0.1), 1e-9);
        estimate.MarketNote.Should().NotBeNull();
    }

    [Test]
    public void APriceLookupWithoutMarket_LeavesTheFieldsEmpty()
    {
        var estimate = new TaskEstimate { CoinsPerHour = 10, Drops = [Drop("MAGMA_URCHIN", 1, 10)] };

        TaskEstimator.WithSellAnalysis(estimate, 1, new Dictionary<string, double> { ["MAGMA_URCHIN"] = 10 });

        estimate.InstaSellCoinsPerHour.Should().BeNull();
        estimate.MarketNote.Should().BeNull();
    }
}

public class SackItemsTests
{
    [TestCase("ENCHANTED_COAL")]
    [TestCase("IRON_INGOT")]
    [TestCase("BROWN_MUSHROOM")]
    [TestCase("ENCHANTED_FIG_LOG")]
    [TestCase("CORLEONITE")]
    [TestCase("FINE_PERIDOT_GEM")]
    [TestCase("INK_SACK:4")]
    [TestCase("LOG_2:1")]
    public void SackItems_HoldTheNeuSackContents_WithHypixelTags(string tag)
    {
        SackItems.Contains(tag).Should().BeTrue();
    }

    [TestCase("MAGMA_URCHIN")]
    [TestCase("ESSENCE_CRIMSON")]
    [TestCase("INK_SACK-4")]
    [TestCase(null)]
    public void OtherItems_AreNotSackItems(string tag)
    {
        SackItems.Contains(tag).Should().BeFalse();
    }

    [Test]
    public void TheEmbeddedListLoads()
    {
        SackItems.Count.Should().BeGreaterThan(600);
    }
}
