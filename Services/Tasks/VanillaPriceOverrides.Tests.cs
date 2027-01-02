using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Bazaar.Client.Model;
using Coflnet.Sky.Items.Client.Api;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class VanillaPriceOverridesTests
{
    [Test]
    public void BlacklistedItem_IsValuedAtItsNpcSellPrice_NotItsAuctionPrice()
    {
        var prices = PriceMerge.Merge(null, new Dictionary<string, double> { ["DIAMOND_ORE"] = 20_000 }, 1,
            npcSellPrices: new Dictionary<string, double> { ["DIAMOND_ORE"] = 10 });

        prices["DIAMOND_ORE"].Should().Be(10);
    }

    [Test]
    public void CactusDecoration_IsNotValuedAtItsSingleAuction()
    {
        PriceMerge.Merge(null, new Dictionary<string, double> { ["BUILDER_CACTUS"] = 110_000 }, 1)["BUILDER_CACTUS"].Should().Be(10);
    }

    [Test]
    public void Bread_IsValuedAtItsNpcPrice()
        => PriceMerge.Merge(null, new Dictionary<string, double> { ["BREAD"] = 50_000 }, 1)["BREAD"].Should().Be(3);

    [Test]
    public void BlacklistedItem_WithoutNpcData_UsesTheListsFallback()
    {
        PriceMerge.Merge(null, new Dictionary<string, double> { ["DIAMOND_ORE"] = 20_000 }, 1)["DIAMOND_ORE"]
            .Should().Be(VanillaPriceOverrides.FallbackNpcPrices["DIAMOND_ORE"]);
    }

    [Test]
    public void Blacklist_AlsoOverridesABazaarPrice()
    {
        var bazaar = new[] { new ItemPrice { ProductId = "STICK", BuyPrice = 300, SellPrice = 200 } };

        PriceMerge.Merge(bazaar, null, 1)["STICK"].Should().Be(0.25);
    }

    [Test]
    public void Blacklist_DoesNotTouchOtherItems()
    {
        PriceMerge.Merge(null, new Dictionary<string, double> { ["MINER_OUTFIT_LEGGINGS"] = 100_000 }, 1)["MINER_OUTFIT_LEGGINGS"]
            .Should().Be(100_000);
    }

    [Test]
    public void PriceSetOfOnlyTheBlacklist_HasNoMarketPrices()
    {
        var set = TaskPriceService.Build(null, DateTime.MinValue, null, DateTime.MinValue, true);

        set.Prices.Should().ContainKey("DIAMOND_ORE");
        set.HasMarketPrices.Should().BeFalse("the NPC-priced blacklist must not make an outage look like market prices");
    }

    [Test]
    public async Task NpcSellPrices_KeepsTheBlacklistedTagsFromSkyItems_AndFeedsTheTaskPrices()
    {
        var items = new Mock<IItemsApi>();
        items.Setup(i => i.ItemsNpcSellGetAsync(0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, float> { ["DIAMOND_ORE"] = 12, ["ENCHANTED_DIAMOND"] = 1280 });
        var npc = new NpcSellPrices(items.Object, NullLogger<NpcSellPrices>.Instance);
        var now = DateTime.UtcNow;

        await npc.RefreshIfDue(now);
        await npc.RefreshIfDue(now.AddHours(1));

        npc.Current.Should().BeEquivalentTo(new Dictionary<string, double> { ["DIAMOND_ORE"] = 12 });
        items.Verify(i => i.ItemsNpcSellGetAsync(0, It.IsAny<CancellationToken>()), Times.Once());
        PriceMerge.Merge(null, new Dictionary<string, double> { ["DIAMOND_ORE"] = 20_000 }, 1, null, npc.Current)["DIAMOND_ORE"].Should().Be(12);
    }

    [Test]
    public async Task NpcSellPrices_Unavailable_KeepsTheFallbacks()
    {
        var items = new Mock<IItemsApi>();
        items.Setup(i => i.ItemsNpcSellGetAsync(0, It.IsAny<CancellationToken>())).ThrowsAsync(new Exception("down"));
        var npc = new NpcSellPrices(items.Object, NullLogger<NpcSellPrices>.Instance);

        await npc.RefreshIfDue(DateTime.UtcNow);

        npc.Current.Should().BeEmpty();
        PriceMerge.Merge(null, null, 1, null, npc.Current)["DIAMOND_ORE"].Should().Be(10);
    }

    /// <summary>
    /// Live Cobblestone Mining drops (/api/tasks 2026-12-08, per hour) with the bazaar quotes of that day: Diamond Ore at
    /// its 20,000 auction price was 361k of the 455k/h (74%).
    /// </summary>
    [Test]
    public void CobblestoneMining_DiamondOreNoLongerDominates()
    {
        var counts = new Dictionary<string, double>
        {
            ["DIAMOND_ORE"] = 18.08, ["MINER_OUTFIT_LEGGINGS"] = 0.35, ["MINER_OUTFIT_HELMET"] = 0.18, ["MINER_OUTFIT_BOOTS"] = 0.15,
            ["LAPIS_ARMOR_CHESTPLATE"] = 0.45, ["LAPIS_ARMOR_HELMET"] = 0.23, ["FLAMING_SWORD"] = 0.17, ["ENCHANTED_LAPIS_LAZULI"] = 8.05,
            ["ENCHANTED_COBBLESTONE"] = 18.8, ["ENCHANTED_COAL"] = 2.99, ["COAL"] = 470, ["EMERALD_ORE"] = 16.89, ["COBBLESTONE"] = 1804.62,
        };
        var clean = new Dictionary<string, double>
        {
            ["DIAMOND_ORE"] = 20_000, ["MINER_OUTFIT_LEGGINGS"] = 100_000, ["MINER_OUTFIT_HELMET"] = 90_000, ["MINER_OUTFIT_BOOTS"] = 98_999,
            ["LAPIS_ARMOR_CHESTPLATE"] = 33_429, ["LAPIS_ARMOR_HELMET"] = 44_000, ["FLAMING_SWORD"] = 40_000, ["EMERALD_ORE"] = 15,
        };
        var bazaar = new List<ItemPrice>
        {
            new() { ProductId = "ENCHANTED_LAPIS_LAZULI", SellPrice = 721.6, BuyPrice = 826.9 },
            new() { ProductId = "ENCHANTED_COBBLESTONE", SellPrice = 207.4, BuyPrice = 306.4 },
            new() { ProductId = "ENCHANTED_COAL", SellPrice = 1227.5, BuyPrice = 1402.1 },
            new() { ProductId = "COAL", SellPrice = 5.0, BuyPrice = 8.2 },
            new() { ProductId = "COBBLESTONE", SellPrice = 0, BuyPrice = 0.9 },
        };

        var prices = PriceMerge.Merge(bazaar, clean, 1);
        var total = TaskEstimator.LiveValue(counts, prices);
        var diamondOre = counts["DIAMOND_ORE"] * prices["DIAMOND_ORE"];

        (diamondOre / total).Should().BeLessThan(0.01, "an AH-only vanilla block must not carry the task");
        total.Should().BeInRange(90_000, 150_000, "the rest of the drops stay valued as before (bazaar ones at the capped weighted price)");
    }
}
