using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Regression: aggregates folded before the per moth rating hold about 155 moths per tracked hour, which published Lunar
/// Moth Trapping at -15M/h. The estimate is normalized to 12 moths an hour at estimate time.
/// </summary>
public class LunarMothNormalizationTests
{
    private static readonly Dictionary<string, double> Prices = new()
    {
        ["ENCHANTMENT_ULTIMATE_SUNSET_1"] = 620_000, ["SHARD_LUNAR_MOTH"] = 181_000, ["MOONDEW"] = 575_000,
        ["COMPACTED_SUNFLOWER"] = 85_000, ["COMPACTED_MOONFLOWER"] = 85_000, ["COMPACTED_WILD_ROSE"] = 85_000
    };

    [SetUp]
    public void PerMothOn() => ScheduledChanges.SetNowForTest(ScheduledChanges.FormulaCostTopUpFrom);

    [TearDown]
    public void Reset() => ScheduledChanges.SetNowForTest(null);

    private static LunarMothTrappingTask Moth() => (LunarMothTrappingTask)new TaskRegistry().GetByName("Lunar Moth Trapping");

    private static TaskEstimate EstimateOf(Dictionary<string, double> rates)
    {
        var drops = rates.Select(r => new TaskDropRate
        {
            ItemTag = r.Key, RatePerHour = r.Value, PriceEach = Prices[r.Key], ContributionPerHour = r.Value * Prices[r.Key]
        }).ToList();
        var net = drops.Sum(d => d.ContributionPerHour);
        return new TaskEstimate { Drops = drops, CoinsPerHour = net, RawCoinsPerHour = net };
    }

    private static Dictionary<string, double> Legacy() => new()
    {
        ["ENCHANTMENT_ULTIMATE_SUNSET_1"] = 55, ["SHARD_LUNAR_MOTH"] = 141, ["MOONDEW"] = -154,
        ["COMPACTED_SUNFLOWER"] = 50, ["COMPACTED_MOONFLOWER"] = 52, ["COMPACTED_WILD_ROSE"] = 57
    };

    [Test]
    public void LegacyWallClockHours_PublishTheNetOfTwelveMoths()
    {
        var estimate = EstimateOf(Legacy());
        estimate.CoinsPerHour.Should().BeLessThan(-15_000_000);

        Moth().NormalizeEstimate(estimate);
        TestContext.Out.WriteLine($"normalized coins/h {estimate.CoinsPerHour:F0}");

        estimate.CoinsPerHour.Should().BeInRange(-1_800_000, -1_200_000);
        estimate.RawCoinsPerHour.Should().Be(estimate.CoinsPerHour);
        estimate.Drops.Single(d => d.ItemTag == "MOONDEW").RatePerHour.Should().BeInRange(-13.5, -12, "the moth count is read from the loot (143), the legacy hour held 154 Moondew");
        estimate.Drops.Sum(d => d.ContributionPerHour).Should().BeApproximately(estimate.CoinsPerHour, 1);
    }

    [Test]
    public void SellAnalysis_IsDerivedFromTheScaledDrops()
    {
        var prices = Prices.ToDictionary(p => p.Key, p => p.Value);
        BazaarMarkets.Attach(prices, new Dictionary<string, BazaarMarket>
        {
            ["ENCHANTMENT_ULTIMATE_SUNSET_1"] = new(600_000, 1_680), ["SHARD_LUNAR_MOTH"] = new(170_000, 1_680_000)
        });
        var estimate = Moth().NormalizeEstimate(EstimateOf(Legacy()));

        TaskEstimator.WithSellAnalysis(estimate, 1, prices);

        var books = estimate.Drops.Single(d => d.ItemTag == "ENCHANTMENT_ULTIMATE_SUNSET_1").RatePerHour;
        var shards = estimate.Drops.Single(d => d.ItemTag == "SHARD_LUNAR_MOTH").RatePerHour;
        books.Should().BeLessThan(5);
        estimate.InstaSellCoinsPerHour.Should().BeApproximately(
            estimate.CoinsPerHour - books * 20_000 - shards * 11_000, 1);
        estimate.SellTime.SlowestItemTag.Should().Be("ENCHANTMENT_ULTIMATE_SUNSET_1");
        estimate.SellTime.SlowestItemHours.Should().BeApproximately(books / (10 * 0.1), 1e-6);
    }

    [Test]
    public void DataAlreadyAtTwelveMoths_IsUnchanged()
    {
        var rates = Legacy().ToDictionary(r => r.Key, r => r.Value * 12 / 143);
        var estimate = EstimateOf(rates);
        var before = estimate.CoinsPerHour;

        Moth().NormalizeEstimate(estimate);

        estimate.CoinsPerHour.Should().BeApproximately(before, System.Math.Abs(before) * 0.01);
    }

    [Test]
    public void NoMothSignal_IsUnchanged()
    {
        var estimate = EstimateOf(new() { ["MOONDEW"] = -154 });

        Moth().NormalizeEstimate(estimate);

        estimate.CoinsPerHour.Should().Be(-154 * 575_000);
    }
}
