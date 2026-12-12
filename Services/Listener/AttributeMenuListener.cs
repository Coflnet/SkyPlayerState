using System.Linq;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Services;

public class AttributeMenuListener : UpdateListener
{
    /// <inheritdoc/>
    public override async Task Process(UpdateArgs args)
    {
        var chestView = args.msg.Chest;
        if (chestView.Name != "Attribute Menu")
            return;
        if (!ReceivedAtGuard.TryClaim(args, ReceivedAtGuard.Attributes))
            return;
        foreach (var shard in chestView.Items.Take(54))
        {
            if (shard?.Description?.Contains("Enabled:") != true || shard.ItemName is not { } fullName)
                continue;
            var separator = fullName.LastIndexOf(' ');
            if (separator <= 2 || !RomanLevel.TryParse(fullName[(separator + 1)..], out var level))
                continue;
            var name = fullName[2..separator].Trim();
            args.currentState.ExtractedInfo.AttributeLevel ??= [];
            args.currentState.ExtractedInfo.AttributeLevel[name] = level;
        }
    }
}