using System;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// A menu that can only be opened at one place, so seeing it proves where the player is and that an "Open ..." step
/// was done. <paramref name="DataKey"/> is the <see cref="ReceivedAtGuard"/> key its listener claims, when there is
/// one: it outlives the three <see cref="StateObject.RecentViews"/>.
/// </summary>
public sealed record DestinationMenu(string Title, string DataKey = null);

/// <summary>When a destination menu was last seen, from the recent chest views and the listener's claim time.</summary>
public static class RecentMenu
{
    public static readonly DestinationMenu Forge = new("The Forge", ReceivedAtGuard.Forge);
    /// <summary>Kat's menu; her "[NPC] Kat:" chat lines (only while talking to her) claim the same key.</summary>
    public static readonly DestinationMenu Kat = new("Pet Sitter", ReceivedAtGuard.KatStatus);
    public static readonly DestinationMenu Composter = new("Composter", ReceivedAtGuard.Composter);
    public static readonly DestinationMenu ComposterUpgrades = new("Composter Upgrades", ReceivedAtGuard.ComposterUpgrades);

    /// <summary>The latest time the menu was seen, null when never (or not among the recent views and without a claim).</summary>
    public static DateTime? SeenAt(StateObject state, DestinationMenu menu)
    {
        if (state == null || menu == null)
            return null;
        var viewed = LatestView(state, menu.Title);
        var claimed = Claimed(state, menu.DataKey);
        if (viewed == null)
            return claimed;
        return claimed == null || viewed > claimed ? viewed : claimed;
    }

    /// <summary>True when the menu was seen within <see cref="TravelStep.FreshnessWindow"/> and after the first login.</summary>
    public static bool SeenRecently(DestinationMenu menu, RecommendationContext ctx)
    {
        var seen = SeenAt(ctx.State, menu);
        if (seen == null)
            return false;
        return ctx.Now - seen.Value <= TravelStep.FreshnessWindow && !ctx.IsStale(seen.Value);
    }

    private static DateTime? LatestView(StateObject state, string title)
    {
        var views = state.RecentViews?.ToArray() ?? [];
        var matching = views.Where(v => v != null && v.Name == title && v.OpenedAt != default).Select(v => v.OpenedAt).ToList();
        return matching.Count == 0 ? null : matching.Max();
    }

    private static DateTime? Claimed(StateObject state, string key)
    {
        if (key == null || state.DataReceivedAt == null)
            return null;
        return state.DataReceivedAt.TryGetValue(key, out var at) ? at : null;
    }
}
