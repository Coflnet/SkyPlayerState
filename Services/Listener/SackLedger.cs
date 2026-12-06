using System;
using System.Collections.Generic;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Keeps <see cref="ExtractedInfo.SackCounts"/> from the "[Sacks]" chat notifications. Without a baseline it is a lower
/// bound of the sack content: adds raise it, removes lower it, and it never drops below 0.
/// </summary>
public static class SackLedger
{
    /// <summary>The same notification text arriving again within this window is a redelivery, not a second change.</summary>
    internal static readonly TimeSpan RedeliveryWindow = TimeSpan.FromSeconds(10);

    /// <summary>Applies one notification; returns false when it was skipped (anonymous state or redelivery).</summary>
    public static bool Apply(StateObject state, string messageText, DateTime receivedAt, IReadOnlyList<(string Tag, long Count)> entries)
    {
        if (StateObject.IsAnonymous(state.PlayerId))
            return false;
        var info = state.ExtractedInfo;
        if (IsRedelivery(info, messageText, receivedAt))
            return false;
        info.LastSackMessage = messageText;
        info.LastSackMessageAt = receivedAt;
        StartNewLedgerOnProfileChange(info);
        foreach (var (tag, count) in entries)
            info.SackCounts[tag] = Math.Max(0, info.SackCounts.GetValueOrDefault(tag) + count);
        return true;
    }

    private static bool IsRedelivery(ExtractedInfo info, string messageText, DateTime receivedAt)
        => info.LastSackMessage == messageText && receivedAt >= info.LastSackMessageAt
            && receivedAt - info.LastSackMessageAt <= RedeliveryWindow;

    private static void StartNewLedgerOnProfileChange(ExtractedInfo info)
    {
        if (info.SackProfileId == info.CurrentProfileId)
            return;
        info.SackCounts = new();
        info.SackProfileId = info.CurrentProfileId;
    }
}
