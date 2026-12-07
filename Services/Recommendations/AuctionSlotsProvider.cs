using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Own auction slots, read from the "Manage Auctions" menu (<see cref="ExtractedInfo.AuctionSlots"/>, state only, no
/// store read): ended auctions waiting to be claimed, and listing more when fewer than half of the slots are in use.
/// Without a reading of the current profile that is newer than the first login and at most <see cref="MaxReadingAge"/>
/// old, it is a scan. The menu does not show the slot limit, see <see cref="SlotLimit"/>.
/// </summary>
public class AuctionSlotsProvider : IRecommendationProvider
{
    public const string Kind = "auction_slots";
    public const string ScanId = Kind + ":scan", ClaimId = Kind + ":claim", ListId = Kind + ":list";
    /// <summary>
    /// How long a reading is trusted. A listing made after it is not seen until the menu is opened again, so a long
    /// age would keep asking for listings the player already made.
    /// </summary>
    public static readonly TimeSpan MaxReadingAge = TimeSpan.FromHours(6);
    /// <summary>
    /// UNVERIFIED: the number of auction slots of a player. The menu never shows it (production samples have 72 and 90
    /// slot views, one with 27 own running auctions), so this is the commonly known default; <see cref="LimitOf"/>
    /// never lets it drop below what was seen in use.
    /// </summary>
    public const int SlotLimit = 14;
    /// <summary>The auction house and, from there, the own auctions.</summary>
    public const string AuctionHouseCommand = "/ah";
    /// <summary>Lists the most profitable crafts, whose results are what to put up for auction.</summary>
    public const string CraftCommand = "/cofl craft";

    private static readonly DestinationMenu ManageAuctions = new("Manage Auctions");

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Auction slots", Group = "Trading", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 5 },
    ];

    public Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<Recommendation>>(Build(ctx));

    private IReadOnlyList<Recommendation> Build(RecommendationContext ctx)
    {
        if (ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now) || ctx.ProfileId == Guid.Empty)
            return [];
        AuctionSlotsReading reading = null;
        if (ctx.Info?.AuctionSlots?.TryGetValue(ctx.ProfileId, out reading) != true)
            return [Scan(ctx, null)];
        if (ctx.IsStale(reading.SeenAt) || ctx.Now - reading.SeenAt > MaxReadingAge)
            return [Scan(ctx, reading)];
        var result = new List<Recommendation>();
        if (reading.Waiting > 0)
            result.Add(Claim(ctx, reading));
        if (reading.InUse * 2 < LimitOf(reading))
            result.Add(List(ctx, reading));
        return result;
    }

    /// <summary>The assumed limit, or the number of auctions in the menu when that is more (the assumption is wrong then).</summary>
    internal static int LimitOf(AuctionSlotsReading reading) => Math.Max(SlotLimit, reading.InUse);

    private static Recommendation Scan(RecommendationContext ctx, AuctionSlotsReading reading) => new()
    {
        Kind = Kind, Id = ScanId, Type = RecommendationTypes.Scan, Title = "Check your auctions",
        Summary = "Open Manage Auctions in the auction house so the advisor sees how many auction slots you use.",
        OnClick = AuctionHouseClick(ctx),
        DataState = reading == null ? DataStates.Missing : DataStates.Stale, DataSeenAt = reading?.SeenAt,
        Steps = [OpenMenuStep(ctx)]
    };

    private static Recommendation Claim(RecommendationContext ctx, AuctionSlotsReading reading) => new()
    {
        Kind = Kind, Id = ClaimId, Type = RecommendationTypes.Collect, Title = ClaimTitle(reading),
        Summary = ClaimSummary(reading),
        OnClick = AuctionHouseClick(ctx), DataState = DataStates.Fresh, DataSeenAt = reading.SeenAt,
        Steps =
        [
            OpenMenuStep(ctx),
            new GuideStep { Text = "Click Claim All", Status = GuideStepStatus.Todo, Done = 0, Total = reading.Waiting },
        ]
    };

    /// <summary>Only the parts that exist; an ended auction of unknown outcome has no sold/expired wording.</summary>
    private static string ClaimSummary(AuctionSlotsReading reading)
    {
        var parts = new List<string>();
        if (reading.Sold > 0)
            parts.Add($"{reading.Sold} sold");
        if (reading.Expired > 0)
            parts.Add($"{reading.Expired} expired");
        if (reading.Ended > 0)
            parts.Add($"{reading.Ended} ended");
        return $"{string.Join(" and ", parts)} auction{(reading.Waiting == 1 ? " is" : "s are")} waiting in Manage Auctions.";
    }

    private static string ClaimTitle(AuctionSlotsReading reading)
    {
        if (reading.Ended == 0 && reading.Expired == 0)
            return reading.Sold == 1 ? "Claim 1 sold auction" : $"Claim {reading.Sold} sold auctions";
        if (reading.Ended == 0 && reading.Sold == 0)
            return reading.Expired == 1 ? "Take back 1 expired auction" : $"Take back {reading.Expired} expired auctions";
        return reading.Waiting == 1 ? "Claim 1 ended auction" : $"Claim {reading.Waiting} ended auctions";
    }

    private static Recommendation List(RecommendationContext ctx, AuctionSlotsReading reading) => new()
    {
        Kind = Kind, Id = ListId, Type = RecommendationTypes.Housekeeping, Title = "List more items on the auction house",
        Summary = $"{reading.InUse} of about {LimitOf(reading)} auction slots are in use (the limit is assumed, the menu does not show it).",
        OnClick = CraftCommand, DataState = DataStates.Fresh, DataSeenAt = reading.SeenAt,
        Steps =
        [
            new GuideStep { Text = "Pick a profitable craft or flip to list", OnClick = CraftCommand, Status = GuideStepStatus.Todo },
            new GuideStep { Text = "Create the auction" + AuctionHouseSuffix(ctx), OnClick = AuctionHouseClick(ctx), Status = GuideStepStatus.Todo },
        ]
    };

    private static GuideStep OpenMenuStep(RecommendationContext ctx) => new()
    {
        Text = "Open Manage Auctions" + AuctionHouseSuffix(ctx), OnClick = AuctionHouseStepClick(ctx),
        Status = RecentMenu.SeenRecently(ManageAuctions, ctx) ? GuideStepStatus.Done : GuideStepStatus.Todo
    };

    /// <summary>Without a Booster Cookie "/ah" only works in the Hub, so the player has to be there.</summary>
    private static bool InHubOnly(RecommendationContext ctx) => !PassiveSlotSteps.CookieActive(ctx);

    private static string AuctionHouseSuffix(RecommendationContext ctx) => InHubOnly(ctx) ? " at the Auction House in the Hub" : "";

    private static string AuctionHouseStepClick(RecommendationContext ctx) => InHubOnly(ctx) ? null : AuctionHouseCommand;

    /// <summary>The click of an item: "/ah" with a cookie, else the warp to the Hub.</summary>
    private static string AuctionHouseClick(RecommendationContext ctx) => InHubOnly(ctx) ? TravelStep.Hub.WarpCommand : AuctionHouseCommand;
}
