using System.Diagnostics;
using Prometheus;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Bazaar.Client.Api;
using Coflnet.Sky.Bazaar.Client.Model;
using Coflnet.Sky.Bazaar.Client.Client;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Bazaar;

public class BazaarOrderSync(HttpClient client)
{
    private readonly Func<BazaarOrderCommand, Task>? publish;
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web);

    internal BazaarOrderSync(HttpClient client, Func<BazaarOrderCommand, Task> publish) : this(client)
        => this.publish = publish;

    internal const string SourceName = "Coflnet.Sky.UserState.Bazaar";
    internal static readonly ActivitySource Traces = new(SourceName);
    internal static readonly Counter Syncs = Metrics.CreateCounter("sky_userstate_bazaar_sync_total", "Order synchronization attempts", new CounterConfiguration { LabelNames = new[] { "operation", "result" } });
    internal static readonly Counter OrderSyncs = Metrics.CreateCounter("sky_playerstate_bazaar_order_sync_total", "Personal order book observations by outcome (sent, skipped, failed)", new CounterConfiguration { LabelNames = new[] { "result" } });
    /// <summary>Unchanged views are not re-posted until this interval passed, so the server can repair drift.</summary>
    internal static readonly TimeSpan FullResendInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CacheRetention = TimeSpan.FromHours(1);
    private const int CacheSweepThreshold = 5000;
    private static readonly ConcurrentDictionary<string, SyncedView> lastSynced = new();
    private static long lastSweepTicks;
    private static readonly Gauge Waiting = Metrics.CreateGauge("sky_userstate_bazaar_retry_waits", "Order observations currently waiting ten seconds to retry");

    internal static async Task Retry(Func<Task> send, ILogger logger, CancellationToken cancellationToken = default,
        string operation = "observe", string userId = null, string itemTag = null, DateTime? created = null)
    {
        using var span = Traces.StartActivity("bazaar.order.sync");
        span?.SetTag("bazaar.user_id", userId);
        span?.SetTag("bazaar.item_tag", itemTag);
        span?.SetTag("bazaar.operation", operation);
        span?.SetTag("bazaar.order_created", created?.ToString("O"));
        var started = Stopwatch.GetTimestamp();
        var attempts = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempts++;
            try
            {
                await send();
                Syncs.WithLabels(operation, "success").Inc();
                logger.Log(attempts > 1 ? LogLevel.Information : LogLevel.Debug,
                    "Bazaar sync {Operation} succeeded for {UserId}/{ItemTag}, order created {OrderCreated}, attempts {Attempts}, elapsed {ElapsedMs} ms; TraceId {TraceId}",
                    operation, userId, itemTag, created, attempts, Stopwatch.GetElapsedTime(started).TotalMilliseconds, Activity.Current?.TraceId.ToString());
                return;
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested && IsTemporary(e))
            {
                Syncs.WithLabels(operation, "retry").Inc();
                logger.LogWarning(e, "Bazaar sync {Operation} unavailable for {UserId}/{ItemTag}, order created {OrderCreated}, attempt {Attempt}; retry in 10 seconds; TraceId {TraceId}",
                    operation, userId, itemTag, created, attempts, Activity.Current?.TraceId.ToString());
                Waiting.Inc();
                try { await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken); }
                finally { Waiting.Dec(); }
            }
            catch (Exception e)
            {
                Syncs.WithLabels(operation, "failure").Inc();
                span?.SetStatus(ActivityStatusCode.Error, e.GetType().Name);
                logger.LogError(e, "Bazaar sync {Operation} rejected for {UserId}/{ItemTag}, order created {OrderCreated}; TraceId {TraceId}",
                    operation, userId, itemTag, created, Activity.Current?.TraceId.ToString());
                throw;
            }
        }
    }

    private static bool IsTemporary(Exception error) => error switch {
        ApiException e => e.ErrorCode == 0 || e.ErrorCode == 408 || e.ErrorCode == 429 || e.ErrorCode >= 500,
        HttpRequestException e => e.StatusCode == null || (int)e.StatusCode >= 500
            || e.StatusCode == HttpStatusCode.RequestTimeout || (int)e.StatusCode == 429,
        TaskCanceledException => true,
        _ => false
    };

    internal static bool IsRejected(Exception error)
        => (error is ApiException or HttpRequestException) && !IsTemporary(error);

    internal Task UpdateOrder(UpdateArgs args, string operation, string itemTag, DateTime created,
        OrderEntry? order = null, bool removeAfter = false)
        => Send(args, new BazaarOrderCommand
        {
            Operation = operation, UserId = args.msg.UserId, ItemTag = itemTag, Created = created,
            Body = order == null ? null : JsonSerializer.Serialize(order, WireJson), RemoveAfter = removeAfter
        }, args.GetService<ILogger<BazaarOrderListener>>());

    private Task Send(UpdateArgs args, BazaarOrderCommand command, ILogger logger)
        => publish != null ? publish(command) : Deliver(command, logger,
            command.RemoveAfter || command.Operation is "register" or "confirm" or "remove" ? args.GetService<IOrderBookApi>() : null, default);

    internal async Task Deliver(BazaarOrderCommand command, ILogger logger, IOrderBookApi? api, CancellationToken token)
    {
        Task RetryStep(Func<Task> send, string operation) => Retry(send, logger, token,
            operation, command.UserId, command.ItemTag, command.Created);

        Task Remove() => api!.RemoveOrderAsync(command.ItemTag, command.UserId, command.Created!.Value, cancellationToken: token);

        async Task Post(string route, string body)
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(route, content, token);
            response.EnsureSuccessStatusCode();
        }

        switch (command.Operation)
        {
            case "register":
            case "confirm":
                var order = JsonSerializer.Deserialize<OrderEntry>(command.Body!, WireJson)!;
                await RetryStep(() => api!.AddOrderAsync(order, cancellationToken: token), command.Operation);
                break;
            case "claim":
                await RetryStep(() => Post("OrderBook", command.Body!), "claim");
                break;
            case "remove":
                break;
            case "observe":
                try
                {
                    await RetryStep(async () =>
                    {
                        if (command.ObservationRoute is { } route)
                        {
                            try
                            {
                                await Post(route, command.Body!);
                                return;
                            }
                            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
                            {
                                // Older order books cannot safely reconcile parked profiles.
                            }
                        }
                        logger.LogDebug("Using legacy Bazaar registration for {UserId}; personal reconciliation unavailable", command.UserId);
                        using var observation = JsonDocument.Parse(command.Body!);
                        foreach (var legacy in observation.RootElement.GetProperty("orders").EnumerateArray())
                            if (!legacy.GetProperty("isExpired").GetBoolean())
                                await Post("OrderBook", legacy.GetRawText());
                    }, "observe");
                    OrderSyncs.WithLabels("sent").Inc();
                }
                catch
                {
                    OrderSyncs.WithLabels("failed").Inc();
                    throw;
                }
                break;
            default:
                throw new InvalidOperationException($"Unknown Bazaar order operation: {command.Operation}");
        }
        if (command.RemoveAfter || command.Operation == "remove")
            await RetryStep(Remove, "remove");
    }

    /// <summary>Hashes of the last dispatched open and closed orders and the time of the last full view.</summary>
    private sealed record SyncedView(Guid ProfileId, HashSet<long> Open, HashSet<long> Closed, DateTime FullSentAt);

    internal static void ResetSyncCache() => lastSynced.Clear();

    internal static long Fingerprint(ObservedOrder o)
    {
        var text = string.Join('|', o.ItemId, o.Timestamp.Ticks, o.IsSell, o.Amount, o.Filled, o.PricePerUnit,
            o.IsExpired, o.Claimed, o.ClosedAt?.Ticks, o.PlayerName);
        return BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static void SweepCache(DateTime now)
    {
        if (lastSynced.Count < CacheSweepThreshold)
            return;
        var tick = Environment.TickCount64;
        if (tick - Interlocked.Read(ref lastSweepTicks) < 300_000)
            return;
        Interlocked.Exchange(ref lastSweepTicks, tick);
        foreach (var entry in lastSynced.Where(e => now - e.Value.FullSentAt > CacheRetention).ToList())
            lastSynced.TryRemove(entry.Key, out _);
    }

    internal sealed class ObservedOrder : OrderEntry
    {
        public bool IsExpired { get; set; }
        public int? Claimed { get; set; }
        public DateTime? ClosedAt { get; set; }
    }

    internal static ObservedOrder ToOrder(UpdateArgs args, Offer order) => new() {
        ItemId = order.ItemTag, Amount = (int)order.Amount, Filled = (int)order.FilledAmount,
        PricePerUnit = order.PricePerUnit, IsSell = order.IsSell, Timestamp = order.Created,
        IsExpired = order.IsExpired, Claimed = (int?)order.ClaimedAmount, ClosedAt = order.ClosedAt,
        UserId = args.msg.UserId, PlayerName = args.currentState.McInfo.Name
    };

    /// <summary>The fingerprint the order book sync uses for change detection, optionally with another tag / close time.</summary>
    internal static long Revision(UpdateArgs args, Offer order, string itemTag, DateTime? closedAt)
    {
        var observed = ToOrder(args, order);
        observed.ItemId = itemTag;
        observed.ClosedAt = closedAt;
        return Fingerprint(observed);
    }

    public virtual async Task Claim(UpdateArgs args, Offer order, bool removeAfter = false)
    {
        if (string.IsNullOrWhiteSpace(order.ItemTag))
            order.ItemTag = await BazaarOrderListener.GetTagForName(args, order.ItemName);
        if (string.IsNullOrWhiteSpace(order.ItemTag))
        {
            // Root cause of a dominant production error: GetTagForName used to throw here for
            // unresolvable item names (e.g. "Turbo-Cane I") - called from this UNCAUGHT path, that
            // aborted the whole state update. Skip the order-book sync instead; the claim's own
            // coin/item transactions (recorded by the caller before this) are unaffected.
            args.GetService<ILogger<BazaarOrderSync>>().LogInformation(
                "Skipping Bazaar order sync for {UserId}: could not resolve item tag for {ItemName}",
                args.msg.UserId, order.ItemName);
            return;
        }
        await Send(args, new BazaarOrderCommand
        {
            Operation = "claim", UserId = args.msg.UserId, ItemTag = order.ItemTag, Created = order.Created,
            Body = JsonSerializer.Serialize(ToOrder(args, order), WireJson), RemoveAfter = removeAfter
        }, args.GetService<ILogger<BazaarOrderSync>>());
        // Claim lifecycle events are emitted by BazaarOrderListener.ApplyClaim (single emission point).
    }

    /// <summary>
    /// Emits the gui-full-resend heartbeat for orders that are unchanged but re-posted as part of a full resend.
    /// Per-order change events (gui-view) come from the BazaarListener menu merge, not from here.
    /// </summary>
    private static void EmitHeartbeats(UpdateArgs args, List<ObservedOrder> sent, Dictionary<ObservedOrder, Offer> offerOf, SyncedView previous, bool full)
    {
        if (!full || previous == null)
            return;
        try
        {
            var producer = BazaarOrderLifecycle.Resolve(args);
            if (producer == null)
                return;
            foreach (var order in sent)
            {
                if (!offerOf.TryGetValue(order, out var offer))
                    continue;
                var hash = Fingerprint(order);
                if (!previous.Open.Contains(hash) && !previous.Closed.Contains(hash))
                    continue;
                var state = order.ClosedAt.HasValue ? BazaarOrderLifecycleEvent.StateClosed
                    : order.IsExpired ? BazaarOrderLifecycleEvent.StateExpired
                    : order.Filled >= order.Amount ? BazaarOrderLifecycleEvent.StateFilled
                    : BazaarOrderLifecycleEvent.StateOpen;
                BazaarOrderLifecycle.Emit(args, offer, BazaarOrderLifecycleEvent.SourceGuiFullResend, state);
            }
        }
        catch (Exception e)
        {
            args.GetService<ILogger<BazaarOrderSync>>().LogWarning(e, "Could not emit bazaar order lifecycle events");
        }
    }

    public virtual async Task Observe(UpdateArgs args)
    {
        var logger = args.GetService<ILogger<BazaarOrderSync>>();
        // Chat-created orders may not have received an item tag from a menu yet.
        var offers = args.currentState.BazaarOffers.Concat(args.currentState.ClosedBazaarOffers ?? new())
            .Where(o => o != null && (!o.ClosedAt.HasValue || o.ClosedAt >= args.msg.ReceivedAt.AddDays(-7)))
            .DistinctBy(o => (o.Created, o.IsSell, o.ItemName)).ToList();
        var parked = args.currentState.InactiveBazaarOrders?.Values.SelectMany(v => v.Open)
            .Where(o => o != null && !o.ClosedAt.HasValue).ToList() ?? [];
        foreach (var offer in offers.Concat(parked).Where(o => string.IsNullOrWhiteSpace(o.ItemTag)))
            offer.ItemTag = await BazaarOrderListener.GetTagForName(args, offer.ItemName, allowCachedMiss: true);
        // An item name the search still can't resolve (see GetTagForName) must never be posted with
        // a blank item id - drop it from this sync rather than sending a garbage order book entry.
        var unresolved = offers.Where(o => string.IsNullOrWhiteSpace(o.ItemTag)).ToList();
        if (unresolved.Count > 0)
            logger.LogInformation(
                "Skipping {count} Bazaar offer(s) with unresolved item tags from personal sync for {UserId}: {items}",
                unresolved.Count, args.msg.UserId, string.Join(", ", unresolved.Select(o => o.ItemName)));
        var resolvedOffers = unresolved.Count == 0 ? offers : offers.Except(unresolved).ToList();
        // Capture the observation once so a retry cannot change its identity or timestamp.
        var orders = resolvedOffers.Select(o => ToOrder(args, o)).ToList();
        // The server only removes open orders missing from a view; closed orders merely update what it
        // already stores, so an unchanged closed order never needs to be posted again until the full re-send.
        var syncKey = $"{args.msg.UserId}:{args.currentState.McInfo.Name}";
        var open = new HashSet<long>();
        var closed = new HashSet<long>();
        var fingerprints = orders.Select(o => (Order: o, Hash: Fingerprint(o))).ToList();
        var offerOf = resolvedOffers.Zip(orders).ToDictionary(p => p.Second, p => p.First);
        foreach (var (order, hash) in fingerprints)
            (order.ClosedAt.HasValue ? closed : open).Add(hash);
        var receivedAt = args.msg.ReceivedAt;
        lastSynced.TryGetValue(syncKey, out var previous);
        var profile = args.currentState.ExtractedInfo.CurrentProfileId;
        var full = previous == null || previous.ProfileId != profile || receivedAt - previous.FullSentAt >= FullResendInterval;
        if (!full && previous.Open.SetEquals(open) && closed.IsSubsetOf(previous.Closed))
        {
            OrderSyncs.WithLabels("skipped").Inc();
            logger.LogDebug("Skipping unchanged personal Bazaar view for {UserId}: {OrderCount} orders", args.msg.UserId, orders.Count);
            return;
        }
        if (!full)
            orders = fingerprints.Where(f => !f.Order.ClosedAt.HasValue || !previous.Closed.Contains(f.Hash)).Select(f => f.Order).ToList();
        // Preserve other profiles' order identities without claiming to have observed their fill counts.
        var retained = parked.Where(o => !string.IsNullOrWhiteSpace(o.ItemTag))
            .Select(o => new { ItemId = o.ItemTag, Timestamp = o.Created, o.IsSell }).ToList();
        // An older server would delete missing orders. Use its registration fallback on 404 instead.
        var incomplete = retained.Count != parked.Count;
        var route = retained.Count > 0 ? "OrderBook/player/profiles" : "OrderBook/player";
        var observation = new {
            args.msg.UserId, PlayerName = args.currentState.McInfo.Name,
            Timestamp = args.msg.ReceivedAt, Orders = orders, RetainedOrders = retained
        };
        logger.LogDebug("Synchronizing personal Bazaar view for {UserId}/{PlayerName}: {OrderCount} orders at {ObservedAt:o}",
            args.msg.UserId, observation.PlayerName, orders.Count, observation.Timestamp);
        // independent of the POST outcome so an outage of the order book service does not drop heartbeats
        EmitHeartbeats(args, orders, offerOf, previous, full);
        await Send(args, new BazaarOrderCommand
        {
            Operation = "observe", UserId = args.msg.UserId, Body = JsonSerializer.Serialize(observation, WireJson),
            ObservationRoute = incomplete ? null : route
        }, logger);
        if (incomplete) return; // Retry reconciliation on the next view even if the active orders are unchanged.
        lastSynced[syncKey] = new SyncedView(profile, open, closed, full ? receivedAt : previous.FullSentAt);
        SweepCache(receivedAt);
    }
}
