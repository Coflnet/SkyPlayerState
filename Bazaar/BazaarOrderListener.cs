using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Coflnet.Sky.Items.Client.Api;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Models;
using System.Text.RegularExpressions;
using System.Linq;
using Newtonsoft.Json;
using System.Globalization;
using Coflnet.Sky.EventBroker.Client.Api;
using Coflnet.Sky.Bazaar.Client.Api;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Bazaar;

public class BazaarOrderListener : UpdateListener
{
    /// <summary>
    /// Order tracking only enriches the Bazaar order book/profit history - nothing else in the
    /// player's own state depends on it (unlike, say, the coin/item transactions this listener also
    /// records, which run before any of the order-book logic below runs into trouble). A production
    /// incident showed <see cref="GetTagForName"/> throwing (now fixed - see its docs) for
    /// unresolvable item names, called from the UNCAUGHT <see cref="Bazaar.BazaarOrderSync.Claim"/>
    /// path; because this listener was not optional, that aborted the WHOLE state update, so a
    /// <see cref="PurchaseListener"/> result recorded earlier in the same update was lost too even
    /// though it had already been applied to <c>args.currentState</c>. Marking this optional (the
    /// same isolation <see cref="RecipeUpdate"/> uses) is defense in depth: any future bug here logs
    /// and is skipped instead of taking the rest of the update down with it.
    /// </summary>
    public override bool Optional => true;

    /// <summary>
    /// In-memory cache to bridge the race condition gap between chest GUI updates and chat messages.
    /// Tracks recently flipped orders (item + amount + buy price) for 60 seconds.
    /// When a flip message arrives but the buy order is already removed from state,
    /// we can retrieve the buy price from this cache to create the virtual buy record.
    /// Key: (PlayerUuid, ProfileId, ItemName, Amount)
    /// Value: (BuyPrice, FlipTime)
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, Guid, string, int), (long, DateTime)>
        _recentFlips = new();

    /// <summary>
    /// In-memory cache for item tag lookups to ensure consistency between buy and sell order recording.
    /// The external Items API may return different results on successive calls, causing buy and sell
    /// records to have different tags and fail to match for profit calculation.
    /// This cache ensures we use the same tag for an item within a 2-minute window.
    /// Key: ItemName
    /// Value: (ItemTag, LookupTime)
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string, DateTime)>
        _itemTagCache = new();

    internal bool BeforeProfileSwitch { get; init; }

    public override async Task Process(UpdateArgs args)
    {
        if (args.currentState.Settings?.DisableBazaarTracking == true || IsAlphaNetwork(args))
            return;
        var lines = args.msg.ChatBatch;
        if (lines == null || !lines.Any(l => l.StartsWith("[Bazaar]")))
            return;
        // Fabric batches chat. Finish the previous profile's orders before its ledger is parked.
        var join = lines.FindIndex(l => ProfileSwitchListener.ParseChatProfileName(l) != null || ProfileSwitchListener.ParseProfileId(l) != null);
        if (BeforeProfileSwitch && join <= 0)
            return;
        var end = BeforeProfileSwitch ? join : lines.Count;
        var state = args.currentState;
        var switchedAt = ReceivedAtGuard.LastProfileSwitch(state);
        var (previous, observedAt, since) = state.BazaarProfileBeforeTab;
        var info = state.ExtractedInfo;
        // An explicit join identifies the following lines even if a newer tab arrived first.
        var joinedId = join < 0 ? null : lines.Select(ProfileSwitchListener.ParseProfileId).LastOrDefault(id => id.HasValue);
        var joinedCurrent = join >= 0 && (joinedId.HasValue ? joinedId.Value == info.CurrentProfileId
            : string.Equals(ProfileSwitchListener.ParseChatProfileName(lines[join]), info.CurrentProfileName, StringComparison.OrdinalIgnoreCase));
        // The tab can select B before Fabric sends A's last orders together with B's join.
        // Process those lines on the parked lists without exposing them as B's active ledger.
        if (BeforeProfileSwitch && previous != Guid.Empty && (info.CurrentProfileId == Guid.Empty || joinedCurrent)
            && (args.msg.ReceivedAt - switchedAt).Duration() <= TimeSpan.FromSeconds(5))
        {
            state.InactiveBazaarOrders.TryGetValue(previous, out var parked);
            var prior = new StateObject(state)
            {
                BazaarOffers = parked.Open ?? [], ClosedBazaarOffers = parked.Closed ?? [],
                RecentViews = new(state.RecentViews.Where(v => v.OpenedAt < switchedAt)), BazaarObservedAt = observedAt
            };
            prior.ExtractedInfo.CurrentProfileId = previous;
            prior.DataReceivedAt[ReceivedAtGuard.ProfileSwitch] = since;
            args.currentState = prior;
            try
            {
                await ProcessLines(true);
            }
            finally
            {
                args.currentState = state;
                state.InactiveBazaarOrders[previous] = (prior.BazaarOffers, prior.ClosedBazaarOffers);
            }
            return;
        }
        await ProcessLines(!BeforeProfileSwitch && join >= 0 ? joinedCurrent : args.msg.ReceivedAt >= switchedAt);

        async Task ProcessLines(bool current)
        {
            for (var i = BeforeProfileSwitch ? 0 : join + 1; i < end; i++)
            {
                var item = lines[i];
                if (item.StartsWith("[Bazaar]") && !item.StartsWith("[Bazaar] There are no"))
                    await HandleUpdate(item, args, current);
            }
        }
    }
    /// <summary>
    /// Listing => coins/item locked up (REMOVE)
    /// Filled => coins/item exchanged
    /// Canceled => coins/item unlocked (RECEIVE)
    /// Claimed => coins/item unlocked (RECEIVE)
    /// </summary>
    private static async Task HandleUpdate(string msg, UpdateArgs args, bool isCurrentProfile)
    {
        args.GetService<ILogger<BazaarOrderListener>>().LogDebug("Handling bazaar message: {message}", msg);
        var canUpdateOrders = isCurrentProfile && args.msg.ReceivedAt >= args.currentState.BazaarObservedAt;
        var side = Transaction.TransactionType.BAZAAR;
        var amount = 0;
        var itemName = "";
        long price = 0;
        if (msg.Contains("Buy Order"))
            side |= Transaction.TransactionType.RECEIVE;
        var isSell = msg.Contains("Sell Offer");
        if (isSell)
            side |= Transaction.TransactionType.REMOVE;
        if (msg.Contains("Setup!"))
        {
            side |= Transaction.TransactionType.Move;
            var match = Regex.Match(msg, @"([\d,]+)x\s+(.+?)\s+for\s+([\d\.,kKmM]+)\s+coins", RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogWarning("No setup match found for: {message}", msg);
                return;
            }
            var parts = match.Groups;
            var amountStr = parts[1].Value;
            if (string.IsNullOrWhiteSpace(amountStr))
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogWarning("No amount captured in setup: {message}", msg);
                return;
            }
            amount = ParseInt(amountStr);
            itemName = parts[2].Value;
            price = ParseCoins(parts[3].Value);
            if (isSell)
            {
                price = (long)(price / (1 - 0.01125) - 0.1); // include tax (estimate)
                args.GetService<ILogger<BazaarOrderListener>>().LogDebug("Adjusted price for tax {price} ({perUnit} per unit) for {amount}x {item}", price, (double)price / amount / 10, amount, itemName);
            }
            if (isCurrentProfile)
            {
                // hypixel doesn't display the decimal price anymore, we got to parse it from the item in previous gui
                args.GetService<ILogger<BazaarOrderListener>>().LogDebug("Found from message {price} ({perUnit} per unit) for {amount}x {item}", price, (double)price / amount / 10, amount, itemName);
                var perUnit = await TryGetConfirmedPricePerUnit(args, amount, itemName);
                if (perUnit != null)
                {
                    price = perUnit.Value * amount;
                    args.GetService<ILogger<BazaarOrderListener>>().LogDebug("Found from item {price} ({perUnit} per unit) for {amount}x {item}", price, (double)price / amount / 10, amount, itemName);
                }
                else
                {
                    args.GetService<ILogger<BazaarOrderListener>>().LogWarning("No confirm view price found for {amount}x {item} from {player}, using estimate", amount, itemName, args.msg.PlayerId);
                }
            }
            if (isSell)
                await AddItemTransaction(args, Transaction.TransactionType.BazaarListSell, amount, itemName);
            else
                await AddCoinTransaction(args, Transaction.TransactionType.BazaarListSell, price);

            if (!canUpdateOrders)
                return;
            var order = new Offer()
            {
                Amount = amount,
                ItemName = itemName,
                PricePerUnit = Math.Round((double)price / amount) / 10,
                IsSell = side.HasFlag(Transaction.TransactionType.REMOVE),
                Created = args.msg.ReceivedAt.AddMilliseconds(args.currentState.BazaarOffers.Count(o => o != null && o.Created >= args.msg.ReceivedAt)),
            };
            args.currentState.BazaarOffers.Add(order);
            args.currentState.BazaarUpdatedAt = args.msg.ReceivedAt > args.currentState.BazaarUpdatedAt
                ? args.msg.ReceivedAt : args.currentState.BazaarUpdatedAt;
            if (args.msg.UserId == null)
                return;
            await BazaarOrderLifecycle.EmitResolved(args, order, BazaarOrderLifecycleEvent.SourceChatSetup, BazaarOrderLifecycleEvent.StateOpen);
            await RegisterUserEvents(args, side, amount, itemName, price, order);

            return;
        }
        if (msg.Contains("filled!"))
        {
            if (!canUpdateOrders)
                return;
            var parts = Regex.Match(msg, @"Your .*(Buy Order|Sell Offer) for ([\d,]+)x (.+) was filled!").Groups;
            amount = ParseInt(parts[2].Value);
            itemName = parts[3].Value;
            // find price from order
            var order = args.currentState.BazaarOffers.FirstOrDefault(o => o != null && !o.IsExpired && o.ItemName == itemName && o.Amount == amount && o.IsSell == isSell && o.FilledAmount < o.Amount);
            if (order == null)
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogWarning("No order found for {item} {amount}", itemName, amount);
                return;
            }
            order.Customers.Add(new Fill()
            {
                Amount = amount - order.Customers.Select(c => c.Amount).DefaultIfEmpty(0).Sum(),
                PlayerName = "unknown",
                TimeStamp = args.msg.ReceivedAt,
            });
            order.FilledAmount = order.Amount;
            args.currentState.BazaarUpdatedAt = args.msg.ReceivedAt > args.currentState.BazaarUpdatedAt
                ? args.msg.ReceivedAt : args.currentState.BazaarUpdatedAt;
            await BazaarOrderLifecycle.EmitResolved(args, order, BazaarOrderLifecycleEvent.SourceChatFilled, BazaarOrderLifecycleEvent.StateFilled);
            await ProduceFillEvent(args, itemName, order, remove: false);
            return;
        }
        if (msg.Contains("Cancelled!"))
        {
            if (msg.Contains("coins"))
            {
                var buyParts = Regex.Match(msg, @"Refunded ([.\d,]+) coins from cancelling").Groups;
                price = ParseCoins(buyParts[1].Value);
                var buyOrder = canUpdateOrders ? args.currentState.BazaarOffers.FirstOrDefault(o => o != null && !o.IsSell
                    && (long)(o.PricePerUnit * 10 * (o.Amount - o.FilledAmount)) == price) : null;
                if (buyOrder != null)
                {
                    args.currentState.BazaarOffers.Remove(buyOrder);
                    await RemoveOrderFromBook(args, buyOrder);
                    await BazaarOrderLifecycle.EmitResolved(args, buyOrder, BazaarOrderLifecycleEvent.SourceChatCancelled, BazaarOrderLifecycleEvent.StateCancelled);
                }
                await AddCoinTransaction(args, Transaction.TransactionType.BazaarBuy | Transaction.TransactionType.Move, price);
                return;
            }
            var parts = Regex.Match(msg, @"Refunded ([\d,]+)x (.*) from cancelling").Groups;
            amount = ParseInt(parts[1].Value);
            itemName = parts[2].Value;
            side |= Transaction.TransactionType.Move;
            // invert side
            side ^= Transaction.TransactionType.RECEIVE ^ Transaction.TransactionType.REMOVE;

            var order = canUpdateOrders ? args.currentState.BazaarOffers.FirstOrDefault(o => o != null && o.IsSell
                && o.ItemName == itemName && o.Amount == amount) : null;
            if (order != null)
            {
                args.currentState.BazaarOffers.Remove(order);
                
                await RemoveOrderFromBook(args, order);
                await BazaarOrderLifecycle.EmitResolved(args, order, BazaarOrderLifecycleEvent.SourceChatCancelled, BazaarOrderLifecycleEvent.StateCancelled);
            }
            else if (isCurrentProfile)
                args.GetService<ILogger<BazaarOrderListener>>().LogWarning("No order found for {item} {amount} to cancel {offers}", itemName, amount, JsonConvert.SerializeObject(args.currentState.BazaarOffers));
            await AddItemTransaction(args, side, amount, itemName);
            return;
        }
        if (msg.Contains("Claimed "))
        {
            var isBuy = msg.Contains("bought");
            if (isBuy)
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogDebug("Claimed buy order");
                var parts = Regex.Match(msg, @"Claimed ([.\d,]+)x (.*) worth ([.\d,]+) coins bought for ([.\d,]+) each").Groups;
                amount = ParseInt(parts[1].Value);
                itemName = parts[2].Value;
                price = ParseCoins(parts[3].Value);
                side |= Transaction.TransactionType.RECEIVE;
                var perPrice = ParseCoins(parts[4].Value);
                var perPriceInCoins = perPrice / 10.0; // Convert from tenths to coins for comparison with PricePerUnit
                await AddItemTransaction(args, side | Transaction.TransactionType.Move, amount, itemName);
                await RecordBuyOrderForProfit(args, itemName, amount, price);
                if (!isCurrentProfile)
                    return;
                var order = FindClaim(args, itemName, amount, false, perPriceInCoins);
                
                // Cache this buy order for potential flip (race condition mitigation)
                // Store: PlayerUuid, ProfileId, ItemName, Amount -> (BuyPrice, FillTime)
                var playerUuid = args.currentState.McInfo.Uuid;
                var cacheKey = (playerUuid, args.currentState.ExtractedInfo.CurrentProfileId, itemName, amount);
                _recentFlips[cacheKey] = (price, args.msg.ReceivedAt);
                
                // Cleanup: Remove entries older than 60 seconds (only if cache is getting large)
                if (_recentFlips.Count > 1000)
                {
                    var cutoff = args.msg.ReceivedAt.AddSeconds(-60);
                    var expiredKeys = _recentFlips.Where(kvp => kvp.Value.Item2 < cutoff).Select(kvp => kvp.Key).ToList();
                    foreach (var key in expiredKeys)
                    {
                        _recentFlips.TryRemove(key, out _);
                    }
                }
                
                if (order == null)
                {
                    args.GetService<ILogger<BazaarOrderListener>>().LogWarning("No order found for {item} {amount}", itemName, amount);
                    return;
                }
                await ApplyClaim(args, order, amount);
            }
            else
            {
                var parts = Regex.Match(msg, @"Claimed ([\.\d,]+) coins from (.*) ([\d,]+)x (.*) at ([\d,.]+) each").Groups;
                amount = ParseInt(parts[3].Value);
                itemName = parts[4].Value;
                price = ParseCoins(parts[1].Value);
                side |= Transaction.TransactionType.REMOVE;
                await AddCoinTransaction(args, Transaction.TransactionType.BazaarBuy | Transaction.TransactionType.Move, price);
                await RecordSellOrderForProfit(args, itemName, amount, price);
                if (!isCurrentProfile)
                    return;
                var order = FindClaim(args, itemName, amount, true, ParseCoins(parts[5].Value) / 10.0);
                if (order == null)
                {
                    args.GetService<ILogger<BazaarOrderListener>>().LogWarning("No order found for {item} {amount}", itemName, amount);
                    return;
                }

                await ApplyClaim(args, order, amount);

            }
        }
        if (msg.Contains("Order Flipped!"))
        {
            if (!isCurrentProfile)
                return;

            // Direct order flip: [Bazaar] Order Flipped! 64x Ancient Claw for 16,915 coins of total expected profit.
            // A flip is: Setup Buy -> Flip -> Claim Sell
            // The flip acts as a virtual "Claim Buy" + "Setup Sell", so we need to record the buy order
            // from the original setup so the later sell claim can calculate profit
            //
            // IMPORTANT: The "expected profit" in the flip message is Hypixel's ESTIMATE based on the
            // listed sell price BEFORE tax/fees. The ACTUAL profit calculated when claiming the sell
            // order will be lower due to:
            // - Bazaar sell tax (~1.125%)
            // - Rounding differences
            // - Price changes/slippage between flip and claim
            // - Partial fills at different prices
            //
            // We record the expected profit for logging, but the actual profit saved to the database
            // is calculated from real transaction amounts (sell claim - buy price).
            var parts = Regex.Match(msg, @"Order Flipped! ([\d,]+)x (.*) for ([\d,\.]+) coins of total expected profit").Groups;
            if (parts.Count > 3)
            {
                amount = ParseInt(parts[1].Value);
                itemName = parts[2].Value;
                var expectedProfit = ParseCoins(parts[3].Value);

                // Find the original buy order to get the buy price
                var buyOrder = args.currentState.BazaarOffers
                    .Where(o => o.ItemName == itemName && o.Amount == amount && !o.IsSell)
                    .FirstOrDefault();

                if (buyOrder != null)
                {
                    // Calculate total buy price in tenths of coins
                    var buyPrice = CalculateTotalBuyPrice(buyOrder);

                    // Record the virtual buy order (so sell claim can match against it)
                    await RecordOrderFlipForProfit(args, itemName, amount, buyPrice, expectedProfit);

                    // Remove the buy order and add a sell order (the flip creates a sell order)
                    args.currentState.BazaarOffers.Remove(buyOrder);
                    
                    // Cancel the expiry notification for this buy order
                    await CancelOrderNotification(args, buyOrder);

                    // Add a sell order to state - the sell price can be calculated from buy + expected profit
                    var sellPrice = buyPrice + expectedProfit;
                    var sellOrder = new Offer
                    {
                        Amount = amount,
                        ItemName = itemName,
                        PricePerUnit = Math.Round((double)sellPrice / amount) / 10,
                        IsSell = true,
                        Created = args.msg.ReceivedAt
                    };
                    args.currentState.BazaarOffers.Add(sellOrder);

                    await AddOrderToOrderBook(args, itemName, amount, sellPrice, true);
                    await BazaarOrderLifecycle.EmitResolved(args, sellOrder, BazaarOrderLifecycleEvent.SourceFlipDetected, BazaarOrderLifecycleEvent.StateOpen);

                    args.GetService<ILogger<BazaarOrderListener>>()
                        .LogInformation("Processed flipped order for {user}: {amount}x {item} bought at {buyPrice} for expected profit {expectedProfit}, created sell order at {sellPrice}",
                            args.currentState.McInfo.Name, amount, itemName, buyPrice, expectedProfit, sellPrice);

                    await ProduceFillEvent(args, itemName, buyOrder);
                }
                else
                {
                    // RACE CONDITION: Chest GUI update removed buy order before flip message arrived
                    // We use a three-tier recovery strategy to find the buy price:
                    // 1. Vanishing orders cache (most reliable - captured at exact moment of removal)
                    // 2. Recent chest views (parse previous bazaar screens)
                    // 3. In-memory cache (legacy fallback for recently filled orders)
                    long? totalBuyPriceInTenths = null;
                    var playerUuid = args.currentState.McInfo?.Uuid ?? Guid.Empty;
                    
                    // Strategy 1: Check vanishing orders cache
                    var switched = ReceivedAtGuard.LastProfileSwitch(args.currentState);
                    if (BazaarListener.TryGetVanishingOrder(args.currentState, itemName, amount, switched, out var vanishingPrice))
                    {
                        totalBuyPriceInTenths = vanishingPrice;
                        args.GetService<ILogger<BazaarOrderListener>>().LogInformation("Found vanishing buy order for flip: {amount}x {item} (buy price: {buyPrice} coins)", amount, itemName, vanishingPrice / 10.0);
                    }
                    
                    // Strategy 2: Search through recent chest views for previous bazaar order state
                    if (totalBuyPriceInTenths == null)
                    {
                        var recentBazaarViews = args.currentState.RecentViews
                            .Where(v => v.OpenedAt >= switched && (v.Name == "Your Bazaar Orders" || v.Name == "Co-op Bazaar Orders"))
                            .Take(3)
                            .ToList();
                        
                        foreach (var view in recentBazaarViews)
                        {
                            // Parse offers from the chest view
                            var offersInView = view.Items.Take(45)
                                .Where(item => item?.Description != null && 
                                             item.ItemName != null && 
                                             item.Description.Contains("§7Price per unit: §6") &&
                                             !item.ItemName.Contains("Go Back"))
                                .Select(item => {
                                    try {
                                        return BazaarListener.ParseOfferFromItem(item);
                                    } catch {
                                        return null;
                                    }
                                })
                                .Where(o => o != null)
                                .ToList();
                            
                            // Look for the buy order in this view
                            var foundBuyOrder = offersInView
                                .FirstOrDefault(o => o!.ItemName == itemName && o.Amount == amount && !o.IsSell);
                            
                            if (foundBuyOrder != null)
                            {
                                totalBuyPriceInTenths = CalculateTotalBuyPrice(foundBuyOrder);
                                args.GetService<ILogger<BazaarOrderListener>>().LogInformation("Found buy order for flip in recent view: {amount}x {item} (buy price: {buyPrice} coins)", amount, itemName, totalBuyPriceInTenths.Value / 10.0);
                                break;
                            }
                        }
                    }
                    
                    // Strategy 3: Fallback to in-memory cache for recently filled buy orders
                    if (totalBuyPriceInTenths == null)
                    {
                        var cacheKey = (playerUuid, args.currentState.ExtractedInfo.CurrentProfileId, itemName, amount);
                        if (_recentFlips.TryGetValue(cacheKey, out var cachedData))
                        {
                            var (cachedBuyPrice, fillTime) = cachedData;
                            
                            // Verify the cached data isn't too old (max 60 seconds)
                            if (fillTime >= switched && (args.msg.ReceivedAt - fillTime).TotalSeconds <= 60)
                            {
                                totalBuyPriceInTenths = cachedBuyPrice;
                                args.GetService<ILogger<BazaarOrderListener>>().LogInformation("Found cached buy order for flip: {amount}x {item} (buy price: {buyPrice} coins, filled {secondsAgo}s ago)", amount, itemName, cachedBuyPrice / 10.0, (args.msg.ReceivedAt - fillTime).TotalSeconds);
                                
                                // Clean up cache entry (already used)
                                _recentFlips.TryRemove(cacheKey, out _);
                            }
                            else
                            {
                                args.GetService<ILogger<BazaarOrderListener>>().LogWarning("Cached buy order for {amount}x {item} is too old ({secondsAgo}s), ignoring", amount, itemName, (args.msg.ReceivedAt - fillTime).TotalSeconds);
                            }
                        }
                    }
                    
                    if (totalBuyPriceInTenths != null)
                    {
                        // Record the virtual buy order using the recovered buy price
                        await RecordOrderFlipForProfit(args, itemName, amount, totalBuyPriceInTenths.Value, expectedProfit);
                        
                        // Cancel the expiry notification for this buy order (create a temporary offer for the notification key)
                        var buyOrderForNotification = new Offer
                        {
                            ItemName = itemName,
                            Amount = amount,
                            IsSell = false,
                            PricePerUnit = totalBuyPriceInTenths.Value / amount / 10.0,
                            Created = DateTime.UtcNow // Doesn't matter for notification key
                        };
                        await CancelOrderNotification(args, buyOrderForNotification);

                        // Add sell order to state (same as normal flip)
                        var totalSellPriceInTenths = totalBuyPriceInTenths.Value + expectedProfit;
                        var sellOrder = new Offer
                        {
                            Amount = amount,
                            ItemName = itemName,
                            PricePerUnit = Math.Round((double)totalSellPriceInTenths / amount) / 10,
                            IsSell = true,
                            Created = args.msg.ReceivedAt
                        };
                        args.currentState.BazaarOffers.Add(sellOrder);

                        await AddOrderToOrderBook(args, itemName, amount, totalSellPriceInTenths, true);
                        await BazaarOrderLifecycle.EmitResolved(args, sellOrder, BazaarOrderLifecycleEvent.SourceFlipDetected, BazaarOrderLifecycleEvent.StateOpen);
                        
                        args.GetService<ILogger<BazaarOrderListener>>()
                            .LogInformation("Recovered and processed flipped order for {user}: {amount}x {item} bought at {buyPrice} coins for expected profit {expectedProfit} coins",
                                args.currentState.McInfo?.Name ?? args.currentState.PlayerId, amount, itemName, totalBuyPriceInTenths.Value / 10.0, expectedProfit / 10.0);
                    }
                    else
                    {
                        args.GetService<ILogger<BazaarOrderListener>>().LogWarning("No buy order found for flip: {amount}x {item} in state, vanishing orders, recent views, or cache for {user}", amount, itemName, args.currentState.McInfo?.Name ?? args.currentState.PlayerId);
                        args.GetService<ILogger<BazaarOrderListener>>()
                            .LogWarning("Failed to recover buy price for flip: {amount}x {item} for {user}", amount, itemName, args.currentState.McInfo?.Name ?? args.currentState.PlayerId);
                    }
                }
            }
            return;
        }
        if (msg.StartsWith("[Bazaar] Sold ") || msg.StartsWith("[Bazaar] Bought "))
        {
            var parts = Regex.Match(msg, @"(Sold|Bought) ([\d,]+)x (.*) for ([\d,]+(?:\.\d+)?)").Groups;
            var isSold = parts[1].Value == "Sold";
            amount = ParseInt(parts[2].Value);
            itemName = parts[3].Value;
            price = ParseCoins(parts[4].Value);
            if (isSold)
                side |= Transaction.TransactionType.REMOVE;
            else
                side |= Transaction.TransactionType.RECEIVE;
        }

        if (side == Transaction.TransactionType.BAZAAR)
            return; // no order affecting message
        if (string.IsNullOrEmpty(itemName))
        {
            // A flag (e.g. RECEIVE from a loose "Buy Order" substring match) was set by an
            // informational message like "The Buy Orders for this item changed too much!" but no
            // item was parsed. Not an order affecting message, so nothing to record.
            args.GetService<ILogger<BazaarOrderListener>>().LogDebug("No item name parsed for bazaar message, ignoring: {message}", msg);
            return;
        }
        var itemTransactionTask = AddItemTransaction(args, side, amount, itemName);
        if (price != 0)
        {
            await AddCoinTransaction(args, InvertSide(side), price);
        }
        await itemTransactionTask;

        static async Task AddItemTransaction(UpdateArgs args, Transaction.TransactionType side, int amount, string itemName)
        {
            var itemApi = args.GetService<IItemsApi>();
            var itemId = await itemApi.ItemsSearchTermIdGetAsync(itemName);
            if (itemId <= 0)
            {
                if (ShouldLogUnresolved(itemName))
                    args.GetService<ILogger<BazaarOrderListener>>().LogWarning("Could not resolve bazaar item id for {item}, not stored in the item history", itemName);
                unresolvedItems.Inc();
                // still stored for the player history; the transaction service keeps id <= 0 out of the item table
            }
            var mainTransaction = new Transaction()
            {
                Amount = amount,
                ItemId = itemId,
                PlayerUuid = args.currentState.McInfo.Uuid,
                TimeStamp = args.msg.ReceivedAt,
                Type = side,
            };
            await args.GetService<ITransactionService>().AddTransactions(mainTransaction);
        }
    }

    private static readonly Prometheus.Counter unresolvedItems = Prometheus.Metrics.CreateCounter("sky_playerstate_bazaar_unresolved_item", "Bazaar fills skipped because the item name had no item id");
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> loggedUnresolved = new();

    /// <summary>
    /// True once per item name (bounded to 500 names) so unresolved names don't flood the log.
    /// </summary>
    internal static bool ShouldLogUnresolved(string itemName)
    {
        if (loggedUnresolved.Count >= 500)
            return false;
        return loggedUnresolved.TryAdd(itemName, true);
    }

    private static async Task RegisterUserEvents(UpdateArgs args, Transaction.TransactionType side, int amount, string itemName, long price, Offer order)
    {
        var scheduleTask = Task.Run(async () =>
        {
            var scheduleApi = args.GetService<IScheduleApi>();
            await scheduleApi.ScheduleUserIdPostAsync(args.msg.UserId, args.msg.ReceivedAt + TimeSpan.FromDays(7), new()
            {
                Summary = "Bazaar order expired",
                Message = $"Your bazaar order for {itemName} expired",
                Reference = BazaarListener.OrderKey(order),
                SourceType = "BazaarExpire",
                SourceSubId = itemName
            });
        });

        var orderBookTask = Task.Run(async () =>
        {
            try
            {
                await AddOrderToOrderBook(args, itemName, amount, price, side.HasFlag(Transaction.TransactionType.REMOVE), order.Created);
            }
            catch (Exception e)
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogError(e, "Error adding order to order book");
            }
        });

        await Task.WhenAll(scheduleTask, orderBookTask);
    }

    private static async Task AddOrderToOrderBook(UpdateArgs args, string itemName, int amount, long price, bool isSell, DateTime? created = null)
    {
        try
        {
            if (args.msg.UserId == null || amount == 0)
                return;

            var orderBookApi = args.GetService<IOrderBookApi>();
            string tag = await GetTagForName(args, itemName);
            if (string.IsNullOrWhiteSpace(tag))
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                    "Skipping order book registration for {user}: could not resolve item tag for {item}",
                    args.currentState.McInfo.Name, itemName);
                return;
            }
            await BazaarOrderSync.Retry(() => orderBookApi.AddOrderAsync(new()
            {
                Amount = amount,
                UserId = args.msg.UserId,
                ItemId = tag,
                PricePerUnit = Math.Round((double)price / amount) / 10,
                IsSell = isSell,
                Timestamp = created ?? args.msg.ReceivedAt,
                PlayerName = args.currentState.McInfo.Name
            }), args.GetService<ILogger<BazaarOrderListener>>(), operation: "register", userId: args.msg.UserId, itemTag: tag, created: created ?? args.msg.ReceivedAt);
            args.GetService<ILogger<BazaarOrderListener>>().LogInformation("Added order to order book for {user} {item} {amount} {price}", args.currentState.McInfo.Name, tag, amount, price);
        }
        catch (Exception e)
        {
            args.GetService<ILogger<BazaarOrderListener>>().LogError(e, "Error adding order to order book");
        }
    }

    /// <summary>
    /// Calculates total buy price in tenths of coins from an offer
    /// </summary>
    /// <returns>Total price in tenths of coins (price per unit * amount * 10)</returns>
    private static long CalculateTotalBuyPrice(Offer order)
    {
        return (long)(order.PricePerUnit * order.Amount * 10);
    }

    /// <summary>
    /// Cancels the bazaar expiry notification for an order that was flipped or filled
    /// </summary>
    private static async Task CancelOrderNotification(UpdateArgs args, Offer order)
    {
        try
        {
            if (args.msg.UserId == null)
                return; // Not logged in, no notifications to cancel

            var scheduleApi = args.GetService<IScheduleApi>();
            var orderKey = BazaarListener.OrderKey(order);
            
            // Get all notifications and find the one matching this order
            var notifications = await scheduleApi.ScheduleUserIdGetAsync(args.msg.UserId);
            var orderNotification = notifications.FirstOrDefault(n => 
                n?.Message?.SourceType?.StartsWith("BazaarExpire") == true && 
                n.Message.Reference == orderKey);
            
            if (orderNotification != null)
            {
                await scheduleApi.ScheduleUserIdIdDeleteAsync(args.msg.UserId, orderNotification.Id);
                args.GetService<ILogger<BazaarOrderListener>>()
                    .LogInformation("Cancelled bazaar expiry notification for flipped order: {item} {amount} for {user}",
                        order.ItemName, order.Amount, args.currentState.McInfo?.Name ?? args.currentState.PlayerId);
            }
        }
        catch (Exception e)
        {
            args.GetService<ILogger<BazaarOrderListener>>()
                .LogError(e, "Error cancelling bazaar notification for {item} {amount}", order.ItemName, order.Amount);
        }
    }

    private static Offer FindClaim(UpdateArgs args, string name, int amount, bool sell, double price)
    {
        // A live order wins: a cancelled or unclaimed closed order with the same price must not make relisted orders ambiguous.
        var live = ClaimCandidates(args.currentState.BazaarOffers, name, amount, sell, price).Take(2).ToList();
        if (live.Count > 0)
            return live.Count == 1 ? live[0] : null;
        var closed = ClaimCandidates(args.currentState.ClosedBazaarOffers ?? new(), name, amount, sell, price)
            .Where(o => o.ClosedAt >= args.msg.ReceivedAt.AddDays(-7)
                && !(o.ClaimedAmount > 0 && o.ClaimedAmount >= o.FilledAmount && o.PendingObservedClaims == 0))
            .Take(2).ToList();
        return closed.Count == 1 ? closed[0] : null;
    }

    private static IEnumerable<Offer> ClaimCandidates(IEnumerable<Offer> offers, string name, int amount, bool sell, double price)
        => offers.Where(o => o != null && o.IsSell == sell && o.ItemName == name && o.PricePerUnit == price
            && o.Amount - (o.ClaimedAmount ?? 0) + o.PendingObservedClaims >= amount);

    private static async Task ApplyClaim(UpdateArgs args, Offer order, int amount)
    {
        var observed = Math.Min(order.PendingObservedClaims, amount);
        order.PendingObservedClaims -= observed;
        if (observed > 0)
            args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                "Reconciled Bazaar claim for {UserId}/{ItemTag}: {Observed}/{ClaimAmount} already observed in menu, claimed total {Claimed}",
                args.msg.UserId, order.ItemTag, observed, amount, order.ClaimedAmount);
        // Older chat is covered by the latest menu, but must still consume its credit.
        if (args.msg.ReceivedAt < args.currentState.BazaarObservedAt && !order.ClosedAt.HasValue)
            return;
        amount -= (int)observed;
        if (amount == 0)
            return;
        order.ClaimedAmount = (order.ClaimedAmount ?? 0) + amount;
        order.FilledAmount = Math.Max(order.FilledAmount, order.ClaimedAmount.Value);
        args.currentState.BazaarUpdatedAt = args.msg.ReceivedAt > args.currentState.BazaarUpdatedAt
                ? args.msg.ReceivedAt : args.currentState.BazaarUpdatedAt;
        if (order.ClaimedAmount >= order.Amount || order.ClosedAt.HasValue && order.ClaimedAmount >= order.FilledAmount)
        {
            BazaarListener.RetainClosedOrder(args.currentState, order, args.msg.ReceivedAt);
            // Post the final cumulative quantity before deleting the live order. A missing order is not claim evidence.
            if (!string.IsNullOrEmpty(args.msg.UserId))
                await args.GetService<BazaarOrderSync>().Claim(args, order);
            args.currentState.BazaarOffers.Remove(order);
            await RemoveOrderFromBook(args, order);
            await BazaarOrderLifecycle.EmitResolved(args, order, BazaarOrderLifecycleEvent.SourceChatClaim, BazaarOrderLifecycleEvent.StateClosed);
        }
        else
        {
            if (!string.IsNullOrEmpty(args.msg.UserId))
                await args.GetService<BazaarOrderSync>().Claim(args, order);
            await BazaarOrderLifecycle.EmitResolved(args, order, BazaarOrderLifecycleEvent.SourceChatClaim, BazaarOrderLifecycleEvent.StateClaimed);
        }
        args.GetService<ILogger<BazaarOrderListener>>().LogDebug(
            "Applied Bazaar claim for {UserId}/{ItemTag}: claimed {Claimed}/{Amount}, filled {Filled}, expired {Expired}",
            args.msg.UserId, order.ItemTag, order.ClaimedAmount, order.Amount, order.FilledAmount, order.IsExpired);
    }

    private static async Task RemoveOrderFromBook(UpdateArgs args, Offer order)
    {
        args.currentState.BazaarUpdatedAt = args.msg.ReceivedAt > args.currentState.BazaarUpdatedAt
                ? args.msg.ReceivedAt : args.currentState.BazaarUpdatedAt;
        if (string.IsNullOrEmpty(args.msg.UserId))
            return;
        try
        {
            BazaarListener.RetainClosedOrder(args.currentState, order, args.msg.ReceivedAt);
            var tag = order.ItemTag ?? await GetTagForName(args, order.ItemName);
            if (string.IsNullOrWhiteSpace(tag))
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                    "Skipping order book removal for {user}: could not resolve item tag for {item}",
                    args.currentState.McInfo.Name, order.ItemName);
                return;
            }
            await BazaarOrderSync.Retry(() => args.GetService<IOrderBookApi>().RemoveOrderAsync(tag, args.msg.UserId, order.Created),
                args.GetService<ILogger<BazaarOrderListener>>(), operation: "remove", userId: args.msg.UserId, itemTag: tag, created: order.Created);
        }
        catch (Exception e)
        {
            args.GetService<ILogger<BazaarOrderListener>>().LogError(e, "Error removing cancelled order {item}", order.ItemName);
        }
    }

    private static async Task ProduceFillEvent(UpdateArgs args, string itemName, Offer order, bool remove = true)
    {
        string tag;
        try
        {
            tag = await GetTagForName(args, itemName);
        }
        catch (Exception e)
        {
            args.GetService<ILogger<BazaarOrderListener>>().LogError(e, "Error resolving item tag for filled bazaar order {item}", itemName);
            return;
        }
        if (string.IsNullOrWhiteSpace(tag))
        {
            args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                "Skipping order book update for filled bazaar order: could not resolve item tag for {item}", itemName);
            return;
        }

        try
        {
            var orderApi = args.GetService<IOrderBookApi>();
            await BazaarOrderSync.Retry(() => orderApi.AddOrderAsync(new() {
                ItemId = tag, UserId = args.msg.UserId, PlayerName = args.currentState.McInfo.Name,
                IsSell = order.IsSell, Timestamp = order.Created, Amount = (int)order.Amount,
                Filled = (int)order.Amount, PricePerUnit = order.PricePerUnit
            }), args.GetService<ILogger<BazaarOrderListener>>(), operation: "confirm", userId: args.msg.UserId, itemTag: tag, created: order.Created);
            if (remove)
                await BazaarOrderSync.Retry(() => orderApi.RemoveOrderAsync(tag, args.msg.UserId, order.Created),
                    args.GetService<ILogger<BazaarOrderListener>>(), operation: "remove", userId: args.msg.UserId, itemTag: tag, created: order.Created);
            args.GetService<ILogger<BazaarOrderListener>>().LogInformation("Updated filled order in order book for {user} {item} {amount} {price}", args.currentState.McInfo.Name, tag, order.Amount, order.PricePerUnit);
        }
        catch (Exception e)
        {
            args.GetService<ILogger<BazaarOrderListener>>().LogError(e, "Error removing order from order book");
        }

        try
        {
            await args.GetService<BazaarSignalPublisher>().PublishAsync(new Models.BazaarSignalEvent
            {
                Type = Models.BazaarSignalTypes.OrderFilled,
                ItemTag = tag,
                ItemName = itemName,
                UserId = args.msg.UserId,
                MinecraftUuid = args.currentState.McInfo.Uuid.ToString(),
                MinecraftName = args.currentState.McInfo.Name,
                OrderSide = order.IsSell ? Models.BazaarSignalSides.SellOffer : Models.BazaarSignalSides.BuyOrder,
                Amount = (int)order.Amount,
                PricePerUnit = order.PricePerUnit,
                Timestamp = args.msg.ReceivedAt,
                Source = "SkyUserState"
            });
        }
        catch (Exception e)
        {
            args.GetService<ILogger<BazaarOrderListener>>().LogError(e, "Error publishing bazaar fill signal for {item}", itemName);
        }
    }

    /// <summary>
    /// Resolves a chat/menu item display name to its item tag, or null when the item search knows
    /// no match for it (an enchanted book at a level/variant the search hasn't indexed, a cosmetic
    /// or otherwise unlisted item name, etc - real production examples: "Turbo-Cane I", "Prismarine
    /// Crystals", "Gabagool Distillate"). Used to throw <see cref="InvalidOperationException"/> here
    /// (<c>.First()</c> over an empty search result) which, called from the UNCAUGHT
    /// <see cref="Bazaar.BazaarOrderSync.Claim"/>/<c>ApplyClaim</c> path, aborted the entire state
    /// update - "failed update state on CHAT" was the dominant production error. Every caller must
    /// treat a null return as "skip this claim/registration", not assume a tag - see the call sites
    /// in this file and in <see cref="Bazaar.BazaarOrderSync"/>.
    /// </summary>
    internal static async Task<string> GetTagForName(UpdateArgs args, string itemName)
    {
        // Use the shared special shard mapping before search, matching SkyApi descriptions.
        var plainName = Regex.Replace(itemName, "§.", "");
        if (plainName.EndsWith(" Shard") && Coflnet.Sky.Core.Constants.ShardNames.TryGetValue(plainName[..^6], out var shard))
            return "SHARD_" + shard.ToUpperInvariant();
        // Check cache first - valid for 2 hours
        if (_itemTagCache.TryGetValue(itemName, out var cached))
        {
            var (cachedTag, cachedTime) = cached;
            if (DateTime.UtcNow - cachedTime < TimeSpan.FromHours(2))
            {
                return cachedTag;
            }
            else
            {
                // Cache expired, remove it
                _itemTagCache.TryRemove(itemName, out _);
            }
        }

        // Hyphenated enchanted books ("Turbo-Wheat I", "Counter-Strike V") are not found by the item
        // search at all, so resolve the verified bazaar IDs deterministically instead.
        if (plainName.Contains('-') && GetEnchantTagCandidate(plainName) is { } hyphenCandidate
            && VerifiedHyphenatedEnchantTags.Contains(hyphenCandidate))
        {
            _itemTagCache[itemName] = (hyphenCandidate, DateTime.UtcNow);
            return hyphenCandidate;
        }

        var itemApi = args.GetService<IItemsApi>();
        var searchResult = await itemApi.ItemsSearchTermGetAsync(itemName);
        if (searchResult == null || searchResult.Count == 0)
        {
            // Nothing to resolve to - do not cache a miss (the item catalog can gain the name later)
            // and let the caller decide how to skip gracefully.
            args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                "Could not resolve item tag for bazaar item name {itemName}: item search returned no results", itemName);
            return null;
        }
        // Enchanted book display names use roman numerals (e.g. "Karma I") while the search
        // results are named/ranked by tier with the highest level first (e.g. ENCHANTMENT_KARMA_4
        // before _1), so the generic scoring below would always pick the max tier. If a
        // deterministically built ENCHANTMENT_<NAME>_<level> tag is actually present among the
        // results, prefer it; otherwise fall back to the existing scoring.
        var enchantTagCandidates = GetEnchantTagCandidates(plainName);
        var tag = enchantTagCandidates.Select(candidate => searchResult.FirstOrDefault(
                s => string.Equals(s.Tag, candidate, StringComparison.OrdinalIgnoreCase))?.Tag)
                .FirstOrDefault(t => t != null)
            ?? searchResult.OrderByDescending(s => (itemName.Equals(s.Text ?? "", StringComparison.OrdinalIgnoreCase) ? 2 : 0)
            + (s.Flags.HasValue && s.Flags.Value.HasFlag(Items.Client.Model.ItemFlags.BAZAAR) ? 1 :0)).First().Tag;

        // Cache the result
        _itemTagCache[itemName] = (tag, DateTime.UtcNow);

        return tag;
    }

    /// <summary>Display-name words whose product id differs from the plain uppercased name.</summary>
    private static readonly Dictionary<string, string> EnchantNameOverrides = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Turbo-Cacti"] = "TURBO_CACTUS",
        ["Turbo-Cocoa"] = "TURBO_COCO",
    };

    /// <summary>Bazaar product ids of hyphenated enchanted books, verified against api.hypixel.net/v2/skyblock/bazaar.</summary>
    internal static readonly HashSet<string> VerifiedHyphenatedEnchantTags = BuildVerifiedHyphenatedEnchantTags();

    private static HashSet<string> BuildVerifiedHyphenatedEnchantTags()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var crop in new[] { "CACTUS", "CANE", "CARROT", "COCO", "MELON", "MOONFLOWER", "MUSHROOMS", "POTATO", "PUMPKIN", "ROSE", "SUNFLOWER", "WARTS", "WHEAT" })
            for (var level = 1; level <= 5; level++)
                set.Add($"ENCHANTMENT_TURBO_{crop}_{level}");
        for (var level = 3; level <= 5; level++)
            set.Add($"ENCHANTMENT_COUNTER_STRIKE_{level}");
        for (var level = 1; level <= 5; level++)
            set.Add($"ENCHANTMENT_TRIPLE_STRIKE_{level}");
        return set;
    }

    private static readonly Regex _trailingRomanNumeral = new(@"^(.+?)\s+([IVXLC]+)$", RegexOptions.Compiled);

    /// <summary>
    /// Builds the ENCHANTMENT_&lt;NAME&gt;_&lt;level&gt; tag candidate for names ending in a roman
    /// numeral level, e.g. "Karma I" -&gt; ENCHANTMENT_KARMA_1, "Ultimate Wise V" -&gt;
    /// ENCHANTMENT_ULTIMATE_WISE_5, "Turbo-Wheat I" -&gt; ENCHANTMENT_TURBO_WHEAT_1.
    /// Returns null when the trailing token isn't a valid roman numeral (verified by round-tripping
    /// it through <see cref="Coflnet.Sky.Core.Roman"/>), so this never misfires for non-enchant
    /// names that merely end in letters which happen to be valid roman numerals (e.g. "Foo CIVIL").
    /// The caller only uses the candidate when it actually matches a search result, so an
    /// unexpected candidate here is harmless.
    /// </summary>
    internal static string GetEnchantTagCandidate(string plainName)
    {
        var match = _trailingRomanNumeral.Match(plainName);
        if (!match.Success)
            return null;
        var romanPart = match.Groups[2].Value;
        int level;
        try
        {
            level = Coflnet.Sky.Core.Roman.From(romanPart);
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
        if (level <= 0 || Coflnet.Sky.Core.Roman.To(level) != romanPart)
            return null;
        var namePart = EnchantNameOverrides.TryGetValue(match.Groups[1].Value, out var overridden)
            ? overridden
            : string.Join("_", match.Groups[1].Value.Replace("'", "").Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries))
                .ToUpperInvariant();
        if (namePart.Length == 0)
            return null;
        return $"ENCHANTMENT_{namePart}_{level}";
    }

    /// <summary>
    /// Ultimate enchantments are named without the word "Ultimate" in chat ("Bobbin' Time III", "Habanero Tactics IV") but
    /// their product id carries it (ENCHANTMENT_ULTIMATE_BOBBIN_TIME_3). Without that candidate the search ranking picked
    /// another tier, the bought books were not discounted and became loot of the running task.
    /// </summary>
    private const string UltimatePrefix = "ENCHANTMENT_ULTIMATE_";

    /// <summary>
    /// The tags an enchanted book display name can stand for, most likely first: <see cref="GetEnchantTagCandidate"/> and,
    /// unless it already is one, its ultimate variant. Empty for a name without a roman numeral level.
    /// </summary>
    internal static List<string> GetEnchantTagCandidates(string plainName)
    {
        var candidate = GetEnchantTagCandidate(plainName);
        if (candidate == null)
            return [];
        if (candidate.StartsWith(UltimatePrefix, StringComparison.Ordinal))
            return [candidate];
        return [candidate, UltimatePrefix + candidate["ENCHANTMENT_".Length..]];
    }

    private static async Task RecordBuyOrderForProfit(UpdateArgs args, string itemName, int amount, long price)
    {
        try
        {
            var profitTracker = args.GetService<IBazaarProfitTracker>();
            string tag = await GetTagForName(args, itemName);
            if (string.IsNullOrWhiteSpace(tag))
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                    "Skipping buy order profit tracking for {player}: could not resolve item tag for {item}",
                    args.currentState.McInfo.Name, itemName);
                return;
            }
            var playerUuid = args.currentState.McInfo.Uuid;
            await profitTracker.RecordBuyOrder(playerUuid, tag, amount, price, args.msg.ReceivedAt);
            args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                "Recorded bazaar buy order for {player}: {amount}x {item} at {price} coins",
                playerUuid, amount, itemName, price / 10.0);
        }
        catch (Exception e)
        {
            args.GetService<ILogger<BazaarOrderListener>>().LogError(e, "Error recording buy order for profit tracking");
        }
    }

    private static async Task RecordSellOrderForProfit(UpdateArgs args, string itemName, int amount, long price)
    {
        try
        {
            var profitTracker = args.GetService<IBazaarProfitTracker>();
            string tag = await GetTagForName(args, itemName);
            if (string.IsNullOrWhiteSpace(tag))
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                    "Skipping sell order profit tracking for {player}: could not resolve item tag for {item}",
                    args.currentState.McInfo.Name, itemName);
                return;
            }
            var playerUuid = args.currentState.McInfo.Uuid;
            var flip = await profitTracker.RecordSellOrder(playerUuid, tag, itemName, amount, price, args.msg.ReceivedAt);
            if (flip != null)
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                    "Recorded bazaar flip for {player}: {amount}x {item}, profit: {profit} coins",
                    args.currentState.McInfo.Name, flip.Amount, flip.ItemName, flip.Profit / 10.0);
                UnlockBazaarAchievements(args, flip.Profit);
                try
                {
                    // export the completed round trip for downstream oracles (all-users push stream)
                    await args.GetService<BazaarFlipExportProducer>().Produce(flip);
                }
                catch (Exception exportError)
                {
                    args.GetService<ILogger<BazaarOrderListener>>().LogWarning(exportError,
                        "Failed to export bazaar flip to Kafka for {item}", flip.ItemTag);
                }
                try
                {
                    // pseudonymised per-item copy for cross-player research (queue only, never throws)
                    args.GetService<History.IBazaarOrderHistoryWriter>().EnqueueFlip(flip);
                }
                catch (Exception historyError)
                {
                    args.GetService<ILogger<BazaarOrderListener>>().LogWarning(historyError,
                        "Failed to queue bazaar flip history for {item}", flip.ItemTag);
                }
            } else
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                    "Recorded bazaar sell order for {player}: {amount}x {item} at {price} coins",
                    args.currentState.McInfo.Name, amount, itemName, price / 10.0);
            }
        }
        catch (Exception e)
        {
            args.GetService<ILogger<BazaarOrderListener>>().LogError(e, "Error recording sell order for profit tracking");
        }
    }

    /// <summary>
    /// Unlocks the bazaar related achievements for a just completed flip.
    /// Profit is in tenths of coins (coins * 10), matching <see cref="CompletedBazaarFlip.Profit"/>.
    /// </summary>
    private static void UnlockBazaarAchievements(UpdateArgs args, long profit)
    {
        try
        {
            // 100M coins of profit, stored in tenths of a coin
            const long whaleThreshold = 100_000_000L * 10;
            var achievements = args.GetService<IAchievementService>();
            if (profit > 0)
                achievements.Unlock(args.currentState, Achievement.BazaarFlipProfit);
            else if (profit < 0)
                achievements.Unlock(args.currentState, Achievement.BazaarFlipLoss);
            if (profit >= whaleThreshold)
                achievements.Unlock(args.currentState, Achievement.Whale);
        }
        catch (Exception e)
        {
            // never let achievement bookkeeping break flip tracking
            args.GetService<ILogger<BazaarOrderListener>>().LogError(e, "Error unlocking bazaar achievements");
        }
    }

    private static async Task RecordOrderFlipForProfit(UpdateArgs args, string itemName, int amount, long buyPrice, long expectedProfit)
    {
        try
        {
            var profitTracker = args.GetService<IBazaarProfitTracker>();
            string tag = await GetTagForName(args, itemName);
            if (string.IsNullOrWhiteSpace(tag))
            {
                args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                    "Skipping order flip profit tracking for {player}: could not resolve item tag for {item}",
                    args.currentState.McInfo.Name, itemName);
                return;
            }
            var playerUuid = args.currentState.McInfo.Uuid;
            await profitTracker.RecordOrderFlip(playerUuid, tag, amount, buyPrice, expectedProfit, args.msg.ReceivedAt);
            args.GetService<ILogger<BazaarOrderListener>>().LogInformation(
                "Recorded virtual buy order from flip for {player}: {amount}x {item}, buy price: {buyPrice} coins, expected profit: {profit} coins",
                args.currentState.McInfo.Name, amount, itemName, buyPrice / 10.0, expectedProfit / 10.0);
        }
        catch (Exception e)
        {
            args.GetService<ILogger<BazaarOrderListener>>().LogError(e, "Error recording order flip for profit tracking");
        }
    }

    private static int ParseInt(string value)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(value))
                return 0;
            var v = value.Trim();
            var last = char.ToLowerInvariant(v[v.Length - 1]);
            if (last == 'k' || last == 'm')
            {
                var numberPart = v.Substring(0, v.Length - 1).Replace(",", "").Trim();
                if (double.TryParse(numberPart, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var d))
                {
                    var factor = last == 'k' ? 1_000d : 1_000_000d;
                    return (int)(d * factor);
                }
                return 0;
            }
            var cleaned = v.Replace(",", "").Trim();
            if (int.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
                return result;
            if (double.TryParse(cleaned, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var d2))
                return (int)d2;
            return 0;
        }
        catch
        {
            return 0;
        }
    }

    private static readonly Regex PricePerUnitRegex = new(@"Price per unit: §6([\d,]+\.?\d*) coins", RegexOptions.CultureInvariant);
    private static readonly Regex ConfirmAmountRegex = new(@"(?:Selling|Buying|Order): §a([\d,]+)§7x (.+)", RegexOptions.CultureInvariant);

    /// <summary>
    /// Finds the exact price per unit (in tenths of coins) of the order from the "Confirm" views.
    /// The mod sends a pre-click view (item "Sell Offer"/"Buy Order" with the price in the lore) and a
    /// post-click view (item "Cancel Sell Offer", no lore), so views are walked newest to oldest and
    /// views without a matching item are skipped.
    /// </summary>
    private static async Task<long?> TryGetConfirmedPricePerUnit(UpdateArgs args, int amount, string itemName)
    {
        foreach (var view in args.currentState.RecentViews.Reverse())
        {
            if (view.OpenedAt < ReceivedAtGuard.LastProfileSwitch(args.currentState) || view.Name == null || !view.Name.StartsWith("Confirm"))
                continue;
            var orderItem = view.Items.FirstOrDefault(IsOrderItem);
            var description = orderItem?.Description;
            if (description == null || !await DescribesOrder(args, orderItem, amount, itemName))
                continue;
            var match = PricePerUnitRegex.Match(description);
            if (match.Success)
                return ParseCoins(match.Groups[1].Value);
        }
        return null;
    }

    /// <summary>Exact name match so "Cancel Sell Offer" is excluded</summary>
    private static bool IsOrderItem(Item i)
    {
        if (i.ItemName == null)
            return false;
        var name = Regex.Replace(i.ItemName, "§.", "").Trim();
        return name == "Sell Offer" || name == "Buy Order";
    }

    /// <summary>
    /// Rejects stale views of another order by comparing the amount/item line when present.
    /// The item matches by display name, or by tag when the lore shows a different name than the chat.
    /// </summary>
    private static async Task<bool> DescribesOrder(UpdateArgs args, Item orderItem, int amount, string itemName)
    {
        var match = ConfirmAmountRegex.Match(orderItem.Description);
        if (!match.Success)
            return true;
        if (ParseInt(match.Groups[1].Value) != amount)
            return false;
        var viewItem = Regex.Replace(match.Groups[2].Value, "§.", "").Trim();
        if (string.Equals(viewItem, itemName, StringComparison.OrdinalIgnoreCase))
            return true;
        return await TagMatchesName(args, orderItem.Tag, itemName);
    }

    private static async Task<bool> TagMatchesName(UpdateArgs args, string tag, string itemName)
        => !string.IsNullOrEmpty(tag) && tag == await GetTagForName(args, itemName);

    internal static long ParseCoins(string value)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(value))
                return 0;
            var v = value.Trim();
            var last = char.ToLowerInvariant(v[v.Length - 1]);
            if (last == 'k' || last == 'm')
            {
                var numberPart = v.Substring(0, v.Length - 1).Replace(",", "").Trim();
                if (double.TryParse(numberPart, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, System.Globalization.CultureInfo.InvariantCulture, out var d))
                {
                    var factor = last == 'k' ? 1_000d : 1_000_000d;
                    return (long)Math.Round(d * factor * 10);
                }
                return 0;
            }
            var cleaned = v.Replace(",", "").Trim();
            if (double.TryParse(cleaned, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, System.Globalization.CultureInfo.InvariantCulture, out var d2))
                return (long)Math.Round(d2 * 10);
            return 0;
        }
        catch
        {
            return 0;
        }
    }

    private static async Task AddCoinTransaction(UpdateArgs args, Transaction.TransactionType side, double price)
    {
        var coinTransaction = new Transaction()
        {
            Amount = (int)(price),
            ItemId = TradeDetect.IdForCoins,
            PlayerUuid = args.currentState.McInfo.Uuid,
            TimeStamp = args.msg.ReceivedAt,
            Type = side,
        };
        await args.GetService<ITransactionService>().AddTransactions(coinTransaction);
    }

    private static Transaction.TransactionType InvertSide(Transaction.TransactionType side)
    {
        return side ^ Transaction.TransactionType.RECEIVE ^ Transaction.TransactionType.REMOVE;
    }
}
