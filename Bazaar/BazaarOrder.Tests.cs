using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.Bazaar.Client.Api;
using Coflnet.Sky.EventBroker.Client.Api;
using Coflnet.Sky.EventBroker.Client.Model;
using Coflnet.Sky.Items.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tests;
using MessagePack;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Bazaar;

public class BazaarOrderTests
{
    Mock<ITransactionService> transactionService = null!;
    BazaarOrderListener listener = new BazaarOrderListener();
    StateObject currentState = null!;
    int invokeCount = 0;
    private Mock<IScheduleApi> scheduleApi;
    private Mock<IOrderBookApi> orderBookApi;
    private Mock<IItemsApi> itemsApi;

    [SetUp]
    public void Setup()
    {
        transactionService = new Mock<ITransactionService>();
        transactionService.Setup(t => t.AddTransactions(It.IsAny<Transaction>()))
            .Callback(() =>
            {
                invokeCount++;
            });
        currentState = new();
        invokeCount = 0;
    }
    [Test]
    public async Task FillConfirmsTaggedOrderDespiteCachedSearchMiss()
    {
        var args = CreateArgs("[Bazaar] Your Buy Order for 64x Coal was filled!");
        itemsApi.SetupSequence(i => i.ItemsSearchTermGetAsync("Coal", null, 0, default))
            .ReturnsAsync([])
            .ReturnsAsync([new() { Tag = "COAL", Text = "Coal" }]);
        Assert.That(await BazaarOrderListener.GetTagForName(args, "Coal"), Is.Null);
        currentState.BazaarOffers.Add(new Offer { ItemName = "Coal", ItemTag = "COAL", Amount = 64,
            PricePerUnit = 5, Created = args.msg.ReceivedAt.AddMinutes(-1) });

        await listener.Process(args);

        Assert.That(currentState.BazaarOffers.Single().FilledAmount, Is.EqualTo(64));
        orderBookApi.Verify(a => a.AddOrderAsync(It.Is<Coflnet.Sky.Bazaar.Client.Model.OrderEntry>(o =>
            o.ItemId == "COAL" && o.Filled == 64), 0, default), Times.Once);
        itemsApi.Verify(i => i.ItemsSearchTermGetAsync("Coal", null, 0, default), Times.Once);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task SetupUsesMatchingConfirmTagWhenSearchIsEmpty(bool hasPrice)
    {
        var args = CreateArgs("[Bazaar] Buy Order Setup! 4x Magma Core for 2,182,638 coins.");
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync("Magma Core", null, 0, default)).ReturnsAsync([]);
        if (!hasPrice)
            currentState.RecentViews.Single().Items.Single(i => i.Tag == "MAGMA_CORE").Description = "§7Order: §a4§7x §9Magma Core";

        await listener.Process(args);

        Assert.That(currentState.BazaarOffers.Single().ItemTag, Is.EqualTo("MAGMA_CORE"));
        orderBookApi.Verify(a => a.AddOrderAsync(It.Is<Coflnet.Sky.Bazaar.Client.Model.OrderEntry>(o =>
            o.ItemId == "MAGMA_CORE" && o.Amount == 4), 0, default), Times.Once);
        itemsApi.Verify(i => i.ItemsSearchTermGetAsync("Magma Core", null, 0, default), Times.Once);
    }

    [TestCase("Sharpness VI", "ENCHANTED_BOOK")]
    [TestCase("Sharpness VI", "ENCHANTMENT_SHARPNESS_7")]
    [TestCase("Enchanted Rotten Flesh", "ROTTEN_FLESH")]
    [TestCase("Coal", "ENCHANTED_COAL")]
    public async Task SearchMissRejectsUnrelatedMenuTag(string name, string tag)
    {
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(name, null, 0, default)).ReturnsAsync([]);

        Assert.That(await BazaarOrderListener.GetTagForName(args, name, tag), Is.Null);
        Assert.That(await BazaarOrderListener.GetTagForName(args, name, tag, allowCachedMiss: true), Is.Null);
    }

    [Test]
    public async Task SpecificTierWinsOverGenericBookWithExactDisplayName()
    {
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync("Sharpness VI", null, 0, default)).ReturnsAsync([
            new() { Tag = "ENCHANTED_BOOK", Text = "Sharpness VI" },
            new() { Tag = "ENCHANTMENT_SHARPNESS_6", Text = "sharpness 6 enchant - bazaar" }
        ]);

        Assert.That(await BazaarOrderListener.GetTagForName(args, "Sharpness VI", "ENCHANTED_BOOK"),
            Is.EqualTo("ENCHANTMENT_SHARPNESS_6"));
    }

    [Test]
    public async Task BookMenuUsesEnchantmentMetadataWhenSearchIsEmpty()
    {
        var args = CreateArgs("[Bazaar] Your Buy Order for 1x Sharpness VI was filled!");
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync("Sharpness VI", null, 0, default)).ReturnsAsync([]);
        currentState.BazaarOffers.Add(BazaarListener.ParseOfferFromItem(new Item
        {
            ItemName = "§a§lBUY §9Sharpness VI", Tag = "ENCHANTED_BOOK", Enchantments = new() { ["sharpness"] = 6 },
            Description = "§7Order amount: §a1§7x\n§7Price per unit: §6100 coins"
        }));

        await listener.Process(args);

        orderBookApi.Verify(a => a.AddOrderAsync(It.Is<Coflnet.Sky.Bazaar.Client.Model.OrderEntry>(o =>
            o.ItemId == "ENCHANTMENT_SHARPNESS_6" && o.Filled == 1), 0, default), Times.Once);
    }

    [Test]
    public async Task CancellationRetriesBlankTagAfterCachedSearchMiss()
    {
        var args = CreateArgs("[Bazaar] Cancelled! Refunded 64x Coal from cancelling Sell Offer!");
        itemsApi.SetupSequence(i => i.ItemsSearchTermGetAsync("Coal", null, 0, default))
            .ReturnsAsync([])
            .ReturnsAsync([new() { Tag = "COAL", Text = "Coal" }]);
        Assert.That(await BazaarOrderListener.GetTagForName(args, "Coal"), Is.Null);
        var order = new Offer { ItemName = "Coal", ItemTag = " ", Amount = 64, IsSell = true, Created = args.msg.ReceivedAt };
        currentState.BazaarOffers.Add(order);

        await listener.Process(args);

        orderBookApi.Verify(a => a.RemoveOrderAsync("COAL", "5", order.Created, 0, default), Times.Once);
    }

    [Test]
    public async Task FillAfterSwitchMatchesOnlyTheCurrentProfilesOrder()
    {
        var switched = DateTime.UtcNow.AddMinutes(-1);
        currentState.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        var previous = new Offer { ItemName = "Coal", Amount = 64, Created = switched.AddMinutes(-1) };
        currentState.BazaarOffers.Add(previous);
        var join = CreateArgs("Profile ID: " + Guid.NewGuid());
        join.msg.Kind = UpdateMessage.UpdateKind.CHAT;
        join.msg.ReceivedAt = switched;
        await new ProfileSwitchListener().Process(join);
        currentState.BazaarOffers.Add(new Offer { ItemName = "Coal", Amount = 64, Created = switched.AddSeconds(1) });
        var args = CreateArgs("[Bazaar] Your Buy Order for 64x Coal was filled!");
        args.msg.ReceivedAt = switched.AddSeconds(-1);
        await listener.Process(args);
        Assert.That(currentState.BazaarOffers.Single().FilledAmount, Is.Zero);
        args.msg.ReceivedAt = DateTime.UtcNow;
        await listener.Process(args);
        Assert.That(previous.FilledAmount, Is.Zero);
        Assert.That(currentState.BazaarOffers.Single().FilledAmount, Is.EqualTo(64));
    }

    [Test]
    public async Task OnlyLinesAfterTheJoinCanMutateTheNewLedger()
    {
        var previous = currentState.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        var cancelled = new Offer { ItemTag = "ANCIENT_CLAW", ItemName = "Ancient Claw", Amount = 64, IsSell = true, Created = DateTime.UtcNow.AddMinutes(-1) };
        currentState.BazaarOffers.Add(cancelled);
        var args = CreateArgs("[Bazaar] Cancelled! Refunded 64x Ancient Claw from cancelling Sell Offer!",
            "[Bazaar] Buy Order Setup! 4x Magma Core for 2,182,638 coins.",
            "You are playing on profile: Pear", "Profile ID: " + Guid.NewGuid(),
            "[Bazaar] Buy Order Setup! 64x Coal for 134.4 coins");
        args.msg.Kind = UpdateMessage.UpdateKind.CHAT;
        args.msg.ReceivedAt = DateTime.UtcNow.AddSeconds(-1);
        await new BazaarOrderListener { BeforeProfileSwitch = true }.Process(args);
        await new ProfileSwitchListener().Process(args);
        await listener.Process(args);
        Assert.That(currentState.InactiveBazaarOrders[previous].Open.Single().ItemName, Is.EqualTo("Magma Core"));
        orderBookApi.Verify(a => a.RemoveOrderAsync("ANCIENT_CLAW", "5", cancelled.Created, 0, default), Times.Once);
        Assert.That(currentState.BazaarOffers.Single().ItemName, Is.EqualTo("Coal"));
        Assert.That(invokeCount, Is.EqualTo(3));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task TabCanSelectTheJoiningProfileBeforeTheBufferedChatArrives(bool alreadyObserved)
    {
        var apple = currentState.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        currentState.ExtractedInfo.CurrentProfileName = "Apple";
        currentState.BazaarOffers.Add(new Offer { ItemName = "Ancient Claw", ItemTag = "ANCIENT_CLAW", Amount = 64,
            FilledAmount = 64, PricePerUnit = 100, Created = DateTime.UtcNow.AddMinutes(-1) });
        var kiwi = Guid.NewGuid();
        currentState.Profiles.Add(new() { Uuid = kiwi, Name = "Kiwi" });
        var args = CreateArgs("[Bazaar] Buy Order Setup! 4x Magma Core for 2,182,638 coins.",
            "[Bazaar] Order Flipped! 64x Ancient Claw for 16,915 coins of total expected profit.",
            "Profile ID: " + kiwi, "[Bazaar] Buy Order Setup! 64x Coal for 134.4 coins");
        var profit = new Mock<IBazaarProfitTracker>();
        args.AddService(profit.Object);
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync("Ancient Claw", null, 0, default))
            .ReturnsAsync(new List<Items.Client.Model.SearchResult> { new() { Tag = "ANCIENT_CLAW" } });
        args.msg.Kind = UpdateMessage.UpdateKind.CHAT;
        args.msg.ReceivedAt = DateTime.UtcNow.AddSeconds(-1);
        var profiles = new ProfileSwitchListener();
        if (alreadyObserved)
        {
            currentState.BazaarObservedAt = args.msg.ReceivedAt.AddMilliseconds(100);
            currentState.BazaarOffers.Add(new Offer { ItemName = "Magma Core", Amount = 4, Created = currentState.BazaarObservedAt });
        }
        await profiles.Process(new MockedUpdateArgs { currentState = currentState,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, ReceivedAt = args.msg.ReceivedAt.AddMilliseconds(alreadyObserved ? 200 : -200),
                Tab = ["Profile: Kiwi"] } });
        await new BazaarOrderListener { BeforeProfileSwitch = true }.Process(args);
        await profiles.Process(args);
        await listener.Process(args);

        Assert.That(currentState.BazaarOffers.Single().ItemName, Is.EqualTo("Coal"));
        var orders = currentState.InactiveBazaarOrders[apple].Open;
        Assert.That(orders.Single(o => o.IsSell).ItemName, Is.EqualTo("Ancient Claw"));
        Assert.That(orders.Single(o => !o.IsSell).ItemName, Is.EqualTo("Magma Core"));
        profit.Verify(p => p.RecordOrderFlip(It.IsAny<Guid>(), "ANCIENT_CLAW", 64, 64000, 169150, args.msg.ReceivedAt), Times.Once);
        Assert.That(invokeCount, Is.EqualTo(2));
    }

    [Test]
    public async Task DelayedBazaarChatRecordsTransactionsWithoutChangingTheCurrentProfile()
    {
        var args = CreateArgs(
            "[Bazaar] Buy Order Setup! 4x Magma Core for 2,182,638 coins.",
            "[Bazaar] Sell Offer Setup! 32x Coal for 96 coins.",
            "[Bazaar] Cancelled! Refunded 128 coins from cancelling Buy Order!",
            "[Bazaar] Cancelled! Refunded 32x Coal from cancelling Sell Offer!",
            "[Bazaar] Claimed 16x Coal worth 32 coins bought for 2 each!",
            "[Bazaar] Claimed 24 coins from selling 8x Coal at 3 each!",
            "[Bazaar] Bought 64x Coal for 320 coins!",
            "[Bazaar] Sold 64x Coal for 256 coins!",
            "[Bazaar] Order Flipped! 64x Coal for 64 coins of total expected profit.");
        var switched = args.msg.ReceivedAt.AddSeconds(-1);
        args.msg.ReceivedAt = switched.AddSeconds(-1);
        currentState.McInfo.Uuid = Guid.NewGuid();
        currentState.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        ReceivedAtGuard.TryClaim(currentState, ReceivedAtGuard.ProfileSwitch, switched);
        currentState.RecentViews.Last().OpenedAt = switched;
        var buy = new Offer { ItemTag = "COAL", ItemName = "Coal", Amount = 64, PricePerUnit = 2, Created = switched };
        var sell = new Offer { ItemTag = "COAL", ItemName = "Coal", Amount = 32, PricePerUnit = 3, IsSell = true, Created = switched };
        currentState.BazaarOffers.Add(buy);
        currentState.BazaarOffers.Add(sell);
        var lifecycle = new Mock<IBazaarOrderLifecycleProducer>();
        var profit = new Mock<IBazaarProfitTracker>();
        var sync = new Mock<BazaarOrderSync>(new System.Net.Http.HttpClient());
        args.AddService(lifecycle.Object);
        args.AddService(profit.Object);
        args.AddService(sync.Object);
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync("Coal", null, 0, default))
            .ReturnsAsync(new List<Items.Client.Model.SearchResult> { new() { Tag = "COAL" } });

        await listener.Process(args);

        var transactions = transactionService.Invocations.SelectMany(i => (Transaction[])i.Arguments[0]).ToList();
        const long coins = TradeDetect.IdForCoins;
        Assert.That(transactions.Select(t => (t.Type, t.ItemId, t.Amount)), Is.EquivalentTo(new[]
        {
            (Transaction.TransactionType.BazaarListSell, coins, 21826380L),
            (Transaction.TransactionType.BazaarListSell, 5L, 32L),
            (Transaction.TransactionType.BazaarListBuy, coins, 1280L),
            (Transaction.TransactionType.BazaarListBuy, 5L, 32L),
            (Transaction.TransactionType.BazaarListBuy, 5L, 16L),
            (Transaction.TransactionType.BazaarListBuy, coins, 240L),
            (Transaction.TransactionType.BazaarBuy, 5L, 64L),
            (Transaction.TransactionType.BazaarSell, coins, 3200L),
            (Transaction.TransactionType.BazaarSell, 5L, 64L),
            (Transaction.TransactionType.BazaarBuy, coins, 2560L),
        }));
        Assert.That(transactions.All(t => t.TimeStamp == args.msg.ReceivedAt && t.PlayerUuid == currentState.McInfo.Uuid), Is.True);
        Assert.That(currentState.BazaarOffers, Is.EqualTo(new[] { buy, sell }));
        Assert.That(buy.ClaimedAmount, Is.Null);
        Assert.That(sell.ClaimedAmount, Is.Null);
        Assert.That(currentState.BazaarUpdatedAt, Is.EqualTo(default(DateTime)));
        lifecycle.VerifyNoOtherCalls();
        profit.Verify(p => p.RecordBuyOrder(currentState.McInfo.Uuid, "COAL", 16, 320, args.msg.ReceivedAt), Times.Once);
        profit.Verify(p => p.RecordSellOrder(currentState.McInfo.Uuid, "COAL", "Coal", 8, 240, args.msg.ReceivedAt), Times.Once);
        profit.VerifyNoOtherCalls();
        sync.VerifyNoOtherCalls();
        orderBookApi.VerifyNoOtherCalls();
        scheduleApi.VerifyNoOtherCalls();
    }

    [Test]
    public async Task BuyOrderCreateAndFill()
    {
        UpdateArgs args = CreateArgs("[Bazaar] Submitting buy order...",
                    "[Bazaar] Buy Order Setup! 64x Coal for 134.4 coins");
        await listener.Process(args);

        // coins are locked up
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
            t.Type == Transaction.TransactionType.BazaarListSell
            && t.Amount == 1344
            && t.ItemId == TradeDetect.IdForCoins
            )
        ), Times.Once);
        Assert.That(1, Is.EqualTo(currentState.BazaarOffers.Count));
        Assert.That(64, Is.EqualTo(currentState.BazaarOffers[0].Amount));
        Assert.That(134.4 / 64, Is.EqualTo(currentState.BazaarOffers[0].PricePerUnit));

        return;
        await listener.Process(CreateArgs("[Bazaar] Your Buy Order for 64x Coal was filled!"));
        AssertCoalBuy();
        Assert.That(1, Is.EqualTo(currentState.BazaarOffers.Count));
        Assert.That(3, Is.EqualTo(invokeCount));
    }


    [Test]
    public async Task BuyOrderCreateExpensive()
    {
        UpdateArgs args = CreateArgs("[Bazaar] Submitting buy order...",
                    "[Bazaar] Buy Order Setup! 4x Magma Core for 2,182,638 coins.");
        await listener.Process(args);

        // coins are locked up
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
            t.Type == Transaction.TransactionType.BazaarListSell
            && t.Amount == 21826384
            && t.ItemId == TradeDetect.IdForCoins
            )
        ), Times.Once);
        Assert.That(1, Is.EqualTo(currentState.BazaarOffers.Count));
        Assert.That(4, Is.EqualTo(currentState.BazaarOffers[0].Amount));
        Assert.That(545659.6, Is.EqualTo(currentState.BazaarOffers[0].PricePerUnit));
    }

    [Test]
    public async Task SellOrderCreateExpensive()
    {
        UpdateArgs args = CreateArgs("[Bazaar] Submitting buy order...",
                    "[Bazaar] Sell Offer Setup! 64x Agatha's Coupon for 764,796 coins.");
        args.currentState.RecentViews.Enqueue(JsonConvert.DeserializeObject<ChestView>("""
        {"Items":[{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":"§aBuy Order","Tag":"MAGMA_CORE","ExtraAttributes":{},"Enchantments":null,"Color":null,
        "Description":"§8Bazaar\n\n§7Price per unit: §612,085.9 coins\n\n§7Selling: §a64§7x §aAgatha's Coupon\n§7You earn: §6764,796 coins\n\n§bOrders are shared by co-op!\n§8Current tax: 1.1%\n\n§7§eClick to submit order!","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1}
        ],"Name":"Confirm Buy Order","Position":null,"OpenedAt":"2025-08-25T11:44:56.1953913Z"}
        """)!);
        await listener.Process(args);

        // coins are locked up
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
            t.Type == Transaction.TransactionType.BazaarListSell
            && t.Amount == 64
            && t.ItemId == 5
            )
        ), Times.Once);
        Assert.That(1, Is.EqualTo(currentState.BazaarOffers.Count));
        Assert.That(64, Is.EqualTo(currentState.BazaarOffers[0].Amount));
        Assert.That(12085.9, Is.EqualTo(currentState.BazaarOffers[0].PricePerUnit));
    }

    private static ChestView ConfirmView(string viewName, string itemName, string description, string? tag = null)
    {
        var view = new ChestView { Name = viewName };
        for (var i = 0; i < 13; i++)
            view.Items.Add(new Item { ItemName = " ", Description = "", Count = 1 });
        view.Items.Add(new Item { ItemName = itemName, Description = description, Count = 1, Tag = tag });
        return view;
    }

    private const string BadgerPreClickLore = "§8Bazaar\n\n§7Price per unit: §6674,713.6 coins\n\n§7Selling: §a6§7x §9Badger Shard\n§7You earn: §64,002,738 coins\n\n§7§eClick to submit offer!";
    private const string MagmaPreClickLore = "§8Bazaar\n\n§7Price per unit: §6545,659.6 coins\n\n§7Order: §a4§7x §9Magma Core\n§7Total price: §62,182,638 coins\n\n§7§eClick to submit order!";

    [Test]
    public async Task SellOfferSetupUsesPriceFromConfirmViewEvenWhenPostClickViewFollows()
    {
        UpdateArgs args = CreateArgs("[Bazaar] Sell Offer Setup! 6x Badger Shard for 4,002,738 coins.");
        args.currentState.RecentViews.Enqueue(ConfirmView("Confirm Sell Offer", "§aSell Offer", BadgerPreClickLore));
        args.currentState.RecentViews.Enqueue(ConfirmView("Confirm Sell Offer", "§cCancel Sell Offer", ""));
        await listener.Process(args);

        Assert.That(currentState.BazaarOffers.Single().PricePerUnit, Is.EqualTo(674713.6));
        orderBookApi.Verify(o => o.AddOrderAsync(It.Is<Coflnet.Sky.Bazaar.Client.Model.OrderEntry>(e =>
            e.ItemId == "SHARD_BADGER" && e.Amount == 6 && Math.Abs(e.PricePerUnit - 674713.6) < 0.0001), 0, default), Times.Once);
    }

    [Test]
    public async Task BuyOrderSetupUsesPriceFromConfirmViewEvenWhenPostClickViewFollows()
    {
        UpdateArgs args = CreateArgs("[Bazaar] Buy Order Setup! 4x Magma Core for 2,182,638 coins.");
        args.currentState.RecentViews.Enqueue(ConfirmView("Confirm Buy Order", "§aBuy Order", MagmaPreClickLore));
        args.currentState.RecentViews.Enqueue(ConfirmView("Confirm Buy Order", "§cCancel Buy Order", ""));
        await listener.Process(args);

        Assert.That(currentState.BazaarOffers.Single().PricePerUnit, Is.EqualTo(545659.6));
    }

    [Test]
    public async Task StaleConfirmViewOfOtherAmountIsNotUsed()
    {
        UpdateArgs args = CreateArgs("[Bazaar] Sell Offer Setup! 7x Badger Shard for 4,670,000 coins.");
        args.currentState.RecentViews.Enqueue(ConfirmView("Confirm Sell Offer", "§aSell Offer", BadgerPreClickLore));
        await listener.Process(args);

        Assert.That(currentState.BazaarOffers.Single().PricePerUnit, Is.Not.EqualTo(674713.6));
    }

    [Test]
    public async Task ConfirmViewWithDifferentLoreNameIsUsedWhenTagMatchesChatName()
    {
        UpdateArgs args = CreateArgs("[Bazaar] Sell Offer Setup! 6x Badger Shard for 4,002,738 coins.");
        var lore = BadgerPreClickLore.Replace("Badger Shard", "Renamed Badger");
        args.currentState.RecentViews.Enqueue(ConfirmView("Confirm Sell Offer", "§aSell Offer", lore, "SHARD_BADGER"));
        await listener.Process(args);

        Assert.That(currentState.BazaarOffers.Single().PricePerUnit, Is.EqualTo(674713.6));
    }

    [Test]
    public async Task ConfirmViewWithDifferentLoreNameAndTagIsNotUsed()
    {
        UpdateArgs args = CreateArgs("[Bazaar] Sell Offer Setup! 6x Badger Shard for 4,002,738 coins.");
        var lore = BadgerPreClickLore.Replace("Badger Shard", "Renamed Badger");
        args.currentState.RecentViews.Enqueue(ConfirmView("Confirm Sell Offer", "§aSell Offer", lore, "SHARD_OTHER"));
        await listener.Process(args);

        Assert.That(currentState.BazaarOffers.Single().PricePerUnit, Is.Not.EqualTo(674713.6));
    }

    [Test]
    public async Task CheapOrderUsesPriceFromConfirmView()
    {
        UpdateArgs args = CreateArgs("[Bazaar] Buy Order Setup! 10x Enchanted Coal for 45.5 coins.");
        var lore = "§8Bazaar\n\n§7Price per unit: §64.7 coins\n\n§7Order: §a10§7x §aEnchanted Coal\n§7Total price: §647 coins\n\n§7§eClick to submit order!";
        args.currentState.RecentViews.Enqueue(ConfirmView("Confirm Buy Order", "§aBuy Order", lore));
        await listener.Process(args);

        Assert.That(currentState.BazaarOffers.Single().PricePerUnit, Is.EqualTo(4.7));
    }

    [TestCase("674,713.6", 6747136)]
    [TestCase("1,084,165.9", 10841659)]
    [TestCase("12,085.9", 120859)]
    [TestCase("4.35", 44)]
    public void ParseCoinsRoundsToTenths(string input, long expected)
    {
        Assert.That(BazaarOrderListener.ParseCoins(input), Is.EqualTo(expected));
    }

    private void AssertCoalBuy()
    {
        // coins exchanged to item
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
                        t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.RECEIVE)
                        && t.Amount == 64
                        && t.ItemId == 5
                        )
                    ), Times.Once);
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
            t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.REMOVE)
            && t.Amount == 1344
            && t.ItemId == TradeDetect.IdForCoins
            )
        ), Times.Once);
    }
    [TestCase("[Bazaar] Buy Order Setup! 1x Ultimate Wise V for 3,570,083 coins.")]
    [TestCase("[Bazaar] Buy Order Setup! 1x Experience IV for 353,667 coins.")]
    [TestCase("[Bazaar] Buy Order Setup! 1x Experience IV for 353k coins.")]
    [TestCase("[Bazaar] Cancelled! Refunded 3,554,406 coins from cancelling Buy Order!")]
    [TestCase("[Bazaar] Claimed 187x Melon worth 112.2 coins bought for 0.6 each!")]
    // Verbatim production lines that dominated "failed update state on CHAT" errors - GetTagForName's
    // .First() over an empty item-search result threw InvalidOperationException for these (item
    // search doesn't know "Turbo-Cane I"/"Prismarine Crystals"/"Gabagool Distillate" etc). None of
    // these must throw any more - see GetTagForNameReturnsNullInsteadOfThrowing* below for the root
    // cause and ClaimWithUnresolvableItemNameDoesNotThrowAndPreservesEarlierListenerEvidence for the
    // specific uncaught BazaarOrderSync.Claim/ApplyClaim path this came from.
    [TestCase("[Bazaar] Claimed 16x Turbo-Cane I worth 95,747 coins bought for 5,984.2 each!")]
    [TestCase("[Bazaar] Claimed 1,921x Prismarine Crystals worth 1,772,122 coins bought for 922.5 each!")]
    [TestCase("[Bazaar] Claimed 24x Gabagool Distillate worth 507,874 coins bought for 21,161 each!")]
    [TestCase("[Bazaar] Sold 1x Bank I for 1,000 coins!")]
    [TestCase("[Bazaar] Sold 1x Rejuvenate I for 11,006 coins!")]
    public async Task RunParse(string line)
    {
        await listener.Process(CreateArgs(line));
    }

    [Test]
    public async Task GetTagForNameReturnsNullInsteadOfThrowingWhenSearchReturnsNoResults()
    {
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default))
            .ReturnsAsync(new List<Items.Client.Model.SearchResult>());

        string tag = null;
        Assert.DoesNotThrowAsync(async () => tag = await BazaarOrderListener.GetTagForName(args, "Prismarine Crystals"));
        Assert.That(tag, Is.Null);
    }

    [TestCase("Looting VI", "ENCHANTMENT_LOOTING_NEW_6")]
    [TestCase("Looting VII", "ENCHANTMENT_LOOTING_NEW_7")]
    public async Task LootingBooksResolveToCurrentBazaarProducts(string name, string expected)
    {
        var args = CreateArgs();
        Assert.That(await BazaarOrderListener.GetTagForName(args, name), Is.EqualTo(expected));
        itemsApi.Verify(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default), Times.Never);
    }

    [TestCase("Paleontologist I", "Paleontologist I", "ENCHANTMENT_PALEONTOLOGIST_1")]
    [TestCase("Mana Vampire IV", "Vampiric Vitality IV", "ENCHANTMENT_MANA_VAMPIRE_4")]
    [TestCase("Strong Mana IV", "Strong Vitality IV", "ENCHANTMENT_STRONG_MANA_4")]
    public async Task ResolvesNamesPersistedByTheOldBuyMenuParser(string name, string current, string expected)
    {
        var args = CreateArgs();
        var item = new Item
        {
            ItemName = "§a§lBUY " + name,
            Description = "§7Order amount: §a1§7x\n§7Price per unit: §610 coins",
        };
        Assert.That(BazaarListener.ParseOfferFromItem(item).ItemName, Is.EqualTo(current));
        Assert.That(await BazaarOrderListener.GetTagForName(args, name[1..]), Is.EqualTo(expected));
        Assert.That(await BazaarOrderListener.GetTagForName(args, name), Is.EqualTo(expected));
        itemsApi.Verify(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default), Times.Never);
    }

    [TestCase("Vampiric Vitality IV", "ENCHANTMENT_MANA_VAMPIRE", 4)]
    [TestCase("Strong Vitality IV", "ENCHANTMENT_STRONG_MANA", 4)]
    [TestCase("Vampiric Vitality III", "ENCHANTMENT_MANA_VAMPIRE", 3)]
    [TestCase("Strong Vitality III", "ENCHANTMENT_STRONG_MANA", 3)]
    public async Task VitalityBooksResolveExactTierWhenHigherTierRanksFirst(string name, string tag, int tier)
    {
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(name, null, 0, default))
            .ReturnsAsync([new() { Tag = tag + "_5" }, new() { Tag = $"{tag}_{tier}" }]);

        Assert.That(await BazaarOrderListener.GetTagForName(args, name), Is.EqualTo($"{tag}_{tier}"));
    }

    [TestCase("aleontologist I", "Paleontologist I")]
    [TestCase("ana Vampire IV", "Mana Vampire IV")]
    [TestCase("trong Mana IV", "Strong Mana IV")]
    [TestCase("ana Vampire IV", "Vampiric Vitality IV")]
    [TestCase("trong Mana IV", "Strong Vitality IV")]
    [TestCase("ampiric Vitality IV", "Vampiric Vitality IV")]
    [TestCase("trong Vitality IV", "Strong Vitality IV")]
    [TestCase("Mana Vampire IV", "Vampiric Vitality IV")]
    [TestCase("Strong Mana IV", "Strong Vitality IV")]
    [TestCase("Vampiric Vitality III", "Mana Vampire III")]
    [TestCase("Strong Vitality III", "Strong Mana III")]
    public async Task LegacyBuyOrderMatchesFillAndClaim(string savedName, string name)
    {
        // The original MessagePack fields through Customers, with the saved name at key 2.
        var persisted = MessagePackSerializer.Serialize((false, (string?)null, savedName, 1L, 10d, DateTime.UtcNow.AddMinutes(-1), Array.Empty<Fill>()));
        var order = MessagePackSerializer.Deserialize<Offer>(persisted);
        var profile = Guid.NewGuid();
        currentState.InactiveBazaarOrders[profile] = ([order], []);
        var join = CreateArgs("Profile ID: " + profile);
        join.msg.Kind = UpdateMessage.UpdateKind.CHAT;
        await new ProfileSwitchListener().Process(join);
        var menu = new Offer { ItemName = name, Amount = 1, PricePerUnit = 10 };
        var restoredKey = BazaarListener.OrderKey(currentState.BazaarOffers.Single());
        await listener.Process(CreateArgs($"[Bazaar] Your Buy Order for 1x {name} was filled!"));
        var filled = order.FilledAmount;
        await listener.Process(CreateArgs($"[Bazaar] Claimed 1x {name} worth 10 coins bought for 10 each!"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(restoredKey, Is.EqualTo(BazaarListener.OrderKey(menu)));
            Assert.That(filled, Is.EqualTo(1));
            Assert.That(order.ClaimedAmount, Is.EqualTo(1));
            Assert.That(currentState.ClosedBazaarOffers, Does.Contain(order));
        }
    }

    [Test]
    public async Task RepeatedMissingNamesUseTheCachedMiss()
    {
        const string name = "Missing Bazaar product";
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(name, null, 0, default))
            .ReturnsAsync(new List<Items.Client.Model.SearchResult>());

        Assert.That(await BazaarOrderListener.GetTagForName(args, name, allowCachedMiss: true), Is.Null);
        Assert.That(await BazaarOrderListener.GetTagForName(args, name, allowCachedMiss: true), Is.Null);
        itemsApi.Verify(i => i.ItemsSearchTermGetAsync(name, null, 0, default), Times.Once);
        Assert.That(BazaarOrderListener.ItemTagCache.TryGetValue((itemsApi.Object, name), out _), Is.False,
            "An explicit miss must not consume space reserved for resolved tags");
    }

    [Test]
    public async Task UnreadableSearchIsRetriedImmediately()
    {
        var args = CreateArgs();
        itemsApi.SetupSequence(i => i.ItemsSearchTermGetAsync("Coal", null, 0, default))
            .ReturnsAsync((List<Items.Client.Model.SearchResult>?)null)
            .ReturnsAsync([new() { Tag = "COAL" }]);

        Assert.That(await BazaarOrderListener.GetTagForName(args, "Coal"), Is.Null);
        Assert.That(await BazaarOrderListener.GetTagForName(args, "Coal"), Is.EqualTo("COAL"));
    }

    [TestCase(null)]
    [TestCase("ENCHANTED_COAL")]
    public async Task LateSearchCannotOverwriteSuccessfulSearch(string? delayedTag)
    {
        var args = CreateArgs();
        var delayed = new TaskCompletionSource<List<Items.Client.Model.SearchResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        itemsApi.SetupSequence(i => i.ItemsSearchTermGetAsync("Coal", null, 0, default))
            .Returns(delayed.Task)
            .ReturnsAsync([new() { Tag = "COAL", Text = "Coal" }]);

        var first = BazaarOrderListener.GetTagForName(args, "Coal");
        Assert.That(await BazaarOrderListener.GetTagForName(args, "Coal"), Is.EqualTo("COAL"));
        delayed.SetResult(delayedTag == null ? [] : [new() { Tag = delayedTag, Text = "Enchanted Coal" }]);
        Assert.That(await first, Is.EqualTo("COAL"));
        Assert.That(await BazaarOrderListener.GetTagForName(args, "Coal"), Is.EqualTo("COAL"));
        itemsApi.Verify(i => i.ItemsSearchTermGetAsync("Coal", null, 0, default), Times.Exactly(2));
    }

    [TestCase("Coal", "ENCHANTED_COAL", "COAL")]
    [TestCase("Mystery Box III", "ENCHANTMENT_MYSTERY_BOX_3", "MYSTERY_BOX_3")]
    public async Task ExactItemNameWinsOverEarlierSearchResult(string name, string other, string expected)
    {
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(name, null, 0, default))
            .ReturnsAsync([
                new() { Tag = other, Flags = Items.Client.Model.ItemFlags.BAZAAR },
                new() { Tag = expected, Text = name }
            ]);

        Assert.That(await BazaarOrderListener.GetTagForName(args, name), Is.EqualTo(expected));
    }

    [TestCase("Turbo-Cacti I", "ENCHANTMENT_TURBO_CACTUS_1")]
    [TestCase("Turbo-Cocoa I", "ENCHANTMENT_TURBO_COCO_1")]
    [TestCase("Turbo-Mushrooms V", "ENCHANTMENT_TURBO_MUSHROOMS_5")]
    [TestCase("Turbo-Moonflower I", "ENCHANTMENT_TURBO_MOONFLOWER_1")]
    [TestCase("Turbo-Warts II", "ENCHANTMENT_TURBO_WARTS_2")]
    [TestCase("Counter-Strike V", "ENCHANTMENT_COUNTER_STRIKE_5")]
    [TestCase("Triple-Strike V", "ENCHANTMENT_TRIPLE_STRIKE_5")]
    public async Task HyphenatedEnchantBooksResolveWithoutSearch(string name, string expected)
    {
        var args = CreateArgs();
        var tag = await BazaarOrderListener.GetTagForName(args, name);
        Assert.That(tag, Is.EqualTo(expected));
        itemsApi.Verify(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default), Times.Never);
    }

    [Test]
    public async Task NonHyphenatedEnchantStillUsesSearch()
    {
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync("Karma Test I", null, 0, default))
            .ReturnsAsync(new List<Items.Client.Model.SearchResult> {
                new() { Tag = "ENCHANTMENT_KARMA_TEST_4", Text = "Karma Test IV" },
                new() { Tag = "ENCHANTMENT_KARMA_TEST_1", Text = "Karma Test I" } });
        var tag = await BazaarOrderListener.GetTagForName(args, "Karma Test I");
        Assert.That(tag, Is.EqualTo("ENCHANTMENT_KARMA_TEST_1"));
        itemsApi.Verify(i => i.ItemsSearchTermGetAsync("Karma Test I", null, 0, default), Times.Once);
    }

    [Test]
    public async Task GetTagForNameReturnsNullInsteadOfThrowingWhenSearchApiReturnsNull()
    {
        var args = CreateArgs();
        // An unreadable search response must still be safe for the current update.
        string tag = null;
        Assert.DoesNotThrowAsync(async () => tag = await BazaarOrderListener.GetTagForName(args, "Gabagool Distillate"));
        Assert.That(tag, Is.Null);
    }

    [Test]
    public async Task ClaimWithUnresolvableItemNameDoesNotThrowAndPreservesEarlierListenerEvidence()
    {
        // Root cause (production): a partial Bazaar buy-order claim for an item name the search API
        // doesn't resolve reaches BazaarOrderSync.Claim -> GetTagForName from an UNCAUGHT path
        // (ApplyClaim has no try/catch around the Claim() call). GetTagForName used to throw
        // InvalidOperationException there, which aborted the WHOLE state update in
        // PlayerStateBackgroundService.Update - so a PurchaseListener result recorded earlier in the
        // SAME update (already applied to args.currentState by then) was lost too, even though
        // nothing was wrong with it. This line is both: a Bazaar claim for an unresolvable name AND
        // (per PurchaseParser.BazaarBuyRegex) a purchase PurchaseListener records BAZAAR_PURCHASE
        // evidence for - exactly the real production shape.
        var order = new Offer
        {
            ItemName = "Prismarine Crystals", Amount = 32, PricePerUnit = 5984.2, IsSell = false,
            Created = DateTime.UtcNow.AddMinutes(-1)
        };
        currentState.BazaarOffers.Add(order);
        var args = CreateArgs("[Bazaar] Claimed 16x Prismarine Crystals worth 95,747 coins bought for 5,984.2 each!");
        // Real (unmocked) BazaarOrderSync so this actually exercises GetTagForName via Claim, not a
        // no-op mock - itemsApi.ItemsSearchTermGetAsync stays unconfigured (unresolvable name).
        args.AddService(new BazaarOrderSync(new System.Net.Http.HttpClient()));

        // PurchaseListener runs BEFORE BazaarOrderListener in the real pipeline (see
        // PlayerStateBackgroundService's handler registration order) - simulate that ordering.
        await new PurchaseListener().Process(args);
        Assert.That(currentState.ItemsCollectedRecently.GetValueOrDefault(Tasks.PseudoItems.BAZAAR_PURCHASE), Is.EqualTo(95747),
            "sanity check: this line is recognised as a purchase before BazaarOrderListener even runs");

        Assert.DoesNotThrowAsync(async () => await listener.Process(args));

        Assert.That(currentState.ItemsCollectedRecently.GetValueOrDefault(Tasks.PseudoItems.BAZAAR_PURCHASE), Is.EqualTo(95747),
            "PurchaseListener's evidence from earlier in the same update must survive the bazaar tag-resolution failure");
        Assert.That(order.ClaimedAmount, Is.EqualTo(16), "the claim's own bookkeeping still applies even though the order book sync was skipped");
    }

    [Test]
    public void ListenerIsOptionalSoAFailureHereCannotAbortTheWholeStateUpdate()
    {
        // Defense in depth (isolation, matching the existing "optional listener" convention - see
        // RecipeUpdate/PlayerStateBackgroundService.Update): even if some future bug throws here
        // anyway, the state update must still be saved with whatever earlier listeners produced.
        Assert.That(new BazaarOrderListener().Optional, Is.True);
    }

    [Test]
    public async Task ClaimBuyOrderIgnoresNullOfferEntries()
    {
        currentState.BazaarOffers.Add(null!);

        await listener.Process(CreateArgs("[Bazaar] Claimed 187x Melon worth 112.2 coins bought for 0.6 each!"));
    }

    [Test]
    public async Task CancelBuyOrderIgnoresNullOfferEntries()
    {
        currentState.BazaarOffers.Add(null!);

        await listener.Process(CreateArgs("[Bazaar] Cancelled! Refunded 148,877,624 coins from cancelling Buy Order!"));
    }

    [Test]
    public async Task SellOrderCreateAndFill()
    {
        UpdateArgs args = CreateArgs("[Bazaar] Submitting sell order...",
                    "[Bazaar] Sell Offer Setup! 64x Coal for 208.8 coins.");
        var receivedAt = DateTime.UtcNow.AddHours(-2);
        args.msg.ReceivedAt = receivedAt;
        await listener.Process(args);

        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
                        t.Type == Transaction.TransactionType.BazaarListSell
                        && t.Amount == 64
                        && t.ItemId == 5
                        )
                    ), Times.Once);
        Assert.That(currentState.BazaarOffers.Count, Is.EqualTo(1));
        Assert.That(currentState.BazaarOffers[0].Amount, Is.EqualTo(64));
        Assert.That(currentState.BazaarOffers[0].PricePerUnit, Is.EqualTo(3.3));

        scheduleApi.Verify(s => s.ScheduleUserIdPostAsync("5", receivedAt.AddDays(7), It.Is<MessageContainer>(con =>
            con.Message == "Your bazaar order for Coal expired"
        ), 0, default), Times.Once);
    }

    private void AssertCoalSell()
    {
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction[]>(t =>
                                t.First().Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.REMOVE)
                                && t.First().Amount == 64
                                && t.First().ItemId == 5
                                )
                            ), Times.Once);
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
            t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.RECEIVE)
            && t.Amount == 3037
            && t.ItemId == TradeDetect.IdForCoins
            )
        ), Times.Once);
    }

    [Test]
    public async Task ClaimSellWithNoFill()
    {
        var createTime = DateTime.Now - TimeSpan.FromHours(1);
        currentState.BazaarOffers.Add(new Offer()
        {
            Amount = 64,
            ItemName = "Coal",
            PricePerUnit = 4.8,
            IsSell = true,
            Created = createTime,
        });
        var args = CreateArgs("[Bazaar] Claiming order...",
                "[Bazaar] Claimed 303.7 coins from selling 64x Coal at 4.8 each!");
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default))
            .ReturnsAsync(() => new List<Items.Client.Model.SearchResult>(){new(){
                Tag = "COAL",
                Flags = Items.Client.Model.ItemFlags.BAZAAR
            }});
        await listener.Process(args);

        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
            t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.RECEIVE | Transaction.TransactionType.Move)
            && t.Amount == 3037
            && t.ItemId == TradeDetect.IdForCoins
            )
        ), Times.Once);
        AssertCoalSell();
        Assert.That(3, Is.EqualTo(invokeCount));
        Mock.Get(args.GetService<BazaarOrderSync>()).Verify(s => s.Claim(args,
            It.Is<Offer>(o => o.Created == createTime && o.IsSell && o.FilledAmount == 64 && o.ClaimedAmount == 64), true), Times.Once);
    }
    [Test]
    public async Task InstaBuy()
    {
        await listener.Process(CreateArgs("[Bazaar] Executing instant buy...",
                "[Bazaar] Bought 1,280x Coal for 5,120 coins!"));
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
                    t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.REMOVE)
                    && t.Amount == 51200
                    && t.ItemId == TradeDetect.IdForCoins
                    )
                ), Times.Once);
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
                    t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.RECEIVE)
                    && t.Amount == 1280
                    && t.ItemId == 5
                    )
                ), Times.Once);
        Assert.That(0, Is.EqualTo(currentState.BazaarOffers.Count));
        Assert.That(2, Is.EqualTo(invokeCount));
    }
    [Test]
    public async Task InstaSell()
    {
        await listener.Process(CreateArgs("[Bazaar] Executing instant sell...",
            "[Bazaar] Sold 1,280x Coal for 3,840.2 coins!"));
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
                    t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.REMOVE)
                    && t.Amount == 1280
                    && t.ItemId == 5
                    )
                ), Times.Once);
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
                    t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.RECEIVE)
                    && t.Amount == 38402
                    && t.ItemId == TradeDetect.IdForCoins
                    )
                ), Times.Once);
        Assert.That(0, Is.EqualTo(currentState.BazaarOffers.Count));
        Assert.That(2, Is.EqualTo(invokeCount));
    }
    [Test]
    public async Task CancelOrder()
    {
        currentState.BazaarOffers.Add(new Offer()
        {
            Amount = 926,
            ItemName = "Enchanted End Stone",
            PricePerUnit = 303.7,
            IsSell = true,
            Created = DateTime.Now - TimeSpan.FromHours(1),
        });
        await listener.Process(CreateArgs("[Bazaar] Cancelling order...",
                "[Bazaar] Cancelled! Refunded 926x Enchanted End Stone from cancelling Sell Offer!"));
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
                    t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.Move | Transaction.TransactionType.RECEIVE)
                    && t.Amount == 926
                    && t.ItemId == 5
                    )
                ), Times.Once);
        Assert.That(0, Is.EqualTo(currentState.BazaarOffers.Count));
        transactionService.VerifyAll();
    }

    [Test]
    public async Task CancelBuyOrder()
    {
        currentState.BazaarOffers.Add(new Offer()
        {
            Amount = 64,
            ItemName = "Enchanted End Stone",
            PricePerUnit = 60000,
            IsSell = false,
            Created = DateTime.Now - TimeSpan.FromHours(1),
        });
        await listener.Process(CreateArgs("[Bazaar] Cancelling order...",
                "[Bazaar] Cancelled! Refunded 3,840,000 coins from cancelling Buy Order!"));
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
                    t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.Move | Transaction.TransactionType.RECEIVE)
                    && t.Amount == 38400000
                    && t.ItemId == TradeDetect.IdForCoins
                    )
                ), Times.Once);
        Assert.That(0, Is.EqualTo(currentState.BazaarOffers.Count));
        transactionService.VerifyAll();
    }

    [Test]
    public async Task IgnoresMessage()
    {
        await listener.Process(CreateArgs("[Bazaar] There are no Buy Orders for this product!"));
        Assert.That(0, Is.EqualTo(currentState.BazaarOffers.Count));
        Assert.That(0, Is.EqualTo(invokeCount));
    }

    /// <summary>
    /// Race condition: When claiming a sell order, the BazaarListener may have already
    /// processed a chest update that removed the order from state before the chat message
    /// is processed by BazaarOrderListener.
    /// 
    /// Timeline from logs:
    /// 1. 19:30:16.222 - Chest update with 4 offers (including Coal sell order)
    /// 2. 19:30:17.938 - Chest update with 3 offers (Coal already claimed/removed from GUI)
    /// 3. 19:30:18.168 - Chat: "Claimed 1,548.4 coins from selling 160x Coal at 9.9 each!"
    /// 
    /// The BazaarListener processes the second chest update and removes the Coal order
    /// before BazaarOrderListener can track the claim.
    /// </summary>
    [Test]
    public async Task ClaimSellOrderWhenOrderAlreadyRemovedByChestUpdate()
    {
        // Initially the order exists
        var createTime = DateTime.Now - TimeSpan.FromMinutes(5);
        currentState.BazaarOffers.Add(new Offer()
        {
            Amount = 160,
            ItemName = "Coal",
            PricePerUnit = 9.9,
            IsSell = true,
            Created = createTime,
        });

        // Simulate BazaarListener processing a chest update that no longer contains the order
        // (order was claimed in GUI but chat message not yet processed)
        var bazaarListener = new BazaarListener();
        var chestArgs = CreateArgs();
        chestArgs.msg.Chest = JsonConvert.DeserializeObject<ChestView>("""
        {
            "Name": "Co-op Bazaar Orders",
            "Items": [
                {"ItemName": "§6§lSELL §aAgatha's Coupon", "Tag": "AGATHA_COUPON", "Description": "§8Worth 5M coins\n\n§7Offer amount: §a300§7x\n\n§8Expired!\n\n§7Price per unit: §617,000.0 coins\n\n§7By: §b[MVP§4+§b] Ekwav\n\n§eClick to view options!", "Count": 1},
                {"ItemName": "§aGo Back", "Tag": null, "Description": "§7To Bazaar", "Count": 1}
            ]
        }
        """);
        chestArgs.AddService<ILogger<BazaarListener>>(NullLoggerFactory.Instance.CreateLogger<BazaarListener>());
        await bazaarListener.Process(chestArgs);

        // Order should be removed by BazaarListener (simulating race condition)
        Assert.That(currentState.BazaarOffers.Count, Is.EqualTo(1), "BazaarListener should have updated offers from chest");
        Assert.That(currentState.BazaarOffers.Any(o => o.ItemName == "Coal"), Is.False, "Coal order should be removed");

        // Now process the claim chat message - order is no longer in state
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default))
            .ReturnsAsync(() => new List<Items.Client.Model.SearchResult>(){new(){
                Tag = "COAL",
                Flags = Items.Client.Model.ItemFlags.BAZAAR
            }});
        var claimArgs = CreateArgs("[Bazaar] Claiming order...",
                "[Bazaar] Claimed 1,548.4 coins from selling 160x Coal at 9.9 each!");
        await listener.Process(claimArgs);

        // Should still record the coin transaction even if order not found
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
            t.Type == (Transaction.TransactionType.BAZAAR | Transaction.TransactionType.RECEIVE | Transaction.TransactionType.Move)
            && t.Amount == 15484
            && t.ItemId == TradeDetect.IdForCoins
            )
        ), Times.Once, "Coin transaction should be recorded even when order is missing from state");
    }

    [Test]
    public async Task FilledChatRetainsExactSideUntilClaimed()
    {
        var created = DateTime.UtcNow.AddMinutes(-1);
        currentState.BazaarOffers.Add(new() { ItemName = "Coal", Amount = 64, PricePerUnit = 9.9, Created = created });
        currentState.BazaarOffers.Add(new() { ItemName = "Coal", Amount = 64, IsSell = true, PricePerUnit = 9.9,
            Created = created.AddSeconds(1) });
        var args = CreateArgs("[Bazaar] Your Sell Offer for 64x Coal was filled!");
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default))
            .ReturnsAsync(new List<Items.Client.Model.SearchResult> { new() { Tag = "COAL" } });
        await listener.Process(args);
        Assert.That(currentState.BazaarOffers[0].FilledAmount, Is.Zero);
        Assert.That(currentState.BazaarOffers[1].FilledAmount, Is.EqualTo(64));
        Assert.That(currentState.BazaarUpdatedAt, Is.EqualTo(args.msg.ReceivedAt));
        orderBookApi.Verify(a => a.AddOrderAsync(It.Is<Coflnet.Sky.Bazaar.Client.Model.OrderEntry>(o =>
            o.IsSell == true && o.Filled == 64 && o.Timestamp == created.AddSeconds(1)), 0, default), Times.Once);
        orderBookApi.Verify(a => a.RemoveOrderAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), 0, default), Times.Never);
        args.msg.ChatBatch = new() { "[Bazaar] Claimed 633.6 coins from selling 64x Coal at 9.9 each!" };
        await listener.Process(args);
        Mock.Get(args.GetService<BazaarOrderSync>()).Verify(s => s.Claim(args,
            It.Is<Offer>(o => o.IsSell && o.Created == created.AddSeconds(1)), true), Times.Once);
        Assert.That(currentState.BazaarOffers.Single().IsSell, Is.False);
    }

    [Test]
    public async Task CancellingPartlyFilledBuyOrderRemovesItFromAuthority()
    {
        var created = DateTime.UtcNow.AddMinutes(-1);
        currentState.BazaarOffers.Add(new() { ItemTag = "COAL", ItemName = "Coal", Amount = 64,
            FilledAmount = 32, PricePerUnit = 10, Created = created });
        var args = CreateArgs("[Bazaar] Cancelled! Refunded 320 coins from cancelling Buy Order!");
        await listener.Process(args);
        orderBookApi.Verify(a => a.RemoveOrderAsync("COAL", "5", created, 0, default), Times.Once);
        Assert.That(currentState.BazaarOffers, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PartialClaimRetainsOrderUntilEntireAmountWithdrawn(bool sell)
    {
        var created = DateTime.UtcNow.AddMinutes(-1);
        var order = new Offer { ItemName = "Coal", ItemTag = "COAL", Amount = 1024,
            FilledAmount = 1024, PricePerUnit = 7.1, IsSell = sell, IsExpired = true, Created = created };
        currentState.BazaarOffers.Add(order);
        var message = sell ? "[Bazaar] Claimed 3,635.2 coins from selling 512x Coal at 7.1 each!"
            : "[Bazaar] Claimed 512x Coal worth 3,635.2 coins bought for 7.1 each!";
        var args = CreateArgs(message);
        var sync = new Mock<BazaarOrderSync>(new System.Net.Http.HttpClient());
        args.AddService(sync.Object);
        await listener.Process(args);
        Assert.That(currentState.BazaarOffers.Single(), Is.SameAs(order));
        Assert.That(order.FilledAmount, Is.EqualTo(1024));
        Assert.That(order.ClaimedAmount, Is.EqualTo(512));
        sync.Verify(s => s.Claim(args, order, false), Times.Once);
        orderBookApi.Verify(a => a.RemoveOrderAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), 0, default), Times.Never);
        args.msg.ReceivedAt = args.msg.ReceivedAt.AddSeconds(1);
        await listener.Process(args);
        Assert.That(currentState.BazaarOffers, Is.Empty);
        sync.Verify(s => s.Claim(args, order, true), Times.Once);
        orderBookApi.Verify(a => a.AddOrderAsync(It.IsAny<Coflnet.Sky.Bazaar.Client.Model.OrderEntry>(), 0, default), Times.Never,
            "Withdrawing an old fill must not announce a new completion");
    }

    [Test]
    public async Task LaterChatForAnotherOrderDoesNotDiscardPartialClaim()
    {
        var order = new Offer { ItemName = "Coal", ItemTag = "COAL", Amount = 1024, FilledAmount = 1024, PricePerUnit = 7.1 };
        currentState.BazaarOffers.Add(order);
        var args = CreateArgs("[Bazaar] Claimed 512x Coal worth 3,635.2 coins bought for 7.1 each!");
        var laterChat = args.msg.ReceivedAt.AddSeconds(1);
        currentState.BazaarUpdatedAt = laterChat;
        args.AddService(new Mock<BazaarOrderSync>(new System.Net.Http.HttpClient()).Object);
        await listener.Process(args);
        Assert.That(order.ClaimedAmount, Is.EqualTo(512));
        Assert.That(currentState.BazaarUpdatedAt, Is.EqualTo(laterChat));
    }

    [Test]
    public async Task NewerMenuPreventsLateSetupChatFromDuplicatingOrder()
    {
        currentState.BazaarOffers.Add(new() { ItemName = "Coal", Amount = 64, PricePerUnit = 2.1 });
        var args = CreateArgs("[Bazaar] Buy Order Setup! 64x Coal for 134.4 coins");
        currentState.BazaarObservedAt = args.msg.ReceivedAt.AddSeconds(1);
        await listener.Process(args);
        Assert.That(currentState.BazaarOffers, Has.Count.EqualTo(1));
        orderBookApi.Verify(a => a.AddOrderAsync(It.IsAny<Coflnet.Sky.Bazaar.Client.Model.OrderEntry>(), 0, default), Times.Never);
        transactionService.Verify(t => t.AddTransactions(It.IsAny<Transaction>()), Times.Once);
    }

    [Test]
    public async Task MenuAlreadyIncludingClaimPreventsDoubleSubtraction()
    {
        currentState.BazaarOffers.Add(new() { ItemName = "Coal", Amount = 1024,
            FilledAmount = 1024, ClaimedAmount = 512, PricePerUnit = 7.1 });
        var args = CreateArgs("[Bazaar] Claimed 512x Coal worth 3,635.2 coins bought for 7.1 each!");
        currentState.BazaarObservedAt = args.msg.ReceivedAt.AddSeconds(1);
        await listener.Process(args);
        Assert.That(currentState.BazaarOffers.Single().ClaimedAmount, Is.EqualTo(512));
    }

    [TestCase(-5, false)]
    [TestCase(0, false)]
    [TestCase(5, false)]
    [TestCase(2000, false)]
    [TestCase(5, true)]
    public async Task MenuAndChatForSamePartialClaimOnlyWithdrawOnce(int chatDelayMs, bool repeatMenu)
    {
        var order = new Offer { ItemName = "Gill Membrane", ItemTag = "GILL_MEMBRANE", Amount = 1024,
            FilledAmount = 1024, ClaimedAmount = 512, PricePerUnit = 7.1, IsExpired = true,
            Created = DateTime.UtcNow.AddMinutes(-1) };
        currentState.BazaarOffers.Add(order);
        var args = CreateArgs("[Bazaar] Claiming order...",
            "[Bazaar] Claimed 256x Gill Membrane worth 1,817.6 coins bought for 7.1 each!");
        args.AddService(new Mock<BazaarOrderSync>(new System.Net.Http.HttpClient()).Object);
        var observedAt = args.msg.ReceivedAt;
        args.msg.Chest = new ChestView { Name = "Co-op Bazaar Orders", Items = new() { new() {
            ItemName = "§a§lBUY §aGill Membrane", Tag = "GILL_MEMBRANE",
            Description = "§7Order amount: §a1,024§7x\n§7Filled: §a1k§7/1k §a§l100%!\nExpired!\n§7Price per unit: §67.1 coins\n§aYou have §2256 items §ato claim!"
        } } };
        var menus = new BazaarListener();
        await menus.Process(args);
        if (repeatMenu)
            await menus.Process(args);
        args.msg.ReceivedAt = observedAt.AddMilliseconds(chatDelayMs);
        await listener.Process(args);
        var remaining = currentState.BazaarOffers.Single();
        Assert.That(remaining.Created, Is.EqualTo(order.Created));
        Assert.That(remaining.FilledAmount - remaining.ClaimedAmount, Is.EqualTo(256));
        orderBookApi.Verify(a => a.RemoveOrderAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), 0, default), Times.Never);

        // A second, genuine withdrawal must still consume the remaining items.
        args.msg.ReceivedAt = observedAt.AddSeconds(5);
        await listener.Process(args);
        Assert.That(currentState.BazaarOffers, Is.Empty);
        Mock.Get(args.GetService<BazaarOrderSync>()).Verify(s => s.Claim(args,
            It.Is<Offer>(o => o.Created == order.Created && o.ItemTag == "GILL_MEMBRANE"), true), Times.Once);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task MenuDoesNotReserveClaimsAlreadyReportedInChatOrHistoricalClaims(bool chatFirst)
    {
        var order = new Offer { ItemName = "Coal", ItemTag = "COAL", Amount = 1024,
            FilledAmount = 1024, ClaimedAmount = chatFirst ? 256 : null, PricePerUnit = 7.1,
            Created = DateTime.UtcNow.AddMinutes(-1) };
        currentState.BazaarOffers.Add(order);
        var args = CreateArgs("[Bazaar] Claimed 256x Coal worth 1,817.6 coins bought for 7.1 each!");
        args.AddService(new Mock<BazaarOrderSync>(new System.Net.Http.HttpClient()).Object);
        if (chatFirst)
            await listener.Process(args);
        args.msg.ReceivedAt = args.msg.ReceivedAt.AddMilliseconds(5);
        args.msg.Chest = new ChestView { Name = "Co-op Bazaar Orders", Items = new() { new() {
            ItemName = "§a§lBUY §aCoal", Tag = "COAL",
            Description = "§7Order amount: §a1,024§7x\nFilled: 1k/1k 100%!\n§7Price per unit: §67.1 coins\nYou have 512 items to claim!"
        } } };
        await new BazaarListener().Process(args);
        args.msg.ReceivedAt = args.msg.ReceivedAt.AddSeconds(1);
        await listener.Process(args);
        Assert.That(currentState.BazaarOffers.Single().ClaimedAmount, Is.EqualTo(768));
    }

    [TestCase("Hideonwall Shard", "SHARD_HIDEONWALL")]
    [TestCase("Beetle Shard", "SHARD_CROPEETLE")]
    public async Task ChatUsesCanonicalShardIdWithoutSearch(string name, string expected)
    {
        var args = CreateArgs();
        Assert.That(await BazaarOrderListener.GetTagForName(args, name), Is.EqualTo(expected));
        itemsApi.Verify(a => a.ItemsSearchTermGetAsync(It.IsAny<string>(), 0, default), Times.Never);
    }

    // Regression for https://github.com (Karma I resolved as ENCHANTMENT_KARMA_4): the item search
    // ranks enchant book results by tier (highest first), none of which is an exact `Text` match for
    // the roman-numeral display name, so the old scoring always picked the highest tier available.
    [TestCase("Karma I", "ENCHANTMENT_KARMA_1")]
    [TestCase("Karma IV", "ENCHANTMENT_KARMA_4")]
    public async Task EnchantedBookRomanNumeralPicksMatchingLevelTag(string name, string expected)
    {
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default))
            .ReturnsAsync(() => new List<Items.Client.Model.SearchResult>(){
                new(){ Text = "karma 4 enchant - bazaar", Tag = "ENCHANTMENT_KARMA_4", Flags = Items.Client.Model.ItemFlags.BAZAAR },
                new(){ Text = "karma 3 enchant - bazaar", Tag = "ENCHANTMENT_KARMA_3", Flags = Items.Client.Model.ItemFlags.BAZAAR },
                new(){ Text = "karma 2 enchant - bazaar", Tag = "ENCHANTMENT_KARMA_2", Flags = Items.Client.Model.ItemFlags.BAZAAR },
                new(){ Text = "karma 1 enchant - bazaar", Tag = "ENCHANTMENT_KARMA_1", Flags = Items.Client.Model.ItemFlags.BAZAAR },
            });
        Assert.That(await BazaarOrderListener.GetTagForName(args, name), Is.EqualTo(expected));
    }

    [Test]
    public async Task MultiWordEnchantRomanNumeralPicksMatchingLevelTag()
    {
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default))
            .ReturnsAsync(() => new List<Items.Client.Model.SearchResult>(){
                new(){ Text = "ultimate wise 5 enchant - bazaar", Tag = "ENCHANTMENT_ULTIMATE_WISE_5", Flags = Items.Client.Model.ItemFlags.BAZAAR },
                new(){ Text = "ultimate wise 4 enchant - bazaar", Tag = "ENCHANTMENT_ULTIMATE_WISE_4", Flags = Items.Client.Model.ItemFlags.BAZAAR },
                new(){ Text = "ultimate wise 3 enchant - bazaar", Tag = "ENCHANTMENT_ULTIMATE_WISE_3", Flags = Items.Client.Model.ItemFlags.BAZAAR },
            });
        Assert.That(await BazaarOrderListener.GetTagForName(args, "Ultimate Wise V"), Is.EqualTo("ENCHANTMENT_ULTIMATE_WISE_5"));
    }

    /// <summary>
    /// Regression: ultimate enchantments are named without "Ultimate" in chat, so the candidate ENCHANTMENT_BOBBIN_TIME_3
    /// matched nothing and the ranking picked tier 5. The purchase discount then took the wrong tag off the drops and 26
    /// bought Bobbin' Time III books (1.7B coins) became Helix Honey Lathering loot (production 2026-11-26).
    /// </summary>
    [TestCase("Bobbin' Time III", "ENCHANTMENT_ULTIMATE_BOBBIN_TIME_3")]
    [TestCase("Habanero Tactics IV", "ENCHANTMENT_ULTIMATE_HABANERO_TACTICS_4")]
    public async Task UltimateEnchantWithoutUltimateInItsName_PicksTheUltimateTagOfThatLevel(string name, string expected)
    {
        var args = CreateArgs();
        var baseTag = expected[..^2];
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default))
            .ReturnsAsync(() => Enumerable.Range(1, 5).Reverse().Select(level => new Items.Client.Model.SearchResult
            {
                Text = $"{name} {level} enchant - bazaar", Tag = $"{baseTag}_{level}", Flags = Items.Client.Model.ItemFlags.BAZAAR
            }).ToList());

        Assert.That(await BazaarOrderListener.GetTagForName(args, name), Is.EqualTo(expected));
    }

    [Test]
    public async Task HyphenatedEnchantRomanNumeralPicksMatchingLevelTag()
    {
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default))
            .ReturnsAsync(() => new List<Items.Client.Model.SearchResult>(){
                new(){ Text = "turbo-wheat 2 enchant - bazaar", Tag = "ENCHANTMENT_TURBO_WHEAT_2", Flags = Items.Client.Model.ItemFlags.BAZAAR },
                new(){ Text = "turbo-wheat 1 enchant - bazaar", Tag = "ENCHANTMENT_TURBO_WHEAT_1", Flags = Items.Client.Model.ItemFlags.BAZAAR },
            });
        Assert.That(await BazaarOrderListener.GetTagForName(args, "Turbo-Wheat I"), Is.EqualTo("ENCHANTMENT_TURBO_WHEAT_1"));
    }

    [Test]
    public async Task RomanNumeralSuffixFallsBackToScoringWhenCandidateTagAbsent()
    {
        // "Mystery Box III" isn't an enchanted book; no ENCHANTMENT_MYSTERY_BOX_3 exists in the
        // search results, so the deterministic candidate must be ignored and the normal
        // exact-match/bazaar-flag scoring used instead.
        var args = CreateArgs();
        itemsApi.Setup(i => i.ItemsSearchTermGetAsync(It.IsAny<string>(), null, 0, default))
            .ReturnsAsync(() => new List<Items.Client.Model.SearchResult>(){
                new(){ Text = "Mystery Box III", Tag = "MYSTERY_BOX_3", Flags = Items.Client.Model.ItemFlags.BAZAAR },
            });
        Assert.That(await BazaarOrderListener.GetTagForName(args, "Mystery Box III"), Is.EqualTo("MYSTERY_BOX_3"));
    }

    [Test]
    public async Task InstantBuyRetainsDecimalCoinAmount()
    {
        await listener.Process(CreateArgs("[Bazaar] Bought 1x Coal for 81.9 coins!"));
        transactionService.Verify(t => t.AddTransactions(It.Is<Transaction>(t =>
            t.ItemId == TradeDetect.IdForCoins && t.Amount == 819)), Times.Once);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FinalClaimAfterMenuDisappearancePostsCumulativeEvidenceBeforeDeletion(bool sell)
    {
        var created = DateTime.UtcNow.AddMinutes(-1);
        var order = new Offer { ItemName = "Coal", ItemTag = "COAL", Amount = 64, FilledAmount = 64,
            PricePerUnit = 2.1, IsSell = sell, Created = created };
        currentState.BazaarOffers.Add(order);
        var args = CreateArgs(sell ? "[Bazaar] Claimed 134.4 coins from selling 64x Coal at 2.1 each!"
            : "[Bazaar] Claimed 64x Coal worth 134.4 coins bought for 2.1 each!");
        var claimTime = args.msg.ReceivedAt;
        var closedAt = claimTime.AddSeconds(1);
        args.msg.ReceivedAt = closedAt;
        args.msg.Chest = new() { Name = "Your Bazaar Orders", Items = new() };
        args.AddService<ILogger<BazaarListener>>(NullLogger<BazaarListener>.Instance);
        await new BazaarListener().Process(args);
        Assert.That(currentState.BazaarOffers, Is.Empty);
        Assert.That(currentState.ClosedBazaarOffers.Single().ClaimedAmount, Is.Null);
        args.msg.ReceivedAt = claimTime; // The claim upload arrived after the newer empty menu.
        var calls = new List<Offer>();
        var sync = new Mock<BazaarOrderSync>(new System.Net.Http.HttpClient());
        sync.Setup(s => s.Claim(args, order, true)).Callback(() => {
            Assert.That(order.ClaimedAmount, Is.EqualTo(64));
            Assert.That(order.IsExpired, Is.True);
            calls.Add(order);
        }).Returns(Task.CompletedTask);
        args.AddService(sync.Object);
        await listener.Process(args);
        Assert.That(calls, Is.EqualTo(new[] { order }));
        Assert.That(currentState.ClosedBazaarOffers.Single().ClaimedAmount, Is.EqualTo(64));
        await listener.Process(args); // Replayed final chat cannot withdraw the same order again.
        Assert.That(calls.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task AmbiguousMissingPartialChatDoesNotInventAFinalClaim()
    {
        var order = new Offer { ItemName = "Coal", ItemTag = "COAL", Amount = 64, FilledAmount = 32,
            ClaimedAmount = 16, PendingObservedClaims = 16, PricePerUnit = 2.1, Created = DateTime.UtcNow.AddMinutes(-1) };
        var args = CreateArgs("[Bazaar] Claimed 16x Coal worth 33.6 coins bought for 2.1 each!");
        BazaarListener.RetainClosedOrder(currentState, order, args.msg.ReceivedAt);
        await listener.Process(args);
        // The string cannot distinguish a delayed first claim from an equally sized final claim.
        // Retain the known cumulative quantity rather than falsely completing the order.
        Assert.That(order.ClaimedAmount, Is.EqualTo(16));
        orderBookApi.Verify(a => a.RemoveOrderAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), 0, default), Times.Never);
    }

    [Test]
    public async Task CancelledOrderAtTheSamePriceDoesNotBlockTheRelistedOrdersClaim()
    {
        var cancelled = new Offer { ItemName = "Coal", ItemTag = "COAL", Amount = 64, PricePerUnit = 2.1,
            Created = DateTime.UtcNow.AddMinutes(-5) };
        var relisted = new Offer { ItemName = "Coal", ItemTag = "COAL", Amount = 64, FilledAmount = 64,
            PricePerUnit = 2.1, Created = DateTime.UtcNow.AddMinutes(-2) };
        var args = CreateArgs("[Bazaar] Claimed 64x Coal worth 134.4 coins bought for 2.1 each!");
        BazaarListener.RetainClosedOrder(currentState, cancelled, args.msg.ReceivedAt.AddMinutes(-3));
        currentState.BazaarOffers.Add(relisted);
        await listener.Process(args);
        Assert.That(relisted.ClaimedAmount, Is.EqualTo(64));
        Assert.That(cancelled.ClaimedAmount, Is.Null);
    }

    private MockedUpdateArgs CreateArgs(params string[] msgs)
    {
        var args = new MockedUpdateArgs()
        {
            currentState = currentState,
            msg = new UpdateMessage()
            {
                ChatBatch = msgs.ToList(),
                UserId = "5",
                ReceivedAt = DateTime.UtcNow
            }
        };
        currentState.RecentViews.Enqueue(JsonConvert.DeserializeObject<ChestView>("""
        {"Items":[{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1},
        {"Id":null,"ItemName":"§aBuy Order","Tag":"MAGMA_CORE","ExtraAttributes":{},"Enchantments":null,"Color":null,
        "Description":"§8Bazaar\n\n§7Price per unit: §6545,659.6 coins\n\n§7Order: §a4§7x §9Magma Core\n§7Total price: §62,182,638 coins\n\n§bOrders are shared by co-op!\n\n§7§eClick to submit order!","Count":1},
        {"Id":null,"ItemName":" ","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"","Count":1}
        ],"Name":"Confirm Buy Order","Position":null,"OpenedAt":"2025-08-25T11:44:56.1953913Z"}
        """)!);
        itemsApi = new Mock<IItemsApi>();
        scheduleApi = new Mock<IScheduleApi>();
        orderBookApi = new Mock<IOrderBookApi>();
        itemsApi.Setup(i => i.ItemsSearchTermIdGetAsync(It.IsAny<string>(), 0, default)).ReturnsAsync(5);
        args.AddService<IItemsApi>(itemsApi.Object);
        args.AddService<ITransactionService>(transactionService.Object);
        args.AddService(orderBookApi.Object);
        args.AddService(new Mock<BazaarOrderSync>(new System.Net.Http.HttpClient()).Object);
        args.AddService<ILogger<BazaarOrderListener>>(NullLogger<BazaarOrderListener>.Instance);
        args.AddService<ILogger<BazaarOrderSync>>(NullLogger<BazaarOrderSync>.Instance);
        args.AddService(scheduleApi.Object);

        return args;
    }
}
