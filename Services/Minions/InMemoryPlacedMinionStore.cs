using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// For tests and local runs without Cassandra. Mirrors the write timestamps: the newer <see cref="PlacedMinion.SeenAt"/>
/// wins, and a deleted signature range shadows older writes like a tombstone.
/// </summary>
public class InMemoryPlacedMinionStore : IPlacedMinionStore
{
    private readonly object sync = new();
    private readonly Dictionary<(Guid, string), PlacedMinion> rows = new();
    private readonly Dictionary<(Guid, string), DateTime> signatureTombstones = new();

    public Task<IReadOnlyList<PlacedMinion>> Get(Guid profileId)
    {
        lock (sync)
            return Task.FromResult<IReadOnlyList<PlacedMinion>>(rows.Where(r => r.Key.Item1 == profileId).Select(r => r.Value).ToList());
    }

    /// <summary>The keys of a profile, for tests.</summary>
    public IReadOnlyList<string> Keys(Guid profileId)
    {
        lock (sync)
            return rows.Keys.Where(k => k.Item1 == profileId).Select(k => k.Item2).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    public Task Record(Guid profileId, PlacedMinion minion)
    {
        lock (sync)
        {
            Upsert(profileId, PlacedMinionKeys.For(minion), minion);
            if (minion.Position != null)
                DeleteSignatures(profileId, minion);
        }
        return Task.CompletedTask;
    }

    private void Upsert(Guid profileId, string key, PlacedMinion minion)
    {
        if (PlacedMinionKeys.IsSignature(key) && IsShadowed(profileId, minion))
            return;
        if (rows.TryGetValue((profileId, key), out var existing) && existing.SeenAt > minion.SeenAt)
            return;
        rows[(profileId, key)] = minion;
    }

    private bool IsShadowed(Guid profileId, PlacedMinion minion)
        => signatureTombstones.TryGetValue((profileId, minion.GeneratorTag), out var deletedAt) && deletedAt >= minion.SeenAt;

    private void DeleteSignatures(Guid profileId, PlacedMinion minion)
    {
        var tombstone = (profileId, minion.GeneratorTag);
        if (!signatureTombstones.TryGetValue(tombstone, out var known) || known < minion.SeenAt)
            signatureTombstones[tombstone] = minion.SeenAt;
        var doomed = rows.Where(r => r.Key.Item1 == profileId && PlacedMinionKeys.IsSignature(r.Key.Item2)
            && r.Key.Item2.StartsWith(PlacedMinionKeys.SignatureOf(minion.GeneratorTag), StringComparison.Ordinal)
            && r.Value.SeenAt <= minion.SeenAt).Select(r => r.Key).ToList();
        foreach (var key in doomed)
            rows.Remove(key);
    }

    public Task DeleteProfiles(IEnumerable<Guid> profileIds)
    {
        var profiles = profileIds.ToHashSet();
        lock (sync)
        {
            foreach (var key in rows.Keys.Where(k => profiles.Contains(k.Item1)).ToList())
                rows.Remove(key);
            foreach (var key in signatureTombstones.Keys.Where(k => profiles.Contains(k.Item1)).ToList())
                signatureTombstones.Remove(key);
        }
        return Task.CompletedTask;
    }
}
