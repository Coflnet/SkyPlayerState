using System;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// When an update happened: the clock of the period tracking (period start and end, the zone, island, floor and claim
/// stamps they are compared with). Updates are processed in consumer batches, so messages the mod sent seconds apart
/// are handled within the same millisecond; on the processing clock the period between them shrank to 0-1 ms and kept
/// its items (production 2026-12-07: a 1 ms Mangrove period of 5.7K coins read 2.14B/h "over 0s", 20 of one player's
/// 341 periods were shorter than a second). The message time keeps their real spacing.
/// </summary>
public static class UpdateClock
{
    /// <summary>
    /// <see cref="ReceivedAtGuard.BaseTime"/> (the start of the mod's request, the processing time when unknown or in the
    /// future), never before the running period's start: an update SkyApi delivered late is booked into the period
    /// running now, which must not end before it began.
    /// </summary>
    public static DateTime Now(UpdateArgs args)
    {
        var at = ReceivedAtGuard.BaseTime(args);
        var periodStart = args.currentState.ExtractedInfo.LastLocationChange;
        return at < periodStart ? periodStart : at;
    }
}
