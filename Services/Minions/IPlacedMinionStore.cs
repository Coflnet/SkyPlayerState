using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Placed minions per profile, keyed by <see cref="PlacedMinionKeys"/>. Writes are ordered by
/// <see cref="PlacedMinion.SeenAt"/> (the Cassandra write timestamp), so an older view never replaces a newer row.
/// Rows live 180 days and are not removed when a minion is picked up or changed: consumers must act on recently
/// seen rows only.
/// </summary>
public interface IPlacedMinionStore
{
    Task<IReadOnlyList<PlacedMinion>> Get(Guid profileId);
    /// <summary>
    /// Stores the observation under <see cref="PlacedMinionKeys.For"/>. A positioned one also removes the unlocated
    /// rows of its generator, which described it before the position was known.
    /// </summary>
    Task Record(Guid profileId, PlacedMinion minion);
    /// <summary>The profile ids are the partition key, so a player is deleted by listing its profiles.</summary>
    Task DeleteProfiles(IEnumerable<Guid> profileIds);
}

/// <summary>Row keys of <see cref="IPlacedMinionStore"/>.</summary>
public static class PlacedMinionKeys
{
    public const string SignaturePrefix = "sig:";

    /// <summary>"x,y,z" when the position is known.</summary>
    public static string For(PlacedMinion minion)
    {
        if (minion.Position == null)
            return Signature(minion);
        var position = $"{minion.Position.X},{minion.Position.Y},{minion.Position.Z}";
        return MinionChest.IsChest(minion) ? ChestPrefix + position : position;
    }

    /// <summary>The key start of a Minion Chest row, "chest:x,y,z".</summary>
    public const string ChestPrefix = "chest:";

    /// <summary>
    /// Key of a minion without a known position: generator, sorted upgrades and shipping. Fuel is left out because
    /// timed fuel expires, which would otherwise start a new row for the same minion. Minions with the same look share
    /// one row, accepted until every upload carries the position. A changed upgrade or hopper still starts a new row;
    /// the old one lingers until its 180 day TTL (or until a positioned observation of the generator).
    /// </summary>
    public static string Signature(PlacedMinion minion)
        => $"{SignatureOf(minion.GeneratorTag)}{string.Join(",", minion.Upgrades.OrderBy(u => u, StringComparer.Ordinal))}|{minion.Shipping}";

    /// <summary>The start of every signature key of one generator, "sig:COAL_GENERATOR_5|".</summary>
    public static string SignatureOf(string generatorTag) => $"{SignaturePrefix}{generatorTag}|";

    /// <summary>The exclusive end of the key range holding <see cref="SignatureOf"/>: the trailing '|' (0x7C) becomes '}' (0x7D).</summary>
    public static string SignatureRangeEnd(string generatorTag) => SignatureOf(generatorTag)[..^1] + "}";

    public static bool IsSignature(string key) => key.StartsWith(SignaturePrefix, StringComparison.Ordinal);

    /// <summary>The position encoded in a key, null for signature keys.</summary>
    public static MinionPosition? PositionOf(string key)
    {
        var parts = (key.StartsWith(ChestPrefix, StringComparison.Ordinal) ? key[ChestPrefix.Length..] : key).Split(',');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var x) || !int.TryParse(parts[1], out var y) || !int.TryParse(parts[2], out var z))
            return null;
        return new MinionPosition(x, y, z);
    }
}
