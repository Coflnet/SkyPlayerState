using System;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Tasks;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Books the evidence <see cref="KillCoins"/> turns into kill coins, only in mob grind zones (<see cref="KillCoins.IsGrindZone"/>)
/// and only from <see cref="ScheduledChanges.KillCoinsFrom"/>:
/// <list type="bullet">
/// <item><see cref="PseudoItems.PURSE_GAIN"/>: a purse increase between two scoreboard readings in the same zone and server, at
/// most <see cref="MaxReadingGap"/> apart. A decrease books nothing (a gain in the same interval is lost: conservative).</item>
/// <item><see cref="PseudoItems.COIN_SOURCE"/>: a sign that coins came from something other than kills: a bazaar, auction, NPC
/// shop, trade or bank view (<see cref="CollectionListener.IsCoinView"/>), a coin chat line (<see cref="IsCoinChat"/>) or a purse
/// increase faster than <see cref="MaxCoinsPerHour"/>. The fold then counts none of the period's purse gains. A purse gain
/// within <see cref="CoinSourceAftermath"/> of such a sign is booked as one too: the coins of a sale or withdrawal can reach
/// the scoreboard after the period it was seen in was stored.</item>
/// </list>
/// </summary>
public static class KillCoinTracker
{
    /// <summary>Readings further apart are no baseline (time away, a missed update).</summary>
    public static readonly TimeSpan MaxReadingGap = TimeSpan.FromMinutes(2);
    /// <summary>About twice the best claimed kill coin rate (Ghosts, 7.2M/h): a faster rise is another coin source.</summary>
    public const double MaxCoinsPerHour = 15_000_000;
    /// <summary>Readings closer than this are capped as if they were this far apart (one kill can pay a few thousand coins).</summary>
    public static readonly TimeSpan MinCapInterval = TimeSpan.FromSeconds(10);
    /// <summary>A purse gain this soon after another coin source (<see cref="Models.ExtractedInfo.LastCoinSourceAt"/>) is no kill coins.</summary>
    public static readonly TimeSpan CoinSourceAftermath = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Chat lines of coin income that is not a kill (formatting stripped). The bazaar line is verified (PurchaseParser); the
    /// others are UNVERIFIED wordings, a miss only leaves the views and the rate cap as guards.
    /// </summary>
    private static readonly Regex CoinChat = new(
        @"^(?:\[Bazaar\]|\[Auction\]|\[Bank\]|You collected .*coins|You (?:have )?(?:withdrawn|deposited) |(?:Withdrew|Deposited) .*coins"
        + @"|Trade completed with|You sold .* for |Sold .* for .*coins)|coins? from selling",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Books the purse increase from the previous reading (<see cref="Models.ExtractedInfo.Purse"/>, taken at
    /// <see cref="Models.ExtractedInfo.CurrentLocationSeenAt"/>) to <paramref name="purse"/>. Call before the reading is stored.
    /// </summary>
    public static void Track(UpdateArgs args, long purse, bool serverChanged, ILogger logger)
    {
        var info = args.currentState.ExtractedInfo;
        var gain = purse - info.Purse;
        if (gain <= 0 || info.Purse <= 0 || !IsTracked(args, serverChanged))
            return;
        var elapsed = UpdateClock.Now(args) - info.CurrentLocationSeenAt;
        if (elapsed < TimeSpan.Zero || elapsed > MaxReadingGap)
            return;
        if (InCoinSourceAftermath(args))
        {
            // books the sign without moving the aftermath: grinding on after a withdrawal counts again later
            BookCoinSource(args);
            return;
        }
        if (gain > Cap(elapsed))
        {
            MarkCoinSource(args);
            logger.LogInformation("Purse jump of {gain} in {seconds}s for {playerId} at {location} is no kill coins", gain,
                (int)elapsed.TotalSeconds, args.currentState.PlayerId, info.CurrentLocation);
            return;
        }
        ItemCountMath.Add(args.currentState.ItemsCollectedRecently, PseudoItems.PURSE_GAIN, gain);
    }

    /// <summary>Marks the period when the opened view can pay coins into the purse (see <see cref="CollectionListener.IsCoinView"/>).</summary>
    public static void MarkCoinSourceView(UpdateArgs args)
    {
        if (CollectionListener.IsCoinView(args.msg.Chest) && IsGrindPeriod(args))
            MarkCoinSource(args);
    }

    /// <summary>Marks the period for a chat line of coin income other than kills (see <see cref="IsCoinChat"/>).</summary>
    public static void MarkCoinSourceChat(UpdateArgs args, string? line)
    {
        if (IsCoinChat(line) && IsGrindPeriod(args))
            MarkCoinSource(args);
    }

    /// <summary>True for a chat line of coin income that is not a kill (bazaar, auction, bank, trade, NPC sale).</summary>
    public static bool IsCoinChat(string? line)
        => !string.IsNullOrEmpty(line) && CoinChat.IsMatch(PurchaseParser.StripFormatting(line).Trim());

    /// <summary>The largest purse gain that can be kill coins after <paramref name="elapsed"/>.</summary>
    internal static double Cap(TimeSpan elapsed)
        => MaxCoinsPerHour * Math.Max(elapsed.TotalHours, MinCapInterval.TotalHours);

    private static bool IsTracked(UpdateArgs args, bool serverChanged)
    {
        var area = ScoreboardParser.ExtractArea(args.msg.Scoreboard ?? []);
        // a gain across a zone or server change may have been paid anywhere
        return !serverChanged && area != null && area == args.currentState.ExtractedInfo.CurrentLocation && IsGrindPeriod(args);
    }

    private static bool IsGrindPeriod(UpdateArgs args)
        => ScheduledChanges.IsOn(ScheduledChanges.KillCoinsFrom) && !args.currentState.ExtractedInfo.OnAlphaNetwork
            && KillCoins.IsGrindZone(args.currentState.ExtractedInfo.CurrentLocation);

    private static bool InCoinSourceAftermath(UpdateArgs args)
    {
        var since = ReceivedAtGuard.BaseTime(args) - args.currentState.ExtractedInfo.LastCoinSourceAt;
        return since >= TimeSpan.Zero && since <= CoinSourceAftermath;
    }

    private static void MarkCoinSource(UpdateArgs args)
    {
        BookCoinSource(args);
        args.currentState.ExtractedInfo.LastCoinSourceAt = ReceivedAtGuard.BaseTime(args);
    }

    private static void BookCoinSource(UpdateArgs args)
        => ItemCountMath.Add(args.currentState.ItemsCollectedRecently, PseudoItems.COIN_SOURCE, 1);
}
