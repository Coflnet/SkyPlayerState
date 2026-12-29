using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Castle.Core.Logging;
using Coflnet.Sky.Core;
using Coflnet.Sky.PlayerName.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class TradeDetectTests
{
    private static string Inventory = """
    {"Kind":2,"ReceivedAt":"2023-11-19T12:34:38.0568064Z","Chest":{"Items":[{"Id":null,"ItemName":"§fRaw Beef","Tag":"RAW_BEEF","ExtraAttributes":{"tier":1},"Enchantments":null,"Color":null,"Description":"§f§lCOMMON","Count":13},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":"§7⇦ Your stuff","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"§7Their stuff ⇨","Count":1},{"Id":null,"ItemName":"§62k coins","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"§7Lump-sum amount\n\n§6Total Coins Offered:\n§72k\n§8(2,000)","Count":1},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":"§7⇦ Your stuff","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"§7Their stuff ⇨","Count":1},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":"§7⇦ Your stuff","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"§7Their stuff ⇨","Count":1},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":"§7⇦ Your stuff","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"§7Their stuff ⇨","Count":1},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":"§6Coins transaction","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"\n§7Daily limit: 10k§7/50M\n\n§eClick to add gold!","Count":1},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":"§aDeal accepted!","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"§7You accepted the trade.\n§7Wait for the other party to\n§7accept.","Count":1},{"Id":null,"ItemName":"§7⇦ Your stuff","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"§7Their stuff ⇨","Count":1},{"Id":null,"ItemName":"§ePending their confirm","Tag":null,"ExtraAttributes":null,"Enchantments":null,"Color":null,"Description":"§7Trading with §7VakarisRu§7§7.\n§7Waiting for them to confirm...","Count":1},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":null,"Tag":null,"ExtraAttributes":null,"Enchantments":{},"Color":null,"Description":null,"Count":0},{"Id":null,"ItemName":"§aSkyBlock Menu §7(Click)","Tag":"SKYBLOCK_MENU","ExtraAttributes":{},"Enchantments":null,"Color":null,"Description":"§7View all of your SkyBlock\n§7progress, including your Skills,\n§7Collections, Recipes, and more!\n\n§eClick to open!","Count":1}],"Name":"You                  VakarisRu"},"ChatBatch":null,"PlayerId":"Ekwav","SessionId":"c6728a74-d31d-48ca-aef4-7c0aad2056cb"}
    """;

    private static string ChatUpdate = """{"Kind":1,"ReceivedAt":"2023-11-19T12:34:39.5832977Z","Chest":null,"ChatBatch":["Trade completed with VakarisRu!"," + 2k coins"," - 13x Raw Beef"],"PlayerId":"Ekwav","SessionId":"KXZ2q2ifkCBlthrFrcdUzg=="}""";

    [Test]
    public async Task TriggersTrades()
    {
        // console logger for ILogger<TradeDetect>
        var logger = LoggerFactory.Create(b => {
            //b.AddConsole();
        }).CreateLogger<TradeDetect>();
        var service = new TradeDetect(logger);
        var inventory = JsonConvert.DeserializeObject<UpdateMessage>(Inventory)!.Chest!;
        var args = GetUpdateArgs(ChatUpdate);
        var transactionService = new Mock<ITransactionService>();
        var nameService = new Mock<IPlayerNameApi>();
        var itemDetails = new ItemDetails(null);
        nameService.Setup(s => s.PlayerNameUuidNameGetAsync(It.IsAny<string>(), 0, default)).ReturnsAsync(Guid.Empty.ToString());
        args.AddService(transactionService.Object);
        args.AddService(nameService.Object);
        args.AddService(itemDetails);
        args.currentState.RecentViews.Enqueue(inventory);
        var beefId = Random.Shared.Next(10, 10000);
        itemDetails.TagLookup["RAW_BEEF"] = beefId;

        await service.Process(args);

        transactionService.Verify(t => t.AddTransactions(It.Is<IEnumerable<Transaction>>(t => 
            t.Count() == 4 
            && t.First().ItemId == beefId
            && t.Last().ItemId == TradeDetect.IdForCoins && t.Last().Amount == 20000
        )), Times.Once);
    }

    [Test]
    [NonParallelizable]
    public async Task UnknownItemKeepsTheRestOfTheTradeWithoutQueryingLegacyDatabase()
    {
        var args = GetUpdateArgs(ChatUpdate);
        var inventory = JsonConvert.DeserializeObject<UpdateMessage>(Inventory)!.Chest!;
        var unknown = inventory.Items[0];
        unknown.Tag = "UNLISTED_ITEM";
        inventory.Items[1] = new Models.Item { ItemName = "Known item", Tag = "KNOWN_ITEM", Count = 2 };
        args.currentState.RecentViews.Enqueue(inventory);
        var playerUuid = args.currentState.McInfo.Uuid = Guid.NewGuid();
        var otherUuid = Guid.NewGuid();
        var itemsApi = new Mock<Coflnet.Sky.Items.Client.Api.IItemsApi>();
        itemsApi.Setup(a => a.ItemsSearchTermIdGetAsync(unknown.Tag, It.IsAny<int>(), default)).ReturnsAsync(0);
        var itemDetails = new ItemDetails(itemsApi.Object);
        itemDetails.TagLookup["KNOWN_ITEM"] = 2345;
        args.AddService(itemDetails);
        var nameService = new Mock<IPlayerNameApi>();
        nameService.Setup(s => s.PlayerNameUuidNameGetAsync("VakarisRu", 0, default)).ReturnsAsync(otherUuid.ToString());
        args.AddService(nameService.Object);
        var stored = new List<Transaction>();
        var transactionService = new Mock<ITransactionService>();
        transactionService.Setup(s => s.AddTransactions(It.IsAny<IEnumerable<Transaction>>()))
            .Callback<IEnumerable<Transaction>>(stored.AddRange).Returns(Task.CompletedTask);
        args.AddService(transactionService.Object);
        var produced = new List<TradeModel>();
        var tradeService = new Mock<ITradeService>();
        tradeService.Setup(s => s.ProduceTrade(Capture.In(produced))).Returns(Task.CompletedTask);
        args.AddService(tradeService.Object);

        var originalFactory = HypixelContext.ConnectionFactory;
        HypixelContext.ConnectionFactory = _ => throw new InvalidOperationException("legacy database unavailable");
        try
        {
            await new TradeDetect(NullLogger<TradeDetect>.Instance).Process(args);
        }
        finally
        {
            HypixelContext.ConnectionFactory = originalFactory;
        }

        Assert.That(stored.Select(t => (t.PlayerUuid, t.ItemId, t.Type, t.Amount)), Is.EquivalentTo(new[]
        {
            (playerUuid, 2345L, Transaction.TransactionType.TradeGive, 2L),
            (otherUuid, 2345L, Transaction.TransactionType.TradeReceive, 2L),
            (playerUuid, (long)TradeDetect.IdForCoins, Transaction.TransactionType.TradeReceive, 20_000L),
            (otherUuid, (long)TradeDetect.IdForCoins, Transaction.TransactionType.TradeGive, 20_000L)
        }));
        Assert.That(produced.Single().Spent, Does.Contain(unknown));
    }

    [Test]
    public async Task StoresExactCoinAmountFromLoreInsteadOfAbbreviatedName()
    {
        var service = new TradeDetect(NullLogger<TradeDetect>.Instance);
        var inventory = JsonConvert.DeserializeObject<UpdateMessage>(Inventory)!.Chest!;
        var coins = inventory.Items.Single(i => i.ItemName == "§62k coins");
        coins.ItemName = "§61.2B coins";
        coins.Description = "§7Lump-sum amount\n\n§6Total Coins Offered:\n§71.2B\n§8(1,152,000,000)";
        var args = GetUpdateArgs(ChatUpdate);
        var transactionService = new Mock<ITransactionService>();
        var nameService = new Mock<IPlayerNameApi>();
        var itemDetails = new ItemDetails(null);
        nameService.Setup(s => s.PlayerNameUuidNameGetAsync(It.IsAny<string>(), 0, default)).ReturnsAsync(Guid.Empty.ToString());
        args.AddService(transactionService.Object);
        args.AddService(nameService.Object);
        args.AddService(itemDetails);
        args.currentState.RecentViews.Enqueue(inventory);
        itemDetails.TagLookup["RAW_BEEF"] = 5;

        await service.Process(args);

        transactionService.Verify(t => t.AddTransactions(It.Is<IEnumerable<Transaction>>(t =>
            t.Where(x => x.ItemId == TradeDetect.IdForCoins).Select(x => x.Amount)
                .SequenceEqual(new[] { 11_520_000_000L, 11_520_000_000L })
        )), Times.Once);
    }

    [TestCase(true, "§8(97,000,000)", "§8(97,000,000)", 970_000_000L)]
    [TestCase(false, "§8(97,000,000)", "§8(97,000,000)", 970_000_000L)]
    [TestCase(true, "", "", 970_000_000L)]
    [TestCase(false, "", "§8(97,000,001)", 970_000_010L)]
    [TestCase(true, null, null, 970_000_000L, TestName = "SumsCoinStackNamesWithoutLore")]
    public async Task StoresOneCoinTransactionPerPlayerForMultipleStacks(bool coinsSpent, string? firstExactLore,
        string? secondExactLore, long expectedAmount)
    {
        var service = new TradeDetect(NullLogger<TradeDetect>.Instance);
        var coinSlot = coinsSpent ? 0 : 5;
        var itemSlot = coinsSpent ? 5 : 0;
        var inventory = new ChestView
        {
            Name = "You                  VakarisRu",
            Items = Enumerable.Range(0, 9).Select(_ => new Models.Item()).ToList()
        };
        const string coinLore = "§7Lump-sum amount\n\n§6Total Coins Offered:\n§797M\n";
        static string? Lore(string? exact) => exact == null ? null : coinLore + exact;
        inventory.Items[coinSlot] = new Models.Item { ItemName = "§664M coins", Description = Lore(firstExactLore), Count = 2 };
        inventory.Items[coinSlot + 1] = new Models.Item { ItemName = "§633M coins", Description = Lore(secondExactLore), Count = 1 };
        inventory.Items[itemSlot] = new Models.Item { ItemName = "§fRaw Beef", Tag = "RAW_BEEF", Id = 5, Count = 13 };
        var args = GetUpdateArgs(ChatUpdate);
        args.msg.ChatBatch = coinsSpent
            ? ["Trade completed with VakarisRu!", " - 97M coins", " + 13x Raw Beef"]
            : ["Trade completed with VakarisRu!", " + 97M coins", " - 13x Raw Beef"];
        args.currentState.RecentViews.Enqueue(inventory);
        var playerUuid = args.currentState.McInfo.Uuid = Guid.NewGuid();
        var otherUuid = Guid.NewGuid();
        var transactionService = new Mock<ITransactionService>();
        var nameService = new Mock<IPlayerNameApi>();
        var tradeService = new Mock<ITradeService>();
        var stored = new List<Transaction>();
        var produced = new List<TradeModel>();
        transactionService.Setup(s => s.AddTransactions(It.IsAny<IEnumerable<Transaction>>()))
            .Callback<IEnumerable<Transaction>>(stored.AddRange).Returns(Task.CompletedTask);
        nameService.Setup(s => s.PlayerNameUuidNameGetAsync("VakarisRu", 0, default)).ReturnsAsync(otherUuid.ToString());
        tradeService.Setup(s => s.ProduceTrade(Capture.In(produced))).Returns(Task.CompletedTask);
        args.AddService(transactionService.Object);
        args.AddService(nameService.Object);
        args.AddService(tradeService.Object);
        args.AddService(new ItemDetails(null));

        await service.Process(args);

        var playerType = coinsSpent ? Transaction.TransactionType.TradeGive : Transaction.TransactionType.TradeReceive;
        var otherType = coinsSpent ? Transaction.TransactionType.TradeReceive : Transaction.TransactionType.TradeGive;
        Assert.That(stored.Where(t => t.ItemId == TradeDetect.IdForCoins).Select(t => (t.PlayerUuid, t.Type, t.Amount)),
            Is.EquivalentTo(new[] { (playerUuid, playerType, expectedAmount), (otherUuid, otherType, expectedAmount) }));
        var trade = produced.Single();
        var rawCoins = coinsSpent ? trade.Spent : trade.Received;
        Assert.That(rawCoins.Select(i => (i.ItemName, i.Description, i.Count)), Is.EqualTo(new[]
        {
            ("§664M coins", Lore(firstExactLore), (int?)2),
            ("§633M coins", Lore(secondExactLore), (int?)1)
        }));
    }

    [TestCase("""["Trade completed with VakarisRu!"," + 110M coins"," - 13x Raw Beef"]""", 1, TestName = "AddsReceivedCoinsFromChatWhenSnapshotPredatesOffer")]
    [TestCase("""["Trade completed with VakarisRu!"," + 110M coins"," - 1x Ancient Maxor's Boots","Trade completed with VakarisRu!"," - 13x Raw Beef"]""", 0, TestName = "IgnoresCoinsOfEarlierTradeInSameChatBatch")]
    public async Task ReconcilesReceivedCoinsWithLatestTradeCompletedChat(string chatBatch, int expectedCoinReceives)
    {
        var service = new TradeDetect(NullLogger<TradeDetect>.Instance);
        var inventory = JsonConvert.DeserializeObject<UpdateMessage>(Inventory)!.Chest!;
        // last snapshot was taken before the other player put their coins in
        inventory.Items[5] = new Models.Item() { Count = 0 };
        var args = GetUpdateArgs("""{"Kind":1,"ReceivedAt":"2023-11-19T12:34:39.5832977Z","Chest":null,"ChatBatch":""" + chatBatch + ""","PlayerId":"Ekwav","SessionId":"KXZ2q2ifkCBlthrFrcdUzg=="}""");
        var transactionService = new Mock<ITransactionService>();
        var nameService = new Mock<IPlayerNameApi>();
        var tradeService = new Mock<ITradeService>();
        var itemDetails = new ItemDetails(null);
        nameService.Setup(s => s.PlayerNameUuidNameGetAsync(It.IsAny<string>(), 0, default)).ReturnsAsync(Guid.Empty.ToString());
        args.AddService(transactionService.Object);
        args.AddService(nameService.Object);
        args.AddService(tradeService.Object);
        args.AddService(itemDetails);
        args.currentState.RecentViews.Enqueue(inventory);
        itemDetails.TagLookup["RAW_BEEF"] = Random.Shared.Next(10, 10000);

        await service.Process(args);

        transactionService.Verify(t => t.AddTransactions(It.Is<IEnumerable<Transaction>>(t =>
            t.Count(c => c.ItemId == TradeDetect.IdForCoins && c.Amount == 1_100_000_000
                && c.Type == (Transaction.TransactionType.TRADE | Transaction.TransactionType.RECEIVE)) == expectedCoinReceives)), Times.Once);
        tradeService.Verify(s => s.ProduceTrade(It.Is<TradeModel>(trade =>
            trade.Received.Count == expectedCoinReceives
            && trade.Received.All(r => r.ItemName == "§6110M coins" && r.Description!.Contains("Total Coins Offered:")))), Times.Once);
    }

    [Test]
    public async Task ExpandsTradePartnerNameFromTabList()
    {
        var logger = NullLogger<TradeDetect>.Instance;
        var service = new TradeDetect(logger);
        var inventory = JsonConvert.DeserializeObject<UpdateMessage>(Inventory)!.Chest!;
        inventory.Name = "You                  AscendantS";
        foreach (var item in inventory.Items.Where(item => item?.Description?.Contains("Trading with ") ?? false))
        {
            item.Description = item.Description!.Replace("VakarisRu", "AscendantS");
        }

        var args = GetUpdateArgs("""{"Kind":1,"ReceivedAt":"2023-11-19T12:34:39.5832977Z","Chest":null,"ChatBatch":[" + 2k coins"," - 13x Raw Beef"],"PlayerId":"Ekwav","SessionId":"KXZ2q2ifkCBlthrFrcdUzg=="}""");
        var transactionService = new Mock<ITransactionService>();
        var nameService = new Mock<IPlayerNameApi>();
        var tradeService = new Mock<ITradeService>();
        var itemDetails = new ItemDetails(null);
        nameService.Setup(s => s.PlayerNameUuidNameGetAsync("AscendantShadow", 0, default)).ReturnsAsync(Guid.Empty.ToString());
        args.AddService(transactionService.Object);
        args.AddService(nameService.Object);
        args.AddService(tradeService.Object);
        args.AddService(itemDetails);
        args.currentState.RecentViews.Enqueue(inventory);
        args.currentState.LastTab = new[]
        {
            "§b[MVP§c+§b] AscendantShadow",
            "§7RandomPlayer"
        };
        itemDetails.TagLookup["RAW_BEEF"] = Random.Shared.Next(10, 10000);

        await service.Process(args);

        nameService.Verify(s => s.PlayerNameUuidNameGetAsync("AscendantShadow", 0, default), Times.Once);
        tradeService.Verify(s => s.ProduceTrade(It.Is<TradeModel>(trade => trade.OtherSide == "AscendantShadow")), Times.Once);
    }

    [TestCase("not_real_e")]
    [TestCase("Player1205")]
    [TestCase("")]
    public async Task NickedOtherSideIsSkippedWithoutErrorLog(string lookupResult)
    {
        var logger = new Mock<ILogger<TradeDetect>>();
        var service = new TradeDetect(logger.Object);
        var args = GetUpdateArgs(ChatUpdate);
        var transactionService = new Mock<ITransactionService>();
        var nameService = new Mock<IPlayerNameApi>();
        var tradeService = new Mock<ITradeService>();
        var itemDetails = new ItemDetails(null);
        nameService.Setup(s => s.PlayerNameUuidNameGetAsync(It.IsAny<string>(), 0, default)).ReturnsAsync(lookupResult);
        args.AddService(transactionService.Object);
        args.AddService(nameService.Object);
        args.AddService(tradeService.Object);
        args.AddService(itemDetails);
        args.currentState.RecentViews.Enqueue(JsonConvert.DeserializeObject<UpdateMessage>(Inventory)!.Chest!);
        itemDetails.TagLookup["RAW_BEEF"] = Random.Shared.Next(10, 10000);

        await service.Process(args);

        // only our own side (item + coins) is stored
        transactionService.Verify(t => t.AddTransactions(It.Is<IEnumerable<Transaction>>(t => t.Count() == 2)), Times.Once);
        logger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
    }

    [TestCase(false, LogLevel.Debug)]
    [TestCase(true, LogLevel.Warning)]
    public async Task MissingTradeViewIsNotAnError(bool completedLine, LogLevel expected)
    {
        var logger = new Mock<ILogger<TradeDetect>>();
        var service = new TradeDetect(logger.Object);
        var chat = completedLine ? ChatUpdate : """{"Kind":1,"Chest":null,"ChatBatch":[" + 5 Foraging XP"],"PlayerId":"Ekwav"}""";
        var args = GetUpdateArgs(chat);
        args.AddService(new ItemDetails(null));

        await service.Process(args);

        logger.Verify(l => l.Log(expected, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        logger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
    }

    [TestCase("97M", 97_000_001L)]
    [TestCase("99,000,002", 99_000_002L)]
    public async Task LogsConfirmedBundleWithExactPaidCoins(string payment, long expectedPaid)
    {
        var (args, inventory) = CreateLowballPurchase();
        inventory.Name = "You                  Vakar";
        args.currentState.LastTab = ["§b[MVP§c+§b] VakarisRu"];
        args.msg.ChatBatch = [
            "Trade completed with SomebodyElse!", " - 1 coins", " + 1x Stone",
            "§6Trade completed with §b[MVP§c+§b] VakarisRu!", $" - §6{payment} coins", " + §f1x Diamond", " + 13x Raw Beef"
        ];
        var logger = new Mock<ILogger<TradeDetect>>();

        await new TradeDetect(logger.Object).Process(args);

        var purchase = PurchaseLogs(logger).Single();
        Assert.That(purchase["Snapshot"], Is.EqualTo("3105D7A8E2C2ABC7EA5B8923"));
        Assert.That(purchase["PaidCoins"], Is.EqualTo(expectedPaid));
        Assert.That(purchase["Items"], Is.EqualTo("""[{"Slot":5,"Tag":"RAW_BEEF","Count":13},{"Slot":15,"Tag":"DIAMOND","Count":1}]"""));
    }

    [Test]
    public async Task SinglePurchaseLinksTheQuoteAndOnlyRecentOffersFromTheSamePartner()
    {
        var (args, view) = CreateLowballPurchase();
        view.Items[15] = new Models.Item();
        args.msg.UserId = "buyer";
        var uuid = args.currentState.McInfo.Uuid = Guid.NewGuid();
        args.msg.ChatBatch = ["Trade completed with VakarisRu!", " - 97M coins", " + 13x Raw Beef"];
        args.currentState.ChatHistory.Enqueue(new() { Content = "From VakarisRu: 88m", Time = args.msg.ReceivedAt.AddMinutes(-3) });
        foreach (var line in new[] { "From VakarisRu: 89m", "Trade completed with Other!", "From Other: 43m",
            "From [VIP] VakarisRu: 100m", "To VakarisRu: 95.5m?", "From VakarisRu: ignore this", "[34] VakarisRu: 97M" })
            args.currentState.ChatHistory.Enqueue(new() { Content = line, Time = args.msg.ReceivedAt.AddSeconds(-1) });
        await new ChatHistoryUpdate().Process(args);
        var publisher = new Mock<Recommendations.Push.IModUserPublisher>();
        publisher.SetupGet(p => p.Enabled).Returns(true);
        var logger = new Mock<ILogger<TradeDetect>>();

        await new TradeDetect(logger.Object, publisher.Object).Process(args);

        Assert.That(PurchaseLogs(logger).Single()["Offers"], Is.EqualTo(
            """[{"Side":"seller","Coins":100000000},{"Side":"buyer","Coins":95500000},{"Side":"seller","Coins":97000000}]"""));
        publisher.Verify(p => p.RequestLowballFeedback("buyer", uuid, "3105D7A8E2C2ABC7EA5B8923", "5", 97_000_001, "Raw Beef"), Times.Once);
    }

    [TestCase("WrongPlayer", 13, "97M", true, 2, false, "Ekwav")]
    [TestCase(null, 13, "97M", true, 2, false, "Ekwav")]
    [TestCase("VakarisRu", 12, "97M", true, 2, false, "Ekwav")]
    [TestCase("VakarisRu", 13, "98M", true, 2, false, "Ekwav")]
    [TestCase("VakarisRu", 13, "97M", false, 2, false, "Ekwav")]
    [TestCase("VakarisRu", 13, "97M", true, 60, false, "Ekwav")]
    [TestCase("VakarisRu", 13, "97M", true, -1, false, "Ekwav")]
    [TestCase("VakarisRu", 13, "97M", true, 2, true, "Ekwav")]
    [TestCase("VakarisRu", 13, "97M", true, 2, false, "Core")]
    public async Task SkipsPurchasesWithInsufficientEvidenceOrTrackingDisabled(string? partner, int beefCount, string payment,
        bool exactLore, int ageSeconds, bool disableTracking, string playerId)
    {
        var (args, inventory) = CreateLowballPurchase();
        args.msg.ChatBatch = ["Trade completed with VakarisRu!", " + 3x Stone",
            partner == null ? "This was unrelated chat" : $"Trade completed with {partner}!",
            $" - {payment} coins", $" + {beefCount}x Raw Beef", " + 1x Diamond"];
        args.msg.PlayerId = playerId;
        args.msg.ReceivedAt = inventory.OpenedAt.AddSeconds(ageSeconds);
        args.currentState.Settings = new StateSettings { DisableTradeTracking = disableTracking };
        if (!exactLore)
            inventory.Items[1].Description = null;
        var logger = new Mock<ILogger<TradeDetect>>();

        await new TradeDetect(logger.Object).Process(args);

        Assert.That(PurchaseLogs(logger), Is.Empty);
    }

    [TestCase(" - 1x Diamond", false)]
    [TestCase(" + 1 coins", false)]
    [TestCase(null, true)]
    public async Task SkipsBarterAndCoinChange(string? extraLine, bool windowBarter)
    {
        var (args, inventory) = CreateLowballPurchase();
        args.msg.ChatBatch = ["Trade completed with VakarisRu!", " - 97M coins", " + 13x Raw Beef", " + 1x Diamond"];
        if (extraLine != null)
            args.msg.ChatBatch.Add(extraLine);
        if (windowBarter)
            inventory.Items[2] = inventory.Items[15];
        var logger = new Mock<ILogger<TradeDetect>>();

        await new TradeDetect(logger.Object).Process(args);

        Assert.That(PurchaseLogs(logger), Is.Empty);
    }

    [TestCase(10, Achievement.LowballsTen)]
    [TestCase(50, Achievement.LowballsFifty)]
    [TestCase(200, Achievement.LowballsTwoHundred)]
    public async Task VerifiedBundleCountsOnceAcrossReloads(int threshold, Achievement award)
    {
        var (args, _) = CreateLowballPurchase();
        args.msg.UserId = "buyer";
        args.currentState.McInfo.Uuid = Guid.NewGuid();
        args.AddService<IAchievementService>(new AchievementService());
        args.currentState.LowballPurchases = Enumerable.Range(1, threshold - 1).Select(i => (long)i).ToHashSet();
        args.msg.ChatBatch = ["Trade completed with VakarisRu!", " - 97M coins", " + 13x Raw Beef", " + 1x Diamond"];
        var detector = new TradeDetect(Mock.Of<ILogger<TradeDetect>>());
        args.currentState.ExtractedInfo.OnAlphaNetwork = true;
        await detector.Process(args);
        Assert.That(args.currentState.UnlockedAchievements, Is.Empty);
        args.currentState.ExtractedInfo.OnAlphaNetwork = false;
        await detector.Process(args);
        var saved = MessagePack.MessagePackSerializer.Serialize(new StateObject(args.currentState));
        args.currentState = MessagePack.MessagePackSerializer.Deserialize<StateObject>(saved);
        await detector.Process(args);
        Assert.That(args.currentState.LowballPurchases, Has.Count.EqualTo(threshold));
        Assert.That(args.currentState.UnlockedAchievements, Does.Contain(award));
    }

    private (MockedUpdateArgs Args, ChestView Inventory) CreateLowballPurchase()
    {
        var args = GetUpdateArgs(ChatUpdate);
        var inventory = new ChestView
        {
            Name = "You                  VakarisRu",
            OpenedAt = JsonConvert.DeserializeObject<UpdateMessage>(Inventory)!.ReceivedAt,
            Items = Enumerable.Range(0, 18).Select(_ => new Models.Item()).ToList()
        };
        inventory.Items[0] = new Models.Item { ItemName = "§664M coins", Count = 2 };
        inventory.Items[1] = new Models.Item { ItemName = "§633M coins", Count = 1,
            Description = "§7Lump-sum amount\n\n§6Total Coins Offered:\n§797M\n§8(97,000,001)" };
        inventory.Items[5] = new Models.Item { ItemName = "§fRaw Beef", Tag = "RAW_BEEF", Count = 13, Id = 13 };
        inventory.Items[15] = new Models.Item { ItemName = "§fDiamond", Tag = "DIAMOND", Count = 1, Id = 15 };
        args.currentState.RecentViews.Enqueue(inventory);
        args.AddService(new Mock<ITransactionService>().Object);
        args.AddService(new Mock<ITradeService>().Object);
        args.AddService(new Mock<IPlayerNameApi>().Object);
        args.AddService(new ItemDetails(null));
        return (args, inventory);
    }

    private static IEnumerable<Dictionary<string, object?>> PurchaseLogs(Mock<ILogger<TradeDetect>> logger)
    {
        return logger.Invocations.Where(call => call.Method.Name == "Log" && call.Arguments[0] is LogLevel.Information)
            .Select(call => ((IEnumerable<KeyValuePair<string, object?>>)call.Arguments[2]!).ToDictionary())
            .Where(state => Equals(state["{OriginalFormat}"], "LowballPurchase {Snapshot} {PaidCoins} {Items} {Offers}"));
    }

    private MockedUpdateArgs GetUpdateArgs(string json)
    {
        var msg = JsonConvert.DeserializeObject<UpdateMessage>(json)!;
        var args = new MockedUpdateArgs()
        {
            currentState = new StateObject()
            {
                RecentViews = new(),
                ChatHistory = new()
            },
            msg = msg
        };
        var stateService = new Mock<IPlayerStateService>();
        args.stateService = stateService.Object;
        return args;
    }
}
