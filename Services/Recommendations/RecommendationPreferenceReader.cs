using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Preferences as read for one evaluation; <see cref="Degraded"/> when the store could not be read.</summary>
public record PreferenceRead(RecommendationPreferences Preferences, bool Degraded);

/// <summary>
/// Reads preferences and fails open: during a store outage it serves the last copy it read for the player (up to
/// <see cref="LastKnownLifetime"/>), so a disabled kind does not reappear, and otherwise none. Either way the read
/// is flagged degraded, so the plan built from it is not cached.
/// </summary>
public class RecommendationPreferenceReader
{
    public static readonly TimeSpan LastKnownLifetime = TimeSpan.FromMinutes(10);
    private const int SweepThreshold = 10_000;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(2);
    private readonly IRecommendationPreferenceStore store;
    private readonly TimeProvider time;
    private readonly ILogger<RecommendationPreferenceReader> logger;
    private readonly ConcurrentDictionary<Guid, (RecommendationPreferences Preferences, DateTime ReadAt)> lastKnown = new();

    public RecommendationPreferenceReader(IRecommendationPreferenceStore store, TimeProvider time, ILogger<RecommendationPreferenceReader> logger)
    {
        this.store = store;
        this.time = time;
        this.logger = logger;
    }

    public async Task<PreferenceRead> Read(Guid uuid, CancellationToken ct)
    {
        if (uuid == Guid.Empty)
            return new PreferenceRead(new RecommendationPreferences(), false);
        try
        {
            var prefs = await store.Get(uuid).WaitAsync(ReadTimeout, ct);
            Remember(uuid, prefs);
            return new PreferenceRead(prefs, false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "recommendation preferences unavailable for {uuid}, using the last known copy", uuid);
            return new PreferenceRead(LastKnown(uuid) ?? new RecommendationPreferences(), true);
        }
    }

    /// <summary>Drops the last-known copy: after a write it is outdated, after a data deletion it must go.</summary>
    public void Forget(Guid uuid) => lastKnown.TryRemove(uuid, out _);

    private RecommendationPreferences LastKnown(Guid uuid)
    {
        if (!lastKnown.TryGetValue(uuid, out var entry) || Now - entry.ReadAt > LastKnownLifetime)
            return null;
        return entry.Preferences;
    }

    private void Remember(Guid uuid, RecommendationPreferences prefs)
    {
        lastKnown[uuid] = (prefs, Now);
        if (lastKnown.Count < SweepThreshold)
            return;
        foreach (var (key, entry) in lastKnown)
            if (Now - entry.ReadAt > LastKnownLifetime)
                lastKnown.TryRemove(key, out _);
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;
}
