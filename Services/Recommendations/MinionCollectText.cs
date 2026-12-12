using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Wording and small calculations of the minion collect recommendations.</summary>
public static class MinionCollectText
{
    /// <summary>"ENCHANTED_RAW_FISH" is "Enchanted Raw Fish"; a data suffix ("RAW_FISH:1") is dropped.</summary>
    public static string ItemName(string tag)
    {
        var words = tag.Split(':')[0].Split('_', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Select(w => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w.ToLowerInvariant())));
    }

    /// <summary>"3d 4h", "5h 20m", "12m".</summary>
    public static string Duration(TimeSpan span)
    {
        if (span.TotalDays >= 1)
            return $"{(int)span.TotalDays}d {span.Hours}h";
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m" : $"{Math.Max(1, (int)span.TotalMinutes)}m";
    }

    /// <summary>Coins the items of the minions are worth at the clean prices; null when no price is known.</summary>
    public static double? StoredValue(IEnumerable<PlacedMinion> minions, IReadOnlyDictionary<string, long> prices)
    {
        var total = minions.SelectMany(m => m.AllStorage).Sum(s => prices.TryGetValue(s.Tag, out var price) ? price * (double)s.Count : 0);
        return total > 0 ? total : null;
    }

    /// <summary>"1.2M", "340k", "950".</summary>
    public static string Coins(long coins) => coins switch
    {
        >= 1_000_000 => (coins / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (coins / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        _ => coins.ToString(CultureInfo.InvariantCulture)
    };

    /// <summary>"Derpy takes office Jan 11 07:15 UTC if elected".</summary>
    public static string TakesOffice(DateTime termStart)
        => $"Derpy takes office {termStart.ToString("MMM d HH:mm", CultureInfo.InvariantCulture)} UTC if elected";

    /// <summary>The skill ("MINING") whose minion items earn the most experience in <paramref name="claims"/>, null when nothing is known.</summary>
    public static string? TopSkill(IReadOnlyList<MinionClaim> claims, IMinionExperience experience)
        => TopSkillByExperience(claims, experience) ?? TopSkillByMinionType(claims);

    private static string? TopSkillByExperience(IReadOnlyList<MinionClaim> claims, IMinionExperience experience)
        => claims.SelectMany(c => c.Minion.AllStorage)
            .Select(s => (Xp: experience.Of(s.Tag), s.Count))
            .Where(e => e.Xp != null)
            .GroupBy(e => e.Xp!.Skill.ToUpperInvariant())
            .OrderByDescending(g => g.Sum(e => e.Xp!.Xp * e.Count))
            .Select(g => g.Key).FirstOrDefault();

    /// <summary>Without item experience the minions' own skill counts, each by the slots it holds; slayer minions give combat exp.</summary>
    private static string? TopSkillByMinionType(IReadOnlyList<MinionClaim> claims)
        => claims.Select(c => (Skill: Tasks.MinionData.ForType(c.Minion.Type)?.Type, Weight: c.Fill.OccupiedSlots + 0.01))
            .Where(e => !string.IsNullOrEmpty(e.Skill))
            .GroupBy(e => e.Skill!.Equals("Slayer", StringComparison.OrdinalIgnoreCase) ? "COMBAT" : e.Skill!.ToUpperInvariant())
            .OrderByDescending(g => g.Sum(e => e.Weight))
            .Select(g => g.Key).FirstOrDefault();

    /// <summary>
    /// Pet exp the matching pet gets from collecting the claimed items (a pet of another skill gets
    /// <see cref="MinionMechanics.NonMatchingPetExpShare"/> of it), null when no item has known experience for the skill.
    /// </summary>
    public static double? ExpectedPetExperience(IReadOnlyList<MinionClaim> claims, IMinionExperience experience, string skill, bool derpyActive)
    {
        var total = claims.SelectMany(c => c.Minion.AllStorage)
            .Select(s => (Xp: experience.Of(s.Tag), s.Count))
            .Where(e => e.Xp != null && e.Xp.Skill.Equals(skill, StringComparison.OrdinalIgnoreCase))
            .Sum(e => e.Xp!.Xp * e.Count);
        if (total <= 0)
            return null;
        var derpy = derpyActive && MinionMechanics.DerpyBoostsMinionXp ? MinionMechanics.DerpyXpMult : 1;
        return total * MinionMechanics.PetExpPerSkillExp * derpy;
    }
}
