using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

public class TradeInfoListener : UpdateListener
{
    // Informational chat must never prevent an inventory save.
    public override bool Optional => true;

    public override Task Process(UpdateArgs args)
    {
        const string tradePrefix = "You                  ";
        var chest = args.msg.Chest;
        if (args.msg.ReceivedAt < DateTime.UtcNow.AddSeconds(-30) || args.OutOfOrderView
            || chest?.Name?.StartsWith(tradePrefix) != true)
            return Task.CompletedTask;

        var previousChest = args.currentState.RecentViews.Reverse().Skip(1).FirstOrDefault();
        TradeDetect.ParseTradeWindow(chest, out _, out var received);
        TradeDetect.ParseTradeWindow(previousChest?.Name == chest.Name ? previousChest : null, out _, out var previous);

        foreach (var item in received)
        {
            // Match each stack once, including its lore so a changed offer is visible.
            var index = previous.FindIndex(p => p.Tag == item.Tag && p.ItemName == item.ItemName
                && p.Count == item.Count && p.Description == item.Description);
            if (index >= 0)
            {
                previous.RemoveAt(index);
                continue;
            }

            var link = string.IsNullOrWhiteSpace(item.Tag) ? null : "https://sky.coflnet.com/item/" + item.Tag;
            args.SendMessage($"Item: {item.ItemName} x{item.Count} showed up in trade window",
                link, link == null ? null : "open on website", new { hover = Hover(item) });
        }
        return Task.CompletedTask;
    }

    internal static string Hover(Item item)
    {
        var hover = item.ItemName ?? "";
        if (!string.IsNullOrWhiteSpace(item.Description))
            hover += "\n" + item.Description;
        return string.IsNullOrWhiteSpace(item.Tag) ? hover : hover + "\n\n§7Click to open on website";
    }
}
