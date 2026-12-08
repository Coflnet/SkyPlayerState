using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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

    /// <summary>How many applied notifications are remembered; one chat batch holds at most a few of them.</summary>
    internal const int RememberedMessages = 8;

    /// <summary>What <see cref="Apply"/> did with a notification.</summary>
    public enum ApplyResult
    {
        /// <summary>Added to the ledger.</summary>
        Applied,
        /// <summary>The same text arrived within <see cref="RedeliveryWindow"/>: not a second change.</summary>
        Redelivery,
        /// <summary>The state has no player, the ledger is not kept.</summary>
        Anonymous
    }

    /// <summary>Applies one notification and tells whether it was applied, a redelivery or for an anonymous state.</summary>
    public static ApplyResult Apply(StateObject state, string messageText, DateTime receivedAt, IReadOnlyList<(string Tag, long Count)> entries)
    {
        if (StateObject.IsAnonymous(state.PlayerId))
            return ApplyResult.Anonymous;
        var info = state.ExtractedInfo;
        var hash = Hash(messageText);
        if (IsRedelivery(info, hash, receivedAt))
            return ApplyResult.Redelivery;
        Remember(info, hash, receivedAt);
        StartNewLedgerOnProfileChange(info);
        foreach (var (tag, count) in entries)
            info.SackCounts[tag] = Math.Max(0, info.SackCounts.GetValueOrDefault(tag) + count);
        return ApplyResult.Applied;
    }

    /// <summary>A stable hash of the text (the state keeps hashes, not the texts); string.GetHashCode differs per process.</summary>
    internal static long Hash(string text)
        => BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? "")), 0);

    private static bool IsRedelivery(ExtractedInfo info, long hash, DateTime receivedAt)
        => (info.RecentSackMessages ?? []).Any(m => m.Hash == hash && (receivedAt - m.At).Duration() <= RedeliveryWindow);

    /// <summary>Keeps the marks of the window around the newest message, at most <see cref="RememberedMessages"/>.</summary>
    private static void Remember(ExtractedInfo info, long hash, DateTime receivedAt)
    {
        var newest = receivedAt > info.LastSackMessageAt ? receivedAt : info.LastSackMessageAt;
        info.LastSackMessageAt = newest;
        info.RecentSackMessages = (info.RecentSackMessages ?? [])
            .Append(new SackMessageMark { Hash = hash, At = receivedAt })
            .Where(m => newest - m.At <= RedeliveryWindow)
            .OrderBy(m => m.At)
            .TakeLast(RememberedMessages)
            .ToList();
    }

    private static void StartNewLedgerOnProfileChange(ExtractedInfo info)
    {
        if (info.SackProfileId == info.CurrentProfileId)
            return;
        info.SackCounts = new();
        info.SackProfileId = info.CurrentProfileId;
    }
}
