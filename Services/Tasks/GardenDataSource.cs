using System.Threading;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Where the Garden experience of a player comes from. Neither the member profile nor any listener carries it, so it
/// is read from SkyPlayerInfo (<c>GET api/profile/{userId}/{profileId}/data/garden</c>) through its generated client.
/// <see cref="ProfileSnapshotService"/> caches the result with the rest of the snapshot, so callers never wait per evaluation.
/// </summary>
public interface IGardenDataSource
{
    /// <summary>Garden experience of the player's current profile, null when unknown.</summary>
    Task<double?> GetExperience(string playerUuid, CancellationToken cancellationToken = default);
}

/// <summary>
/// Registered until <c>Coflnet.Sky.PlayerInfo.Client</c> is published and the adapter exists: Garden level stays unknown,
/// which never blocks a task.
/// </summary>
public class NoGardenDataSource : IGardenDataSource
{
    public Task<double?> GetExperience(string playerUuid, CancellationToken cancellationToken = default) => Task.FromResult<double?>(null);
}
