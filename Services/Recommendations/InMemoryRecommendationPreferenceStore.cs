using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>In-memory <see cref="IRecommendationPreferenceStore"/> for tests and local runs without Cassandra.</summary>
public class InMemoryRecommendationPreferenceStore : IRecommendationPreferenceStore
{
    private readonly ConcurrentDictionary<Guid, List<RecommendationPreference>> entries = new();
    private readonly TimeProvider time;

    public InMemoryRecommendationPreferenceStore(TimeProvider time = null)
    {
        this.time = time ?? TimeProvider.System;
    }

    public Task<RecommendationPreferences> Get(Guid playerUuid)
    {
        var list = entries.GetValueOrDefault(playerUuid);
        lock (entries)
            return Task.FromResult(new RecommendationPreferences { Entries = list?.Select(Copy).ToList() ?? [] });
    }

    public Task Set(Guid playerUuid, string kind, string itemId, bool disabled, DateTime? snoozedUntil)
    {
        var list = entries.GetOrAdd(playerUuid, _ => []);
        lock (entries)
        {
            list.RemoveAll(e => Matches(e, kind, itemId ?? ""));
            list.Add(new RecommendationPreference
            {
                Kind = kind, ItemId = itemId ?? "", Disabled = disabled, SnoozedUntil = snoozedUntil,
                UpdatedAt = time.GetUtcNow().UtcDateTime
            });
        }
        return Task.CompletedTask;
    }

    public Task Clear(Guid playerUuid, string kind, string itemId)
    {
        if (!entries.TryGetValue(playerUuid, out var list))
            return Task.CompletedTask;
        lock (entries)
            list.RemoveAll(e => itemId == null ? e.Kind == kind : Matches(e, kind, itemId));
        return Task.CompletedTask;
    }

    public Task DeletePlayer(Guid playerUuid)
    {
        entries.TryRemove(playerUuid, out _);
        return Task.CompletedTask;
    }

    private static bool Matches(RecommendationPreference e, string kind, string itemId) => e.Kind == kind && e.ItemId == itemId;

    private static RecommendationPreference Copy(RecommendationPreference e) => new()
    {
        Kind = e.Kind, ItemId = e.ItemId, Disabled = e.Disabled, SnoozedUntil = e.SnoozedUntil, UpdatedAt = e.UpdatedAt
    };
}
