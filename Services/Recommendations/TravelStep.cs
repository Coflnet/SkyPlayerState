using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Where a travel step takes the player: the island to be on, the warp that gets there and optionally the zones that count.</summary>
/// <param name="Zones">When set the player must be in one of these scoreboard zones, the island alone is not close enough.</param>
public sealed record TravelDestination(string Island, string Label, string WarpCommand, IReadOnlyCollection<string> Zones = null);

/// <summary>The latest known place of the player and when it was seen.</summary>
public sealed record KnownLocation(string Island, string Zone, DateTime SeenAt);

/// <summary>
/// "Warp to the Garden" steps. A step is done when the latest known location (scoreboard zone, or the tab list's
/// island when that is newer) is the destination and was seen within <see cref="FreshnessWindow"/>, or when a menu
/// that only opens at the destination was seen within that window (the menu proves the place even when the
/// location readings are late or missing). With an unknown or stale location it stays todo, and warping while
/// already there is harmless.
/// </summary>
public static class TravelStep
{
    /// <summary>A location reading older than this no longer proves where the player is.</summary>
    public static readonly TimeSpan FreshnessWindow = TimeSpan.FromMinutes(5);

    public static readonly TravelDestination Hub = new("Hub", "the Hub", "/warp hub");
    public static readonly TravelDestination Forge = new("Dwarven Mines", "the Forge", "/warp forge", ["Forge", "The Forge", "The Great Forge", "Forge Basin"]);
    public static readonly TravelDestination Garden = new("Garden", "the Garden", "/warp garden");
    public static readonly TravelDestination PrivateIsland = new("Private Island", "your Island", "/is");

    private const string PrivateIslandZone = "Your Island";

    /// <summary>A destination for a task's island and warp, or null when the task knows neither.</summary>
    public static TravelDestination For(string island, string warp)
    {
        if (string.IsNullOrEmpty(warp))
            return null;
        var known = new[] { Hub, Forge, Garden, PrivateIsland }.FirstOrDefault(d => d.WarpCommand == warp && d.Zones == null);
        if (known != null)
            return known;
        var label = island == null ? "the task location" : SkyblockZones.TravelLabel(island);
        return new TravelDestination(island, label, warp);
    }

    /// <summary>
    /// The "Warp to ..." step: done when the player is there, todo (with the warp as click) otherwise.
    /// <paramref name="menu"/> is a menu that only opens at the destination; seeing it recently also counts.
    /// </summary>
    public static GuideStep Step(TravelDestination destination, RecommendationContext ctx, DestinationMenu menu = null) => new()
    {
        Text = $"Warp to {destination.Label}",
        OnClick = destination.WarpCommand,
        Status = IsThere(destination, ctx, menu) ? GuideStepStatus.Done : GuideStepStatus.Todo
    };

    /// <summary>True when the player was recently seen at the destination, or recently opened <paramref name="menu"/>.</summary>
    public static bool IsThere(TravelDestination destination, RecommendationContext ctx, DestinationMenu menu = null)
        => RecentMenu.SeenRecently(menu, ctx) || LocatedAt(destination, ctx);

    /// <summary>True when the latest fresh scoreboard zone of the player is <paramref name="zone"/>.</summary>
    public static bool IsInZone(string zone, RecommendationContext ctx)
    {
        var location = LocationOf(ctx.Info);
        if (location?.Zone == null || string.IsNullOrEmpty(zone))
            return false;
        if (ctx.Now - location.SeenAt > FreshnessWindow || ctx.IsStale(location.SeenAt))
            return false;
        return string.Equals(location.Zone, SkyblockZones.Canonical(zone), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when the player was recently seen on a known island other than <paramref name="island"/>.</summary>
    public static bool IsOnOtherIsland(string island, RecommendationContext ctx)
    {
        var location = LocationOf(ctx.Info);
        if (location?.Island == null || island == null)
            return false;
        if (ctx.Now - location.SeenAt > FreshnessWindow || ctx.IsStale(location.SeenAt))
            return false;
        return location.Island != island;
    }

    private static bool LocatedAt(TravelDestination destination, RecommendationContext ctx)
    {
        var location = LocationOf(ctx.Info);
        if (location == null || destination.Island == null)
            return false;
        if (ctx.Now - location.SeenAt > FreshnessWindow || ctx.IsStale(location.SeenAt))
            return false;
        if (destination.Zones != null)
            return location.Zone != null && destination.Zones.Contains(location.Zone);
        return location.Island == destination.Island;
    }

    /// <summary>
    /// The scoreboard zone, unless the tab list named another island more recently; null when nothing was ever seen.
    /// A newer tab reading of the zone's own island keeps the zone (the tab only knows islands) and confirms it at
    /// the tab's time.
    /// </summary>
    public static KnownLocation LocationOf(ExtractedInfo info)
    {
        if (info == null)
            return null;
        var zoneLocation = ZoneLocation(info);
        if (string.IsNullOrEmpty(info.CurrentIsland) || info.CurrentIslandAt <= info.CurrentLocationSeenAt)
            return zoneLocation;
        if (zoneLocation != null && zoneLocation.Island == info.CurrentIsland)
            return zoneLocation with { SeenAt = info.CurrentIslandAt };
        return new KnownLocation(info.CurrentIsland, null, info.CurrentIslandAt);
    }

    private static KnownLocation ZoneLocation(ExtractedInfo info)
    {
        var zone = SkyblockZones.Canonical(info.CurrentLocation);
        if (string.IsNullOrEmpty(zone) || zone == "Unknown")
            return null;
        return new KnownLocation(IslandOfZone(zone, info.CurrentIsland), zone, info.CurrentLocationSeenAt);
    }

    private static string IslandOfZone(string zone, string tabIsland)
    {
        if (zone == PrivateIslandZone)
            return PrivateIsland.Island;
        return SkyblockZones.IslandOf(zone) ?? tabIsland;
    }

    /// <summary>The command of the first step that is not done, else <paramref name="current"/> (also when that step has no command).</summary>
    public static string NextClick(IEnumerable<GuideStep> steps, string current)
        => steps.FirstOrDefault(s => s.Status != GuideStepStatus.Done)?.OnClick ?? current;
}
