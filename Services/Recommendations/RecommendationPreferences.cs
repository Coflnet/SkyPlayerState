using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Snooze or disable of a whole kind (<see cref="ItemId"/> "") or of one recommendation.</summary>
public class RecommendationPreference
{
    public string Kind { get; set; }
    /// <summary>"" for the whole kind, otherwise a <see cref="Recommendation.Id"/>.</summary>
    public string ItemId { get; set; } = "";
    public bool Disabled { get; set; }
    public DateTime? SnoozedUntil { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Hides something at <paramref name="now"/>: disabled, or snoozed until later.</summary>
    public bool IsActive(DateTime now) => Disabled || SnoozedUntil > now;

    public string Reason => Disabled ? SuppressionReasons.Disabled : SuppressionReasons.Snoozed;
}

/// <summary>All preferences of one player (keyed by uuid, not per profile).</summary>
public class RecommendationPreferences
{
    public List<RecommendationPreference> Entries { get; set; } = [];

    /// <summary>The active whole-kind entry hiding <paramref name="kind"/>, or null.</summary>
    public RecommendationPreference KindSuppression(string kind, DateTime now) => ActiveOrNull(Find(kind, ""), now);

    /// <summary>The active entry hiding one recommendation (by its own id), or null.</summary>
    public RecommendationPreference ItemSuppression(string kind, string itemId, DateTime now)
        => string.IsNullOrEmpty(itemId) ? null : ActiveOrNull(Find(kind, itemId), now);

    private static RecommendationPreference ActiveOrNull(RecommendationPreference entry, DateTime now)
        => entry?.IsActive(now) == true ? entry : null;

    /// <summary>
    /// True when the kind is hidden: an active whole-kind entry, or no entry at all for a kind that is off by
    /// default. A whole-kind entry that is neither disabled nor snoozed turns a default-off kind on.
    /// </summary>
    public bool IsKindHidden(RecommendationKindInfo kind, DateTime now)
    {
        var entry = Find(kind.Kind, "");
        if (entry == null)
            return !kind.DefaultEnabled;
        return entry.IsActive(now);
    }

    /// <summary>Changes whenever an entry changes; part of the plan cache key, so another pod's write invalidates it.</summary>
    public string Fingerprint(DateTime now)
        => string.Join("|", Entries
            .OrderBy(e => e.Kind, StringComparer.Ordinal).ThenBy(e => e.ItemId, StringComparer.Ordinal)
            .Select(e => $"{e.Kind}/{e.ItemId}/{e.Disabled}/{e.IsActive(now)}/{e.SnoozedUntil?.Ticks}/{e.UpdatedAt.Ticks}"));

    private RecommendationPreference Find(string kind, string itemId)
        => Entries.FirstOrDefault(e => e.Kind == kind && (e.ItemId ?? "") == itemId);
}

/// <summary>Persists <see cref="RecommendationPreferences"/> (Cassandra table recommendation_prefs).</summary>
public interface IRecommendationPreferenceStore
{
    Task<RecommendationPreferences> Get(Guid playerUuid);
    /// <summary>Creates or replaces the entry; <paramref name="itemId"/> "" targets the whole kind.</summary>
    Task Set(Guid playerUuid, string kind, string itemId, bool disabled, DateTime? snoozedUntil);
    /// <summary>
    /// Removes one entry; <paramref name="itemId"/> "" removes only the whole-kind entry, null removes the
    /// whole-kind entry and every item entry of the kind.
    /// </summary>
    Task Clear(Guid playerUuid, string kind, string itemId);
    Task DeletePlayer(Guid playerUuid);
}
