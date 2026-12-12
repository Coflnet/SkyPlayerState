using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Writes <see cref="ExtractedInfo.Composter"/> from the "Composter" and "Composter Upgrades" menus for every player
/// (the advisor and <c>ComposterTask</c> read it). Anonymous senders are handled by the state write guard, the alpha
/// network is skipped.
/// </summary>
public class ComposterListener : UpdateListener
{
    /// <summary>Enrichment only, a failure must not drop the inventory update</summary>
    public override bool Optional => true;

    /// <inheritdoc/>
    public override Task Process(UpdateArgs args)
    {
        if (args.msg.Kind != UpdateMessage.UpdateKind.INVENTORY || args.msg.Chest?.Items == null || IsAlphaNetwork(args))
            return Task.CompletedTask;
        var title = MenuTitleNormalizer.StripColors(args.msg.Chest.Name ?? "").Trim();
        if (title == ComposterParser.MenuTitle)
            Store(args, ReceivedAtGuard.Composter, ComposterParser.ApplyMenu);
        else if (title == ComposterParser.UpgradesTitle)
            Store(args, ReceivedAtGuard.ComposterUpgrades, ComposterParser.ApplyUpgrades);
        return Task.CompletedTask;
    }

    private delegate bool Apply(Composter target, IReadOnlyList<Item> items, DateTime seenAt);

    private void Store(UpdateArgs args, string guardKey, Apply apply)
    {
        var info = args.currentState.ExtractedInfo;
        var seenAt = ReceivedAtGuard.BaseTime(args); // capped: another pod's clock can run ahead
        // parse into a copy so an unreadable menu leaves nothing half written
        var updated = info.Composter?.Copy() ?? new Composter();
        if (!apply(updated, args.msg.Chest.Items, seenAt))
            return;
        if (!ReceivedAtGuard.TryClaim(args, guardKey))
            return; // an older view must not replace the newer saved one
        info.Composter = updated;
        Logger.LogDebug("Read composter menu {key} of {playerId}", guardKey, args.currentState.PlayerId);
    }
}
