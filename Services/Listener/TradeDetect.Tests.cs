using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Castle.Core.Logging;
using Coflnet.Sky.Core;
using Coflnet.Sky.PlayerName.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using Microsoft.Extensions.Configuration;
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

    [NonParallelizable] // swaps the static database connection factory
    [TestCase(1, 2, true, TestName = "ItemIdLookupRecoversOnFirstRetryAndRecordsOnce")]
    [TestCase(2, 3, true, TestName = "ItemIdLookupRecoversOnLastRetryAndRecordsOnce")]
    [TestCase(3, 3, false, TestName = "ItemIdLookupOutagePastRetryWindowSkipsOnlyAffectedTransactions")]
    public async Task FailingItemIdLookupDoesNotFailTheUpdate(int failures, int expectedLookups, bool beefResolved)
    {
        const int beefId = 1234;
        const int knownItemId = 2345;
        var service = new TradeDetect(NullLogger<TradeDetect>.Instance);
        var args = GetUpdateArgs(ChatUpdate);
        var playerUuid = args.currentState.McInfo.Uuid = Guid.NewGuid();
        var otherUuid = Guid.NewGuid();
        var transactionService = new Mock<ITransactionService>();
        var nameService = new Mock<IPlayerNameApi>();
        var tradeService = new Mock<ITradeService>();
        var itemsApi = new Mock<Coflnet.Sky.Items.Client.Api.IItemsApi>();
        var calls = 0;
        itemsApi.Setup(a => a.ItemsSearchTermIdGetAsync("RAW_BEEF", It.IsAny<int>(), default))
            .Returns(() => ++calls <= failures ? throw new InvalidOperationException("database unavailable") : Task.FromResult(beefId));
        var itemDetails = new ItemDetails(itemsApi.Object);
        itemDetails.TagLookup["OTHER_ITEM"] = knownItemId;
        var recorded = new List<Transaction>();
        var produced = new List<TradeModel>();
        transactionService.Setup(t => t.AddTransactions(It.IsAny<IEnumerable<Transaction>>()))
            .Callback<IEnumerable<Transaction>>(recorded.AddRange).Returns(Task.CompletedTask);
        nameService.Setup(s => s.PlayerNameUuidNameGetAsync(It.IsAny<string>(), 0, default)).ReturnsAsync(otherUuid.ToString());
        tradeService.Setup(s => s.ProduceTrade(Capture.In(produced))).Returns(Task.CompletedTask);
        args.AddService(transactionService.Object);
        args.AddService(nameService.Object);
        args.AddService(tradeService.Object);
        args.AddService(itemDetails);
        args.AddService<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["UPDATE_RETRY_DELAYS_MS"] = "0,0" }).Build());
        var inventory = JsonConvert.DeserializeObject<UpdateMessage>(Inventory)!.Chest!;
        inventory.Items[1] = new Models.Item { ItemName = "Other item", Tag = "OTHER_ITEM", Count = 2 };
        args.currentState.RecentViews.Enqueue(inventory);

        // the lookup falls back to the database when the items api fails: fail that without any connection
        var originalFactory = HypixelContext.ConnectionFactory;
        var databaseFallbacks = 0;
        HypixelContext.ConnectionFactory = _ =>
        {
            databaseFallbacks++;
            throw new InvalidOperationException("database unavailable");
        };
        try
        {
            await service.Process(args);
        }
        finally
        {
            HypixelContext.ConnectionFactory = originalFactory;
        }

        Assert.That(calls, Is.EqualTo(expectedLookups), "lookups are bounded by the retry schedule");
        Assert.That(databaseFallbacks, Is.EqualTo(failures));
        var expected = new List<(Guid, long, Transaction.TransactionType, long)>
        {
            (playerUuid, knownItemId, Transaction.TransactionType.TradeGive, 2),
            (otherUuid, knownItemId, Transaction.TransactionType.TradeReceive, 2),
            (playerUuid, TradeDetect.IdForCoins, Transaction.TransactionType.TradeReceive, 20_000),
            (otherUuid, TradeDetect.IdForCoins, Transaction.TransactionType.TradeGive, 20_000)
        };
        if (beefResolved)
        {
            expected.Add((playerUuid, beefId, Transaction.TransactionType.TradeGive, 13));
            expected.Add((otherUuid, beefId, Transaction.TransactionType.TradeReceive, 13));
        }
        Assert.That(recorded.Select(t => (t.PlayerUuid, t.ItemId, t.Type, t.Amount)), Is.EquivalentTo(expected));
        transactionService.Verify(t => t.AddTransactions(It.IsAny<IEnumerable<Transaction>>()), Times.Once);
        Assert.That(produced.Single().Spent.Select(i => i.Tag), Is.EqualTo(new[] { "RAW_BEEF", "OTHER_ITEM" }));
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
