using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Writes <see cref="ExtractedInfo.Greenhouse"/> of the current profile from the "Crop Diagnostics" and "All Mutations" menus
/// (see <see cref="GreenhouseParser"/>); the entry exists only once one of them proved a Greenhouse. Anonymous senders are
/// handled by the state write guard, the alpha network is skipped and the profile must be known.
/// </summary>
public class GreenhouseListener : UpdateListener
{
    /// <summary>Enrichment only, a failure must not drop the inventory update</summary>
    public override bool Optional => true;

    /// <inheritdoc/>
    public override Task Process(UpdateArgs args)
    {
        if (args.msg.Kind != UpdateMessage.UpdateKind.INVENTORY || args.msg.Chest?.Items == null || IsAlphaNetwork(args))
            return Task.CompletedTask;
        var info = args.currentState.ExtractedInfo;
        if (info.CurrentProfileId == Guid.Empty)
            return Task.CompletedTask;
        var title = MenuTitleNormalizer.StripColors(args.msg.Chest.Name ?? "").Trim();
        var kind = GreenhouseParser.Classify(title);
        if (kind != GreenhouseParser.MenuKind.None)
            Store(args, info, kind);
        return Task.CompletedTask;
    }

    private void Store(UpdateArgs args, ExtractedInfo info, GreenhouseParser.MenuKind kind)
    {
        var seenAt = ReceivedAtGuard.BaseTime(args); // capped: another pod's clock can run ahead
        // parse into a copy so an unreadable menu leaves nothing half written (and no empty entry behind)
        var updated = info.Greenhouse.TryGetValue(info.CurrentProfileId, out var known) ? new GreenhouseReading(known) : new GreenhouseReading();
        if (!Apply(updated, kind, args.msg.Chest.Items!, seenAt))
            return;
        info.Greenhouse[info.CurrentProfileId] = updated;
        Logger.LogDebug("Read greenhouse menu {kind} of {playerId}", kind, args.currentState.PlayerId);
    }

    private static bool Apply(GreenhouseReading target, GreenhouseParser.MenuKind kind, IReadOnlyList<Item?> items, DateTime seenAt)
        => kind == GreenhouseParser.MenuKind.Diagnostics
            ? GreenhouseParser.ApplyDiagnostics(target, items, seenAt)
            : GreenhouseParser.ApplyMutations(target, items, seenAt, GreenhouseCatalog.Embedded);
}
