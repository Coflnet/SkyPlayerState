using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Writes <see cref="ExtractedInfo.Bank"/> of the current profile from the bank menus (see <see cref="BankParser"/>).
/// Anonymous senders are handled by the state write guard, the alpha network is skipped and the profile must be known.
/// </summary>
public class BankListener : UpdateListener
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
        if (title is not (BankParser.MenuTitle or BankParser.PersonalTitle or BankParser.CoOpTitle or BankParser.DepositTitle))
            return Task.CompletedTask;
        Store(args, info, title);
        return Task.CompletedTask;
    }

    private void Store(UpdateArgs args, ExtractedInfo info, string title)
    {
        var seenAt = ReceivedAtGuard.BaseTime(args); // capped: another pod's clock can run ahead
        // parse into a copy so an unreadable menu leaves nothing half written
        var updated = info.Bank.TryGetValue(info.CurrentProfileId, out var known) ? new BankReading(known) : new BankReading();
        if (!Apply(updated, title, args.msg.Chest.Items!, seenAt))
            return;
        info.Bank[info.CurrentProfileId] = updated;
        Logger.LogDebug("Read bank menu {title} of {playerId}", title, args.currentState.PlayerId);
    }

    private static bool Apply(BankReading target, string title, IReadOnlyList<Item?>? items, DateTime seenAt) => title switch
    {
        BankParser.MenuTitle => BankParser.ApplyMenu(target, items, seenAt),
        BankParser.DepositTitle => BankParser.ApplyDeposit(target, items, seenAt),
        _ => BankParser.ApplyAccount(target, BankParser.IsPersonal(title), items, seenAt)
    };
}
