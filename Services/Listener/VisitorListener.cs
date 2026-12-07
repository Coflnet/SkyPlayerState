using System;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Writes <see cref="ExtractedInfo.Visitors"/> of the current profile from a visitor's menu (its offer) and the Visitor's
/// Logbook (the arrival countdown), see <see cref="VisitorParser"/>, and drops an offer when the chat says its visitor was
/// served ("OFFER ACCEPTED with Duncan (RARE)"; the refuse wording is UNVERIFIED, a line that does not match changes nothing
/// and the offer expires anyway). Anonymous senders are handled by the state write guard, the alpha network is skipped and
/// the profile must be known.
/// </summary>
public class VisitorListener : UpdateListener
{
    /// <summary>Enrichment only, a failure must not drop the inventory update</summary>
    public override bool Optional => true;

    /// <inheritdoc/>
    public override Task Process(UpdateArgs args)
    {
        if (IsAlphaNetwork(args) || args.currentState.ExtractedInfo.CurrentProfileId == Guid.Empty)
            return Task.CompletedTask;
        if (args.msg.Kind == UpdateMessage.UpdateKind.INVENTORY)
            ProcessMenu(args);
        else if (args.msg.Kind == UpdateMessage.UpdateKind.CHAT)
            ProcessChat(args);
        return Task.CompletedTask;
    }

    private void ProcessMenu(UpdateArgs args)
    {
        var chest = args.msg.Chest;
        if (chest?.Items == null)
            return;
        var title = MenuTitleNormalizer.StripColors(chest.Name ?? "").Trim();
        if (title != VisitorParser.LogbookTitle && !VisitorParser.IsOfferMenu(chest.Items))
            return;
        var info = args.currentState.ExtractedInfo;
        var seenAt = ReceivedAtGuard.BaseTime(args); // capped: another pod's clock can run ahead
        // work on a copy so an unreadable menu leaves nothing half written
        var updated = info.Visitors.TryGetValue(info.CurrentProfileId, out var known) ? new VisitorsReading(known) : new VisitorsReading();
        if (!Apply(updated, title, chest, seenAt))
            return;
        info.Visitors[info.CurrentProfileId] = updated;
        Logger.LogDebug("Read visitor menu {title} of {playerId}", title, args.currentState.PlayerId);
    }

    private static bool Apply(VisitorsReading target, string title, ChestView chest, DateTime seenAt)
    {
        if (title == VisitorParser.LogbookTitle)
            return VisitorParser.ApplyLogbook(target, chest.Items, seenAt);
        var offer = VisitorParser.ReadOffer(title, chest.Items, seenAt);
        return offer != null && VisitorParser.Store(target, offer);
    }

    private static void ProcessChat(UpdateArgs args)
    {
        var info = args.currentState.ExtractedInfo;
        if (args.msg.ChatBatch == null || !info.Visitors.TryGetValue(info.CurrentProfileId, out var reading))
            return;
        var at = ReceivedAtGuard.BaseTime(args);
        foreach (var visitor in args.msg.ChatBatch.Select(VisitorParser.AcceptedVisitor).OfType<string>())
            VisitorParser.Forget(reading, visitor, at);
    }
}
