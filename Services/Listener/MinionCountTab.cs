using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>Reads the "Minions: 26/26" tab widget line (placed minions / unlocked slots).</summary>
public static class MinionCountTab
{
    private static readonly Regex Line = new(@"^\s*Minions:\s*(?<placed>\d{1,3})\s*/\s*(?<max>\d{1,3})\s*$", RegexOptions.Compiled);
    private static readonly Regex ColorCodes = new("§.", RegexOptions.Compiled);

    /// <summary>The first plausible reading in the upload, null when the widget is not shown.</summary>
    public static (int Placed, int Max)? Parse(IEnumerable<string?>? tab)
    {
        if (tab == null)
            return null;
        foreach (var raw in tab)
        {
            if (raw == null)
                continue;
            var match = Line.Match(ColorCodes.Replace(raw, string.Empty));
            if (match.Success && TryRead(match, out var reading))
                return reading;
        }
        return null;
    }

    private static bool TryRead(Match match, out (int, int) reading)
    {
        var placed = int.Parse(match.Groups["placed"].Value);
        var max = int.Parse(match.Groups["max"].Value);
        reading = (placed, max);
        return max > 0 && placed <= max;
    }

    /// <summary>Stores the reading for the profile; only moves forward in time.</summary>
    public static void Store(ExtractedInfo info, Guid profileId, (int Placed, int Max) reading, DateTime at)
    {
        info.MinionCounts ??= new();
        if (info.MinionCounts.TryGetValue(profileId, out var known) && known.SeenAt >= at)
            return;
        info.MinionCounts[profileId] = new MinionCountReading { Placed = reading.Placed, Max = reading.Max, SeenAt = at };
    }
}
