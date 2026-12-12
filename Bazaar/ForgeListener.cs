using System;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Bazaar;

public class ForgeListener : UpdateListener
{
    public override async Task Process(UpdateArgs args)
    {
        if (args.msg.Chest?.Name != "The Forge")
            return;

        if (!ReceivedAtGuard.TryClaim(args, ReceivedAtGuard.Forge))
            return;

        var seenAt = ReceivedAtGuard.BaseTime(args);
        var slots = args.msg.Chest.Items.Take(ForgeMenuParser.SlotArea).Where(ForgeMenuParser.IsUsable)
            .Select(i => new ForgeItem
            {
                ItemName = i.ItemName!,
                ForgeEnd = ParseTimeFromDescription(i, seenAt),
                Tag = i.Tag
            }).ToList();

        var info = args.currentState.ExtractedInfo;
        info.ForgeItems = slots;
        if (!IsAlphaNetwork(args) && info.CurrentProfileId != Guid.Empty) // the profile is unknown right after a switch
            info.ForgeSlots[info.CurrentProfileId] = ForgeMenuParser.Reading(args.msg.Chest.Items, [.. slots], seenAt);
    }

    public DateTime ParseTimeFromDescription(Item i, DateTime? baseTime = null)
    {
        var now = baseTime ?? DateTime.UtcNow;
        // example: §7Time Remaining: §a55m 6s
        // optional hours: §7Time Remaining: §a4h 11m for item §5Refined Mithril
        var timeMatch = System.Text.RegularExpressions.Regex.Match(i.Description!, @"§7Time Remaining: §a(?:(\d+)d\s*)?(?:(\d+)h\s*)?(?:(\d+)m\s*)?(?:(\d+)s)?");
        if (timeMatch.Success)
        {
            int days = timeMatch.Groups[1].Success ? int.Parse(timeMatch.Groups[1].Value) : 0;
            int hours = timeMatch.Groups[2].Success ? int.Parse(timeMatch.Groups[2].Value) : 0;
            int minutes = timeMatch.Groups[3].Success ? int.Parse(timeMatch.Groups[3].Value) : 0;
            int seconds = timeMatch.Groups[4].Success ? int.Parse(timeMatch.Groups[4].Value) : 0;
            var parsed = now.AddDays(days).AddHours(hours).AddMinutes(minutes).AddSeconds(seconds);
            Logger.LogDebug("Parsed forge item time: {time} for item {item}", parsed, i.ItemName);
            return parsed;
        }
        else if (i.Tag == null)
            return default;
        else if (i.Description?.Contains("Completed") ?? false)
        {
            return now.AddMinutes(-1);
        }
        else
        {
            Logger.LogWarning("Failed to parse time from description: {description} for item {item}", i.Description, i.ItemName);
            // Fallback if no time is found, could be an error or a default value
            return now.AddMinutes(30);
        }

    }
}
