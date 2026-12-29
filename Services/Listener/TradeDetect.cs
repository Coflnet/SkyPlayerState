using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Coflnet.Sky.PlayerName.Client.Api;
using Newtonsoft.Json;
using Coflnet.Sky.PlayerState.Recommendations.Push;

namespace Coflnet.Sky.PlayerState.Services;

public class TradeDetect : UpdateListener
{
    public const int IdForCoins = (int)SpecialTransactionItemIds.Coins;
    private static readonly Regex MinecraftFormattingRegex = new("§.", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex UsernameRegex = new(@"\b[A-Za-z0-9_]{3,16}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CompletedPartner = new(@"^Trade completed with (?:\[[^\]]+\] )?([A-Za-z0-9_]{3,16})[!.]?$");
    private const string ExactCoinNumber = @"(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)";
    private static readonly Regex ExactCoins = new($@"^{ExactCoinNumber}$");
    private static readonly Regex CoinOfferLore = new($@"(?:^|\n)Total Coins Offered:\r?\n([^\r\n]+)\r?\n\(({ExactCoinNumber})\)(?:\r?\n|$)");
    public ILogger<TradeDetect> logger;
    private static CoinParser parser = new();
    private Core.ItemDetails? itemDetails;

    private readonly IModUserPublisher? publisher;

    public TradeDetect(ILogger<TradeDetect> logger, IModUserPublisher? publisher = null)
    {
        this.publisher = publisher;
        this.logger = logger;
    }

    /// <inheritdoc/>
    public override async Task Process(UpdateArgs args)
    {
        if (itemDetails == null)
            itemDetails = args.GetService<Core.ItemDetails>();
        if (args.msg.PlayerId == "Core" || (args.currentState.Settings?.DisableTradeTracking ?? false))
        {
            Logger.LogDebug("trade tracking blocked for {playerId}", args.currentState.PlayerId);
            return;
        }
        if (args.msg.Kind == UpdateMessage.UpdateKind.CHAT)
        {
            var lastMessage = args.msg.ChatBatch?.LastOrDefault();
            if (lastMessage == null)
                return;
            if (!lastMessage.StartsWith(" + ") && !lastMessage.StartsWith(" - "))
                return;

            Logger.LogInformation("trade completed by {playerId}", args.currentState.PlayerId);
            await StoreTrade(args);

            return;
        }
        var chest = args.msg.Chest;
        if (chest?.Name == null || !chest.Name.StartsWith("You                  "))
            return; // not a trade
        var otherSide = ExtractTradePartnerNameFromChest(chest.Name);
        Logger.LogDebug("Got trade menu with {otherSide}", otherSide);
    }

    private async Task StoreTrade(UpdateArgs args)
    {
        var tradeView = args.currentState.RecentViews.Where(t => t.Name?.StartsWith("You    ") ?? false).LastOrDefault();
        if (tradeView == null)
        {
            // expected when the trade window already left the recent views (only the last few are kept) or
            // the chat line was not a trade at all; only a real "Trade completed" line is worth a warning
            var completed = args.msg.ChatBatch?.Any(l => StripMinecraftFormatting(l).StartsWith("Trade completed with ", StringComparison.Ordinal)) ?? false;
            logger.Log(completed ? LogLevel.Warning : LogLevel.Debug,
                "no trade view found for {playerId}, trade completed line present: {completed}", args.currentState.PlayerId, completed);
            return;
        }
        ParseTradeWindow(tradeView, out var spent, out var received);
        var completedLines = GetLatestTradeCompletedLines(args.msg.ChatBatch);
        AddCoinsMissingFromWindow(completedLines, " - ", spent);
        AddCoinsMissingFromWindow(completedLines, " + ", received);
        foreach (var item in spent)
        {
            Logger.LogDebug("sent {itemName}", item.ItemName);
        }
        foreach (var item in received)
        {
            Logger.LogDebug("got {itemName}", item.ItemName);
        }
        var timestamp = DateTime.UtcNow;
        var transactions = new List<Transaction>();
        var playerUuid = args.currentState.McInfo.Uuid;
        transactions.AddRange(CreateSideTransactions(playerUuid, spent, timestamp, Transaction.TransactionType.TradeGive, logItems: true));
        transactions.AddRange(CreateSideTransactions(playerUuid, received, timestamp, Transaction.TransactionType.TradeReceive, logItems: true));

        // other player
        try
        {
            var playerName = ResolveOtherSideName(args, tradeView);
            await AddOtherSideOfTrade(args, spent, received, timestamp, transactions, playerName);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Trying to add other side of trade {tradeName}", tradeView.Name);
        }

        var service = args.GetService<ITransactionService>();
        await service.AddTransactions(transactions.Where(t => t.ItemId > 0).ToList());
        try
        {
            StoreUuidtoItemMapping(service, spent, received);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Trying to store uuid to item mapping");
        }
        try
        {
            var tradeService = args.GetService<ITradeService>();
            var playerName = ResolveOtherSideName(args, tradeView);
            var trademodel = new TradeModel()
            {
                UserId = args.msg.UserId,
                MinecraftUuid = args.currentState.McInfo.Uuid,
                Spent = spent,
                Received = received,
                OtherSide = playerName,
                TimeStamp = timestamp
            };
            await tradeService.ProduceTrade(trademodel);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Producing player trade");
        }

        // Feedback must never cause a retry of the transactions already stored.
        try
        {
            LogLowballPurchase(args, tradeView, completedLines, spent, received);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Failed to record lowball purchase");
        }
    }

    private void LogLowballPurchase(UpdateArgs args, ChestView tradeView, List<string> completedLines, List<Item> spent, List<Item> received)
    {
        var age = args.msg.ReceivedAt - tradeView.OpenedAt;
        if (tradeView.OpenedAt == default || age < TimeSpan.Zero || age > TimeSpan.FromSeconds(30)
            || StateObject.IsAnonymous(args.msg.PlayerId) || received.Count == 0
            || spent.Any(item => !parser.IsCoins(item))
            || received.Any(item => parser.IsCoins(item) || string.IsNullOrWhiteSpace(item.Tag) || item.Count is not > 0))
            return;

        var chatBatch = args.msg.ChatBatch!;
        var headerIndex = chatBatch.Count - completedLines.Count - 1;
        if (headerIndex < 0)
            return;
        var completed = CompletedPartner.Match(StripMinecraftFormatting(chatBatch[headerIndex]).Trim());
        var chestPartner = StripMinecraftFormatting(ExtractTradePartnerNameFromChest(tradeView.Name)).Trim();
        var statusPartner = TryExtractTradePartnerNameFromStatusItem(tradeView);
        var partner = ExpandTradePartnerName(statusPartner ?? chestPartner, args.currentState.LastTab);
        if (!completed.Success || chestPartner.Length == 0 || !partner.StartsWith(chestPartner, StringComparison.OrdinalIgnoreCase)
            || !partner.Equals(completed.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
            return;

        var payments = completedLines.Where(line => line.StartsWith(" - ", StringComparison.Ordinal)).ToList();
        if (payments.Count != 1 || !payments[0].EndsWith(" coins", StringComparison.Ordinal)
            || !TryGetPaidCoins(payments[0][3..^" coins".Length].Trim(), spent, out var paidCoins))
            return;

        var finalItems = completedLines.Where(line => line.StartsWith(" + ", StringComparison.Ordinal)).Select(line => line[3..].Trim());
        var expectedItems = received.Select(item => $"{item.Count}x {StripMinecraftFormatting(item.ItemName).Trim()}");
        if (!finalItems.Order(StringComparer.Ordinal).SequenceEqual(expectedItems.Order(StringComparer.Ordinal)))
            return;

        var items = received.Select(item => new { Slot = tradeView.Items.IndexOf(item), item.Tag, item.Count }).ToArray();
        var snapshot = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{args.msg.PlayerId.ToLowerInvariant()}:{tradeView.OpenedAt.Ticks}")))[..24];
        var offers = NegotiatedPrices(args.currentState.ChatHistory, args.msg.ReceivedAt, partner);
        logger.LogInformation("LowballPurchase {Snapshot} {PaidCoins} {Items} {Offers}", snapshot, paidCoins,
            JsonConvert.SerializeObject(items), JsonConvert.SerializeObject(offers));

        var state = args.currentState;
        if (!IsAlphaNetwork(args) && state.McInfo.Uuid != Guid.Empty && !string.IsNullOrWhiteSpace(args.msg.UserId))
        {
            var purchases = state.LowballPurchases ??= new();
            if (purchases.Count < 200 && purchases.Add(tradeView.OpenedAt.Ticks))
            {
                var milestone = purchases.Count switch
                {
                    10 => Achievement.LowballsTen,
                    50 => Achievement.LowballsFifty,
                    200 => Achievement.LowballsTwoHundred,
                    _ => (Achievement?)null
                };
                if (milestone.HasValue)
                    args.GetService<IAchievementService>().Unlock(state, milestone.Value);
            }
        }

        if (publisher?.Enabled == true && !string.IsNullOrWhiteSpace(args.msg.UserId) && args.currentState.McInfo.Uuid != Guid.Empty)
        {
            var label = received.Count == 1 ? StripMinecraftFormatting(received[0].ItemName) : $"{received.Count} stacks";
            _ = publisher.RequestLowballFeedback(args.msg.UserId, args.currentState.McInfo.Uuid, snapshot,
                string.Join(',', items.Select(i => i.Slot)), paidCoins, label);
        }
    }

    // ChatHistoryUpdate has already appended this batch. Only retain prices, never names or message text.
    private static IEnumerable<object> NegotiatedPrices(Queue<ChatMessage> history, DateTime completedAt, string partner)
    {
        var earliest = completedAt.AddMinutes(-2);
        var lines = history.Reverse()
            .Where(m => m.Time <= completedAt && m.Time >= earliest)
            .Select(m => StripMinecraftFormatting(m.Content))
            .SkipWhile(line => !line.StartsWith("Trade completed with ", StringComparison.Ordinal))
            .Skip(1)
            .TakeWhile(line => !line.StartsWith("Trade completed with ", StringComparison.Ordinal))
            .Reverse();
        foreach (var line in lines)
        {
            var match = Regex.Match(line, @"^(?:(From|To) )?(?:\[[^\]]{1,16}\] ){0,2}([a-zA-Z0-9_]{1,16}): (\d{1,9}(?:\.\d{1,3})?)([kKmMbB])\??$");
            if (!match.Success || !match.Groups[2].Value.Equals(partner, StringComparison.OrdinalIgnoreCase))
                continue;
            var suffix = match.Groups[4].Value.ToUpperInvariant();
            var coins = Core.CoinParser.ParseCoinAmount(match.Groups[3].Value + (suffix == "K" ? "k" : suffix)) / 10;
            if (coins > 0)
                yield return new { Side = match.Groups[1].Value == "To" ? "buyer" : "seller", Coins = coins };
        }
    }

    private static bool TryGetPaidCoins(string amount, List<Item> spent, out long paidCoins)
    {
        if (ExactCoins.IsMatch(amount))
            return long.TryParse(amount, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out paidCoins) && paidCoins > 0;

        // An abbreviated completion amount only confirms the exact lore when both show the same offer total.
        if (!Regex.IsMatch(amount, @"^[0-9]+(?:\.[0-9]+)?[kKmMbB]$"))
        {
            paidCoins = 0;
            return false;
        }
        var offers = spent.Select(item => CoinOfferLore.Match(StripMinecraftFormatting(item.Description)))
            .Where(match => match.Success).ToList();
        paidCoins = 0;
        if (offers.Count == 0 || offers.Any(match => !match.Groups[1].Value.Trim().Equals(amount, StringComparison.OrdinalIgnoreCase))
            || !long.TryParse(offers[0].Groups[2].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out paidCoins))
            return false;
        var expected = paidCoins;
        return expected > 0 && offers.All(match => long.TryParse(match.Groups[2].Value, NumberStyles.AllowThousands,
            CultureInfo.InvariantCulture, out var exact) && exact == expected);
    }

    private string ResolveOtherSideName(UpdateArgs args, ChestView tradeView)
    {
        var candidate = TryExtractTradePartnerNameFromChat(args.msg.ChatBatch)
            ?? TryExtractTradePartnerNameFromStatusItem(tradeView)
            ?? ExtractTradePartnerNameFromChest(tradeView.Name);

        return ExpandTradePartnerName(candidate, args.currentState.LastTab);
    }

    internal static string ExtractTradePartnerNameFromChest(string? chestName)
    {
        if (string.IsNullOrWhiteSpace(chestName))
            return string.Empty;
        if (!chestName.StartsWith("You"))
            return chestName.Trim();

        return chestName.AsSpan(3).TrimStart().ToString().Trim();
    }

    internal static string ExpandTradePartnerName(string? playerName, IEnumerable<string>? tabEntries)
    {
        var cleanedName = StripMinecraftFormatting(playerName).Trim();
        if (string.IsNullOrWhiteSpace(cleanedName) || tabEntries == null)
            return cleanedName;

        var candidates = tabEntries
            .SelectMany(ExtractPlayerNamesFromTabEntry)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var exactMatch = candidates.FirstOrDefault(name => name.Equals(cleanedName, StringComparison.OrdinalIgnoreCase));
        if (exactMatch != null)
            return exactMatch;

        var prefixMatches = candidates
            .Where(name => name.StartsWith(cleanedName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (prefixMatches.Count == 1)
            return prefixMatches[0];

        return cleanedName;
    }

    private static IEnumerable<string> ExtractPlayerNamesFromTabEntry(string? tabEntry)
    {
        if (string.IsNullOrWhiteSpace(tabEntry))
            return Enumerable.Empty<string>();

        var cleanedEntry = StripMinecraftFormatting(tabEntry);
        return UsernameRegex.Matches(cleanedEntry).Select(match => match.Value);
    }

    private static string? TryExtractTradePartnerNameFromChat(IEnumerable<string>? chatBatch)
    {
        if (chatBatch == null)
            return null;

        var completedLine = chatBatch
            .Select(StripMinecraftFormatting)
            .FirstOrDefault(line => line.StartsWith("Trade completed with ", StringComparison.Ordinal));
        if (completedLine == null)
            return null;

        return completedLine["Trade completed with ".Length..].Trim().TrimEnd('!', '.');
    }

    private static string? TryExtractTradePartnerNameFromStatusItem(ChestView tradeView)
    {
        var statusLine = tradeView.Items
            .Where(item => !string.IsNullOrWhiteSpace(item?.Description))
            .SelectMany(item => item!.Description!.Split('\n'))
            .Select(StripMinecraftFormatting)
            .FirstOrDefault(line => line.StartsWith("Trading with ", StringComparison.Ordinal));
        if (statusLine == null)
            return null;

        return statusLine["Trading with ".Length..].Trim().TrimEnd('!', '.');
    }

    private static string StripMinecraftFormatting(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        return MinecraftFormattingRegex.Replace(value, string.Empty);
    }

    public static void ParseTradeWindow(ChestView? tradeView, out List<Item> spent, out List<Item> received)
    {
        spent = new List<Item>();
        received = new List<Item>();
        var index = 0;
        if (tradeView == null)
            return;
        foreach (var item in tradeView.Items)
        {
            var i = index++;
            if (i >= 36 || IsLastItemInWindow(item))
                break;
            if (item == null || item.ItemName == null || item.Tag == null && !parser.IsCoins(item))
                continue;
            var column = i % 9;
            if (column < 4)
                spent.Add(item);
            else if (column > 4)
                received.Add(item);
        }

        static bool IsLastItemInWindow(Item item)
        {
            return item.ItemName != null && (
                item.ItemName.Contains("Deal timer!") || item.ItemName.Contains("Deal!") || item.ItemName.Contains("Deal accepted!") || item.ItemName == "§eNew deal");
        }
    }

    /// <summary>
    /// The trade window snapshot can predate the last offer change (e.g. the other player adding coins
    /// right before both confirmed), while the "Trade completed" chat lists the final coins.
    /// Adds a coin item from the chat line when the window side has none.
    /// </summary>
    internal static void AddCoinsMissingFromWindow(List<string> completedLines, string prefix, List<Item> side)
    {
        if (side.Any(parser.IsCoins))
            return;
        var coinLine = completedLines
            .LastOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal) && line.EndsWith(" coins", StringComparison.Ordinal));
        if (coinLine == null)
            return;
        var amount = coinLine[prefix.Length..^" coins".Length].Trim();
        var coinItem = new Item()
        {
            ItemName = $"§6{amount} coins",
            Description = $"§6Total Coins Offered:\n§7{amount}",
            Count = 1
        };
        if (parser.GetCoinAmount(coinItem) > 0)
            side.Add(coinItem);
    }

    /// <summary>
    /// The trailing " + "/" - " lines of the batch, i.e. the trade that triggered this store, so coins of
    /// an earlier trade in the same batch are never attached to it.
    /// </summary>
    private static List<string> GetLatestTradeCompletedLines(IEnumerable<string>? chatBatch)
    {
        return (chatBatch ?? Enumerable.Empty<string>())
            .Select(StripMinecraftFormatting)
            .Reverse()
            .TakeWhile(line => line.StartsWith(" + ", StringComparison.Ordinal) || line.StartsWith(" - ", StringComparison.Ordinal))
            .ToList();
    }

    private static void StoreUuidtoItemMapping(ITransactionService service, List<Item> spent, List<Item> received)
    {
        var itemUuidAndItemId = spent.Concat(received).Where(i => i.Id > 0).Select(s => (s.ExtraAttributes?.GetValueOrDefault("uuid"), s.Id))
                    .Where(c => c.Item1 != null).Select(c => (Guid.Parse(c.Item1!.ToString()!), c.Id)).ToList();
        service.StoreUuidToItemMapping(itemUuidAndItemId);
    }

    private async Task AddOtherSideOfTrade(UpdateArgs args, List<Item> spent, List<Item> received, DateTime timestamp, List<Transaction> transactions, string playerName)
    {
        var nameService = args.GetService<IPlayerNameApi>();
        var uuidString = await nameService.PlayerNameUuidNameGetAsync(playerName);
        if (!Guid.TryParse(uuidString?.Trim().Trim('"'), out var uuid))
        {
            // nicked/hidden names have no uuid, the other side is simply not tracked
            logger.LogDebug("no uuid for other side of trade {playerName}, got {uuidString}", playerName, uuidString);
            return;
        }
        logger.LogInformation("other side of trade is {playerName} {uuid}", playerName, uuid);
        transactions.AddRange(CreateSideTransactions(uuid, spent, timestamp, Transaction.TransactionType.TradeReceive));
        transactions.AddRange(CreateSideTransactions(uuid, received, timestamp, Transaction.TransactionType.TradeGive));
    }

    private IEnumerable<Transaction> CreateSideTransactions(Guid playerUuid, List<Item> side, DateTime timestamp,
        Transaction.TransactionType type, bool logItems = false)
    {
        var coinsAdded = false;
        foreach (var item in side)
        {
            var itemId = item.Id ?? GetIdForItem(item);
            long amount = item.Count ?? -1;
            if (itemId == IdForCoins)
            {
                if (coinsAdded)
                    continue;
                amount = parser.GetTradeCoinTotal(side.Where(stack => stack.Id is null or IdForCoins));
                coinsAdded = true;
            }
            else if (itemId >= 1_000_000 && itemId < 1_999_999) // special property id
                amount = 0;

            if (logItems)
                logger.LogInformation("Creating transaction for {playerUuid} with {itemName} {itemId} {itemTag}",
                    playerUuid, item.ItemName, item.Id, item.Tag);

            yield return new Transaction
            {
                PlayerUuid = playerUuid,
                Type = type,
                ItemId = itemId,
                TimeStamp = timestamp,
                Amount = amount
            };
        }
    }

    private int GetIdForItem(Item item)
    {
        if (parser.IsCoins(item))
            return IdForCoins;
        return itemDetails!.GetItemIdForTag(item.Tag, forceGet: false);
    }
}
