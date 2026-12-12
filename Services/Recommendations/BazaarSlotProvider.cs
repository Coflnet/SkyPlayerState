using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Reminds the player to use their Bazaar order slots: fill them when fewer than half are in use, and put goods they hold
/// into sell offers. State only (<see cref="StateObject.BazaarOffers"/>, <see cref="StateObject.BazaarObservedAt"/>), no store
/// read and no price lookup: the value stays unknown, the click points at <c>/cofl bz list</c> (top Bazaar flips).
/// Without a recent reading of the orders it asks for a scan instead. The slot limit is assumed to be 21
/// (<see cref="BazaarSlots.AssumedOrderLimit"/>, the upgrade most players have); a player known to have only the base 14
/// is also told to buy the upgrade (<see cref="UpgradeId"/>, in this kind so one switch hides the Bazaar advice).
/// </summary>
public class BazaarSlotProvider : IRecommendationProvider
{
    public const string Kind = "bazaar_slots";
    public const string FillId = Kind + ":fill", SellId = Kind + ":sell", ScanId = Kind + ":scan", UpgradeId = Kind + ":upgrade";
    /// <summary>How old the last sight of the orders may be; chat lines keep it current while the player trades.</summary>
    public static readonly TimeSpan MaxReadingAge = TimeSpan.FromDays(3);
    /// <summary>The command listing the top Bazaar flips.</summary>
    public const string FlipCommand = "/cofl bz list";
    private const int MaxSellSteps = 5;
    /// <summary>How old the inventory reading may be for sell advice (it changes with every sale).</summary>
    public static readonly TimeSpan MaxInventoryAge = TimeSpan.FromHours(1);
    private const string HubSuffix = " at the Bazaar in the Hub";
    private static readonly DestinationMenu[] OrdersMenus = [new("Your Bazaar Orders"), new("Co-op Bazaar Orders")];

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Bazaar order slots", Group = "Trading", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 3 },
    ];

    public Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<Recommendation>>(Build(ctx));

    /// <summary>The Elizabeth warp of the Community Shop.</summary>
    public const string ElizabethWarp = "/warp elizabeth";

    private IReadOnlyList<Recommendation> Build(RecommendationContext ctx)
    {
        if (ctx.State == null || ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now) || ctx.State.Settings?.DisableBazaarTracking == true)
            return [];
        if (!HasFreshReading(ctx))
            return [Scan(ctx)];
        var open = BazaarSlots.OpenOrders(ctx.State, ctx.Now).Count;
        var slots = SlotItems(ctx, open);
        return BazaarSlots.NeedsLimitUpgrade(ctx.Info, open) ? [.. slots, Upgrade(ctx)] : slots;
    }

    private static Recommendation Upgrade(RecommendationContext ctx) => new()
    {
        Kind = Kind, Id = UpgradeId, Type = RecommendationTypes.Housekeeping,
        Title = $"Upgrade your Bazaar order limit to {BazaarSlots.UpgradedOrderLimit} at Elizabeth",
        Summary = $"You can have {BazaarSlots.BaseOrderLimit} Bazaar orders open. The Community Shop upgrade at Elizabeth raises that to {BazaarSlots.UpgradedOrderLimit}.",
        OnClick = ElizabethWarp,
        Steps = [new GuideStep { Text = "Check Bazaar Flipper I at Elizabeth. Start it when your account upgrade slot is free.", OnClick = ElizabethWarp, Status = GuideStepStatus.Todo }],
        DataState = ctx.DataStateOf(ctx.State.BazaarObservedAt), DataSeenAt = ctx.State.BazaarObservedAt
    };

    private static IReadOnlyList<Recommendation> SlotItems(RecommendationContext ctx, int open)
    {
        var limit = BazaarSlots.LimitFor(open, BazaarSlots.KnownLimit(ctx.Info, open));
        if (open >= limit)
            return [];
        var goods = InventoryIsFresh(ctx) ? BazaarSlots.Sellable(ctx.State, ctx.Now) : [];
        if (open * 2 < limit)
            return [Item(ctx, FillId, FillTitle(limit - open), Summary(open, limit, BazaarSlots.KnownLimit(ctx.Info, open) != null), goods)];
        return goods.Count == 0 ? [] : [Item(ctx, SellId, "Sell your goods on the Bazaar", Summary(open, limit, BazaarSlots.KnownLimit(ctx.Info, open) != null), goods)];
    }

    /// <summary>The orders menu itself was seen recently: chat lines also bump <c>BazaarUpdatedAt</c> but cannot tell the orders already open.</summary>
    private static bool HasFreshReading(RecommendationContext ctx)
    {
        var seen = ctx.State.BazaarObservedAt;
        return CurrentProfileMenu(ctx) && ctx.Now - seen <= MaxReadingAge && !ctx.IsStale(seen);
    }

    // An order list restored on a profile switch still needs a fresh menu reading.
    private static bool CurrentProfileMenu(RecommendationContext ctx)
        => ctx.ProfileId != Guid.Empty && ctx.State.BazaarObservedProfileId == ctx.ProfileId
            && ctx.State.BazaarObservedAt > ReceivedAtGuard.LastProfileSwitch(ctx.State);

    private static bool InventoryIsFresh(RecommendationContext ctx)
    {
        if (ctx.State.DataReceivedAt?.TryGetValue(ReceivedAtGuard.Inventory, out var at) != true)
            return false;
        return at >= ReceivedAtGuard.LastProfileSwitch(ctx.State) && ctx.Now - at <= MaxInventoryAge && !ctx.IsStale(at);
    }

    private static string FillTitle(int free) => free == 1 ? "About 1 free Bazaar order slot" : $"About {free} free Bazaar order slots";

    private static string Summary(int open, int limit, bool known)
    {
        return $"{open} of {(known ? "" : "about ")}{limit} Bazaar order slots are in use{(known ? "" : " (assumed from the orders seen)")}. "
            + "Sell offers first: they free the goods, buy orders tie up coins.";
    }

    private static Recommendation Item(RecommendationContext ctx, string id, string title, string summary, List<SellableGoods> goods)
    {
        var inHub = !PassiveSlotSteps.CookieActive(ctx);
        var steps = goods.Take(MaxSellSteps).Select(g => SellStep(g, inHub)).ToList();
        if (id == FillId)
            steps.Add(new GuideStep { Text = "Place buy orders or sell offers for the top flips", OnClick = FlipCommand, Status = GuideStepStatus.Todo });
        return new Recommendation
        {
            Kind = Kind, Id = id, Type = RecommendationTypes.Housekeeping, Title = title, Summary = summary,
            OnClick = steps[0].OnClick ?? FlipCommand, Steps = steps,
            DataState = ctx.DataStateOf(ctx.State.BazaarObservedAt), DataSeenAt = ctx.State.BazaarObservedAt
        };
    }

    /// <summary>Without a booster cookie the Bazaar is only in the Hub and <c>/bz</c> does not work, so the step has no click.</summary>
    private static GuideStep SellStep(SellableGoods goods, bool inHub) => new()
    {
        Text = $"Place a sell offer for {goods.Count}× {goods.Name}{(inHub ? HubSuffix : "")}",
        OnClick = inHub ? null : $"/bz {goods.Name}", Status = GuideStepStatus.Todo
    };

    private static Recommendation Scan(RecommendationContext ctx)
    {
        var seen = ctx.State.BazaarObservedAt;
        var switched = ReceivedAtGuard.LastProfileSwitch(ctx.State);
        if (ctx.ProfileId == Guid.Empty)
            return new Recommendation
            {
                Kind = Kind, Id = ScanId, Type = RecommendationTypes.Scan, Title = "Confirm your SkyBlock profile",
                Summary = "The advisor needs your profile ID to match your Bazaar orders.",
                Steps = [new GuideStep { Text = "Rejoin SkyBlock with the mod, then open Manage Orders", Status = GuideStepStatus.Todo }],
                DataState = DataStates.Missing
            };
        var opened = OrdersMenus.Any(m => RecentMenu.SeenAt(ctx.State, m) > switched && RecentMenu.SeenRecently(m, ctx));
        var inHub = !PassiveSlotSteps.CookieActive(ctx);
        return new Recommendation
        {
            Kind = Kind, Id = ScanId, Type = RecommendationTypes.Scan, Title = "Open your Bazaar orders",
            Summary = "Open your Bazaar orders once so the advisor knows how many order slots are in use.",
            OnClick = inHub ? null : "/bz",
            Steps = [new GuideStep { Text = inHub ? "Open the Bazaar in the Hub and click Manage Orders" : "Open /bz and click Manage Orders", Status = opened ? GuideStepStatus.Done : GuideStepStatus.Todo }],
            DataState = seen == default ? DataStates.Missing : DataStates.Stale,
            DataSeenAt = seen == default ? null : seen
        };
    }
}
