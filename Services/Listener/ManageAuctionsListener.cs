using System;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Stores how many own auctions run and wait to be claimed whenever the player opens "Manage Auctions", per profile
/// (<see cref="ExtractedInfo.AuctionSlots"/>). Anonymous states are dropped by the pipeline guard; the alpha network is
/// skipped and the profile must be known.
/// </summary>
public class ManageAuctionsListener : UpdateListener
{
    /// <summary>Enrichment only, a failure must not drop the inventory update</summary>
    public override bool Optional => true;

    /// <inheritdoc/>
    public override Task Process(UpdateArgs args)
    {
        if (!CanStore(args) || !ManageAuctionsParser.IsManageAuctions(args.msg.Chest?.Name))
            return Task.CompletedTask;
        var seenAt = ReceivedAtGuard.BaseTime(args);
        if (ManageAuctionsParser.Parse(args.msg.Chest!.Items, seenAt, args.currentState.McInfo?.Name) is { } reading)
            ManageAuctionsParser.Store(args.currentState.ExtractedInfo, args.currentState.ExtractedInfo.CurrentProfileId, reading);
        return Task.CompletedTask;
    }

    private static bool CanStore(UpdateArgs args)
        => args.msg.Kind == UpdateMessage.UpdateKind.INVENTORY && !IsAlphaNetwork(args)
           && args.currentState.ExtractedInfo.CurrentProfileId != Guid.Empty;
}
