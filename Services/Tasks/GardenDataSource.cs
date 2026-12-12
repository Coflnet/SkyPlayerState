using System;
using System.Net.Http;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Refit;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Where the Garden experience of a player comes from. Neither the member profile nor any listener carries it, so it
/// is read from SkyPlayerInfo (<c>GET api/profile/{userId}/{profileId}/data/garden</c>) through its generated client.
/// <see cref="ProfileSnapshotService"/> caches the result with the rest of the snapshot, so callers never wait per evaluation.
/// </summary>
public interface IGardenDataSource
{
    /// <summary>Garden experience of the player's current profile, null when unknown.</summary>
    Task<double?> GetExperience(string playerUuid, string profileId, CancellationToken cancellationToken = default);
}

/// <summary>The Garden slice of SkyProfiles' profile API, implemented by the Refit source generator.</summary>
public interface IGardenProfileApi
{
    [Get("/api/profile/{playerUuid}/{profileId}/data/garden")]
    Task<GardenProfileData> GetGarden(string playerUuid, string profileId, CancellationToken cancellationToken);
}

public sealed record GardenProfileData(double? Experience);

[JsonSerializable(typeof(GardenProfileData))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal partial class GardenJsonContext : JsonSerializerContext;

public sealed class ProfileGardenDataSource(IGardenProfileApi api) : IGardenDataSource
{
    internal static IGardenProfileApi CreateClient(HttpClient client) =>
        RestService.ForGenerated<IGardenProfileApi>(client, RefitSettings.ForJsonContext(GardenJsonContext.Default));

    public async Task<double?> GetExperience(string playerUuid, string profileId, CancellationToken cancellationToken = default)
    {
        var data = await api.GetGarden(playerUuid, profileId, cancellationToken);
        return data?.Experience is double xp && double.IsFinite(xp) && xp >= 0 ? xp : null;
    }
}
