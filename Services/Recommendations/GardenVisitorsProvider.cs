using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Garden visitor offers, from the visitor menus (<see cref="ExtractedInfo.Visitors"/>, state only, no store read and no
/// remote call): accept the offers that pay (copper at <see cref="Tasks.CopperValue.Current"/> plus priceable item rewards
/// minus the price of the requested items, see <see cref="VisitorValuation"/>) and refuse the ones that cost coins, best
/// first. An offer whose requested items have no price has no profit and is never advised. Without a read offer that is
/// still fresh (<see cref="VisitorParser.OfferLifetime"/>: an accepted or refused visitor leaves no trace, so offers age
/// out) it is a scan, held back until the logbook's next arrival while that lies ahead, and only for players who use the
/// Garden (see <see cref="GardenInUse"/>). A requested item the player must still buy is priced at the instant-buy price
/// (<see cref="RecommendationContext.BuyPrices"/>), one the player has at the market price it is worth.
/// </summary>
public class GardenVisitorsProvider : IRecommendationProvider
{
    public const string Kind = "garden_visitors";
    public const string OffersId = Kind + ":offers", ScanId = Kind + ":scan";
    /// <summary>
    /// Minutes per offer (talk to the visitor, give the items, or refuse) and for the warp when not in the Garden.
    /// UNVERIFIED tuning values, no timing sample exists.
    /// </summary>
    private const double MinutesPerOfferMin = 0.3, MinutesPerOfferMax = 0.8, WarpMinutesMin = 0.5, WarpMinutesMax = 1.5;
    /// <summary>Extra minutes per offer whose items still have to be bought (instant-buy at the Bazaar). UNVERIFIED tuning values.</summary>
    private const double BuyMinutesMin = 0.5, BuyMinutesMax = 1.5;
    /// <summary>
    /// An offer is only refused when it loses more than the larger of <see cref="MinRefuseLoss"/> coins and
    /// <see cref="RefuseLossFraction"/> of its copper value: a small loss is within the price noise (sell price vs
    /// instant-buy, a lower-bound reward). Never when a reward has no price: the loss may be none. Tuning values.
    /// </summary>
    public const double MinRefuseLoss = 5_000, RefuseLossFraction = 0.1;
    private const int MaxAcceptLines = 5, MaxDeclineLines = 3;

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Garden visitors", Group = "Garden", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 4 },
    ];

    public Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<Recommendation>>(Build(ctx));

    private IReadOnlyList<Recommendation> Build(RecommendationContext ctx)
    {
        if (ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now) || ctx.ProfileId == Guid.Empty)
            return [];
        var reading = ctx.Info?.Visitors?.GetValueOrDefault(ctx.ProfileId);
        var fresh = FreshOffers(reading, ctx);
        if (fresh.Count == 0)
            return GardenInUse(reading, ctx) ? [Scan(ctx, reading)] : [];
        var valuation = new VisitorValuation(ctx.Prices, ctx.BuyPrices, CopperValue.Current);
        var values = fresh.Select(valuation.Value).ToList();
        var accept = values.Where(v => v.Profit > 0).OrderByDescending(v => v.Profit).ToList();
        var decline = values.Where(IsWorthRefusing).OrderBy(v => v.Profit).ToList();
        if (accept.Count == 0 && decline.Count == 0)
            return [];
        return [OffersItem(ctx, accept, decline)];
    }

    /// <summary>A known loss above the threshold with every reward priced.</summary>
    private static bool IsWorthRefusing(VisitorValue value)
    {
        if (value.Profit is not { } profit || value.UnpricedRewards.Count > 0)
            return false;
        return profit < -Math.Max(MinRefuseLoss, RefuseLossFraction * value.CopperValue);
    }

    /// <summary>
    /// Only players who use the Garden get the scan: a visitor menu or the logbook was read for this profile before, or
    /// the player is on the Garden island right now. Everyone else would be nagged forever.
    /// </summary>
    private static bool GardenInUse(VisitorsReading? reading, RecommendationContext ctx)
        => reading != null || TravelStep.IsThere(TravelStep.Garden, ctx);

    private static List<VisitorOffer> FreshOffers(VisitorsReading? reading, RecommendationContext ctx)
        => reading?.Offers?.Where(o => o.SeenAt != default && !ctx.IsStale(o.SeenAt) && ctx.Now - o.SeenAt <= VisitorParser.OfferLifetime).ToList() ?? [];

    private static Recommendation OffersItem(RecommendationContext ctx, List<VisitorValue> accept, List<VisitorValue> decline)
    {
        var used = accept.Concat(decline).Select(v => v.Offer).ToList();
        var seenAt = used.Max(o => o.SeenAt);
        var inGarden = TravelStep.IsThere(TravelStep.Garden, ctx);
        var item = new Recommendation
        {
            Kind = Kind, Id = OffersId, Type = RecommendationTypes.Housekeeping,
            Title = Title(accept, decline), Summary = Summary(accept, decline),
            ExpiresAt = used.Min(o => o.SeenAt) + VisitorParser.OfferLifetime,
            // the offers age out then: evaluate again so a visitor that left unseen is dropped
            RefreshAt = used.Min(o => o.SeenAt) + VisitorParser.OfferLifetime,
            DataState = ctx.DataStateOf(seenAt), DataSeenAt = seenAt,
            Steps = Steps(ctx, accept, decline)
        };
        if (!inGarden)
            item.OnClick = TravelStep.Garden.WarpCommand;
        if (Value(accept) is { } value)
            item.Value = value;
        var missing = accept.Count(v => v.Offer.CanAccept != true);
        var travelMin = (inGarden ? 0 : WarpMinutesMin) + missing * BuyMinutesMin;
        var travelMax = (inGarden ? 0 : WarpMinutesMax) + missing * BuyMinutesMax;
        DurationEstimate.ApplyItemsRange(item, used.Count, MinutesPerOfferMin, MinutesPerOfferMax, travelMin, travelMax);
        return item;
    }

    private static string Title(List<VisitorValue> accept, List<VisitorValue> decline)
    {
        if (accept.Count > 0)
            return $"Accept {accept.Count} profitable Garden visitor {Offers(accept.Count)}";
        return $"Refuse {decline.Count} losing Garden visitor {Offers(decline.Count)}";
    }

    private static string Offers(int count) => count == 1 ? "offer" : "offers";

    /// <summary>The profit is the sum of the accepted offers; refusing earns nothing, so a refuse-only item has no value.</summary>
    private static ValueEstimate? Value(List<VisitorValue> accept)
    {
        if (accept.Count == 0)
            return null;
        var partial = accept.Any(v => v.UnpricedRewards.Count > 0);
        return new ValueEstimate
        {
            OneOffProfit = accept.Sum(v => v.Profit),
            Basis = "formula", Confidence = CopperValue.Info.IsFallback || partial ? "low" : "medium"
        };
    }

    /// <summary>At most 8 lines: the best offers first, then the ones to refuse. Profits are rounded so a price tick does not change the text.</summary>
    private static string Summary(List<VisitorValue> accept, List<VisitorValue> decline)
    {
        var lines = accept.Take(MaxAcceptLines).Select(AcceptLine).Concat(decline.Take(MaxDeclineLines).Select(DeclineLine));
        return string.Join("\n", lines);
    }

    private static string AcceptLine(VisitorValue v)
    {
        var missing = v.Offer.CanAccept == false ? ", missing items" : "";
        return $"Accept {v.Offer.Name}: {Signed(v.Profit!.Value)} ({v.Offer.Copper} copper{RewardNote(v)}, {Requested(v.Offer)}{missing})";
    }

    private static string RewardNote(VisitorValue v)
        => v.RewardItemsValue > 0 ? $" + {BankProvider.Coins(BankProvider.Rounded(v.RewardItemsValue))} in items" : "";

    private static string DeclineLine(VisitorValue v)
        => $"Refuse {v.Offer.Name}: {Signed(v.Profit!.Value)} ({Requested(v.Offer)} for {v.Offer.Copper} copper)";

    private static string Requested(VisitorOffer offer)
        => offer.Required.Count == 0 ? "no items" : string.Join(", ", offer.Required.Select(i => $"{i.Count}× {i.Name}"));

    private static string Signed(double coins)
        => (coins < 0 ? "-" : "+") + BankProvider.Coins(BankProvider.Rounded(Math.Abs(coins)));

    private static List<GuideStep> Steps(RecommendationContext ctx, List<VisitorValue> accept, List<VisitorValue> decline)
    {
        var steps = new List<GuideStep> { TravelStep.Step(TravelStep.Garden, ctx) };
        steps.AddRange(accept.Select(AcceptStep));
        steps.AddRange(decline.Select(v => new GuideStep { Text = $"Refuse {v.Offer.Name}'s offer", Status = GuideStepStatus.Todo }));
        return steps;
    }

    private static GuideStep AcceptStep(VisitorValue v)
    {
        var text = v.Offer.CanAccept == false
            ? $"Get {Requested(v.Offer)}, then accept {v.Offer.Name}'s offer"
            : $"Accept {v.Offer.Name}'s offer with {Requested(v.Offer)}";
        return new GuideStep { Text = text, Status = GuideStepStatus.Todo };
    }

    /// <summary>
    /// Without a fresh offer: the player has to talk to the waiting visitors. Held back (<see cref="Recommendation.DueAt"/>)
    /// until the logbook's next arrival while that lies ahead.
    /// </summary>
    private static Recommendation Scan(RecommendationContext ctx, VisitorsReading? reading)
    {
        var seenAt = Newest(reading);
        var next = reading?.NextVisitorAt;
        var scan = new Recommendation
        {
            Kind = Kind, Id = ScanId, Type = RecommendationTypes.Scan, Title = "Check your Garden visitors",
            Summary = "Talk to the visitors waiting at your barn in the Garden, so the advisor sees their offers. " +
                      "The Visitor's Logbook shows when the next visitor arrives.",
            DueAt = next > ctx.Now ? next : null,
            DataState = seenAt == null ? DataStates.Missing : DataStates.Stale, DataSeenAt = seenAt,
            Steps =
            [
                TravelStep.Step(TravelStep.Garden, ctx),
                new GuideStep { Text = "Talk to each waiting visitor and look at the offer", Status = GuideStepStatus.Todo },
            ]
        };
        if (!TravelStep.IsThere(TravelStep.Garden, ctx))
            scan.OnClick = TravelStep.Garden.WarpCommand;
        return scan;
    }

    private static DateTime? Newest(VisitorsReading? reading)
    {
        if (reading == null)
            return null;
        var seen = reading.Offers.Select(o => o.SeenAt).Append(reading.LogbookSeenAt).Where(t => t > default(DateTime)).ToList();
        return seen.Count == 0 ? null : seen.Max();
    }
}
