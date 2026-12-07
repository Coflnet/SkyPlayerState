using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Keeps last-write-wins listeners from letting an older update overwrite a newer one. An update can reach Kafka late
/// (SkyApi defers some inventory updates until the user id is known), <see cref="UpdateMessage.ReceivedAt"/> is when the
/// mod's request started and so gives the real order. Every overwriting listener claims its data key here before writing,
/// see <see cref="StateObject.DataReceivedAt"/>.
/// </summary>
public static class ReceivedAtGuard
{
    public const string Inventory = "inventory";
    public const string RecentViews = "recentViews";
    public const string Pets = "pets";
    public const string Forge = "forge";
    public const string KatStatus = "katStatus";
    public const string Attributes = "attributes";
    public const string ElectionVote = "electionVote";
    public const string BoosterCookie = "boosterCookie";
    public const string Huntaxe = "huntaxe";
    public const string HuntingToolkit = "huntingToolkit";
    public const string Skills = "skills";
    public const string Composter = "composter";
    public const string ComposterUpgrades = "composterUpgrades";
    public const string StoragePrefix = "storage:";
    public const string AccessoryBagPrefix = "accessoryBag:";

    /// <summary>Per chest and per bag page keys are bounded by the oldest ones being dropped past this count.</summary>
    public const int MaxTrackedKeys = 512;

    /// <summary>
    /// True when the update may write the data of <paramref name="key"/>: it is not older than the data stored last.
    /// The time is remembered then. A default <see cref="UpdateMessage.ReceivedAt"/> is unknown and always applies.
    /// </summary>
    public static bool TryClaim(UpdateArgs args, string key)
        => TryClaim(args.currentState, key, args.msg.ReceivedAt);

    /// <inheritdoc cref="TryClaim(UpdateArgs, string)"/>
    public static bool TryClaim(StateObject state, string key, DateTime receivedAt)
    {
        if (receivedAt == default)
            return true;
        var claimed = state.DataReceivedAt ??= new();
        if (claimed.TryGetValue(key, out var stored) && receivedAt < stored)
            return false;
        claimed[key] = Clamp(receivedAt);
        if (claimed.Count > MaxTrackedKeys)
            DropOldest(claimed);
        return true;
    }

    /// <summary>How far ahead of this pod's clock a stamp may be before it is treated as clock skew of the sender.</summary>
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromSeconds(5);

    /// <summary>A stamp from a pod with a fast clock must not lock the key against every real update, so it is capped.</summary>
    private static DateTime Clamp(DateTime receivedAt)
    {
        var limit = DateTime.UtcNow + MaxClockSkew;
        return receivedAt < limit ? receivedAt : limit;
    }

    /// <summary>
    /// The time a duration read from the upload ("remaining 5m") counts from: when the mod's request started, so a
    /// deferred upload does not shift it. Now when that time is unknown (default) or in the future (clock skew).
    /// </summary>
    public static DateTime BaseTime(UpdateArgs args)
    {
        var now = DateTime.UtcNow;
        var received = args.msg.ReceivedAt;
        return received == default || received > now ? now : received;
    }

    private static void DropOldest(Dictionary<string, DateTime> claimed)
    {
        foreach (var key in claimed.OrderBy(c => c.Value).Take(claimed.Count - MaxTrackedKeys).Select(c => c.Key).ToList())
            claimed.Remove(key);
    }
}
