using System;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Records every placed minion menu a player with a non-anonymous state opens, per profile (see <see cref="IPlacedMinionStore"/>).
/// Passive: it needs no advisor use. Anonymous states and the alpha network are skipped, the profile must be known.
/// </summary>
public class PlacedMinionListener : UpdateListener
{
    /// <summary>Enrichment only, a failure must not drop the inventory update</summary>
    public override bool Optional => true;

    /// <inheritdoc/>
    public override async Task Process(UpdateArgs args)
    {
        if (!CanStore(args))
            return;
        if (args.msg.Kind == UpdateMessage.UpdateKind.Tab)
        {
            StoreCount(args);
            return;
        }
        if (args.msg.Kind != UpdateMessage.UpdateKind.INVENTORY)
            return;
        var chest = args.msg.Chest;
        var position = PositionOf(chest);
        var seenAt = SeenAt(args.msg);
        var minion = PlacedMinionParser.Parse(chest?.Items, position, seenAt)
                     ?? MinionChest.Parse(chest, position, seenAt);
        if (minion == null)
            return;
        var info = args.currentState.ExtractedInfo;
        // The advisor caches rows by this profile's seen time. Only advance it and the scan once the row is acknowledged.
        await args.GetService<IPlacedMinionStore>().Record(info.CurrentProfileId, minion);
        MinionScans.Opened(info, minion); // before MarkSeen, it reads the previous seen time
        MarkSeen(info, minion.SeenAt);
        Logger.LogDebug("Recorded {tag} of {playerId} at {position}", minion.GeneratorTag, args.currentState.PlayerId, minion.Position);
    }

    private static void StoreCount(UpdateArgs args)
    {
        if (MinionCountTab.Parse(args.msg.Tab) is not { } reading)
            return;
        var info = args.currentState.ExtractedInfo;
        if (IsOnAnotherIsland(info))
            return;
        MinionCountTab.Store(info, info.CurrentProfileId, reading, SeenAt(args.msg));
        MinionScans.FinishIfComplete(info, info.CurrentProfileId);
    }

    /// <summary>The widget shows the island the player is on: another player's island or a different world has other numbers. An unknown location counts as the own island.</summary>
    private static bool IsOnAnotherIsland(ExtractedInfo info)
        => Recommendations.TravelStep.LocationOf(info)?.Island is { } island && island != Recommendations.TravelStep.PrivateIsland.Island;

    /// <summary>Lets the advisor know minions exist without reading the table; only moves forward.</summary>
    private static void MarkSeen(ExtractedInfo info, DateTime seenAt)
    {
        info.MinionsSeenAt ??= new();
        if (info.MinionsSeenAt.TryGetValue(info.CurrentProfileId, out var known) && known >= seenAt)
            return;
        info.MinionsSeenAt[info.CurrentProfileId] = seenAt;
    }

    private static bool CanStore(UpdateArgs args)
        => !string.IsNullOrEmpty(args.msg.UserId) && !StateObject.IsAnonymous(args.currentState.PlayerId) && !IsAlphaNetwork(args)
           && args.currentState.ExtractedInfo.CurrentProfileId != Guid.Empty
           && ReceivedAtGuard.IsAtOrAfterProfileSwitch(args.currentState, args.msg.ReceivedAt);

    internal const double MinY = -64, MaxY = 320;

    /// <summary>Null for a missing or implausible position (non-finite, or outside the world height), the signature key is used then.</summary>
    internal static MinionPosition? PositionOf(ChestView? chest)
    {
        if (chest?.Position is not { } p || !IsPlausible(p))
            return null;
        return new MinionPosition((int)Math.Floor(p.X), (int)Math.Floor(p.Y), (int)Math.Floor(p.Z));
    }

    private static bool IsPlausible(Coflnet.Sky.Core.BlockPos p)
        => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z) && p.Y >= MinY && p.Y <= MaxY
           && Math.Abs(p.X) < int.MaxValue && Math.Abs(p.Z) < int.MaxValue;

    private static DateTime SeenAt(UpdateMessage msg) => msg.ReceivedAt == default ? DateTime.UtcNow : msg.ReceivedAt;
}
