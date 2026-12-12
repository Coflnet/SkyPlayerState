using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RestSharp;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Loads a player's <see cref="PlayerProfileSnapshot"/> from the profile service
/// (<c>{PROFILE_BASE_URL}/api/profile/{uuid}/{profileId}/data/full</c>, the raw member JSON) and keeps it in memory
/// for a short time. The profile service itself serves data cached for up to 3 hours, so a few minutes here only
/// saves repeated downloads of the large JSON when a player opens the task list several times.
/// <para>
/// The in-flight request is cached, not just the result: a caller that gives up waiting (see the optional-read
/// timeout in <see cref="TaskExecutionService"/>) leaves the download running, and the next request finds it done.
/// A failed or unreadable response is remembered briefly so a down profile service is not hammered per request.
/// Failures never throw, they yield a null snapshot.
/// </para>
/// </summary>
public class ProfileSnapshotService
{
    private static readonly TimeSpan SuccessTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailureTtl = TimeSpan.FromSeconds(30);
    private const int MaxEntries = 2000;

    private readonly RestClient profileClient;
    private readonly ILogger<ProfileSnapshotService> logger;
    private readonly Dictionary<(string Player, string Profile), (Lazy<Task<PlayerProfileSnapshot>> Read, DateTime At)> cache = new();
    private readonly Func<string, string, Task<PlayerProfileSnapshot>> loader;
    private readonly IGardenDataSource gardenSource;
    private readonly Func<string, string, Task<string>> fetchMemberJson;
    private readonly TimeSpan gardenTimeout = GardenTimeout;

    public ProfileSnapshotService(IConfiguration config, ILogger<ProfileSnapshotService> logger, IGardenDataSource gardenSource = null)
    {
        profileClient = new RestClient(config["PROFILE_BASE_URL"] ?? "http://localhost:5014");
        this.logger = logger;
        this.gardenSource = gardenSource;
        fetchMemberJson = FetchMemberJson;
        loader = Load;
    }

    /// <summary>For tests of the snapshot assembly: the member JSON download is replaced by <paramref name="fetchMemberJson"/>.</summary>
    internal ProfileSnapshotService(Func<string, string, Task<string>> fetchMemberJson, IGardenDataSource gardenSource, TimeSpan? gardenTimeout = null)
    {
        this.gardenTimeout = gardenTimeout ?? GardenTimeout;
        this.fetchMemberJson = fetchMemberJson;
        this.gardenSource = gardenSource;
        logger = Microsoft.Extensions.Logging.Abstractions.NullLogger<ProfileSnapshotService>.Instance;
        loader = Load;
    }

    /// <summary>For tests of the cache: the download is replaced by <paramref name="loader"/>.</summary>
    internal ProfileSnapshotService(Func<string, Task<PlayerProfileSnapshot>> loader)
    {
        this.loader = (uuid, _) => loader(uuid);
    }

    /// <summary>For tests that replace <see cref="Get"/>.</summary>
    protected ProfileSnapshotService()
    {
        loader = Load;
    }

    /// <summary>The snapshot for a player uuid (any format <see cref="Guid.TryParse(string, out Guid)"/> accepts), null when unavailable.</summary>
    public virtual Task<PlayerProfileSnapshot> Get(string uuid, Guid profileId = default)
    {
        if (!Guid.TryParse(uuid, out var parsed))
            return Task.FromResult<PlayerProfileSnapshot>(null);
        var key = (Player: parsed.ToString("N"), Profile: profileId == Guid.Empty ? "current" : profileId.ToString("N"));
        var now = DateTime.UtcNow;
        Lazy<Task<PlayerProfileSnapshot>> read;
        lock (cache)
        {
            if (!cache.TryGetValue(key, out var entry) || IsExpired(entry, now))
            {
                if (cache.Count >= MaxEntries)
                    cache.Clear();
                entry = (new Lazy<Task<PlayerProfileSnapshot>>(() => loader(key.Player, key.Profile)), now);
                cache[key] = entry;
            }
            read = entry.Read;
        }
        // Start the shared HTTP reads outside the lock so other profiles can start immediately.
        return read.Value;
    }

    private static bool IsExpired((Lazy<Task<PlayerProfileSnapshot>> Read, DateTime At) entry, DateTime now)
    {
        if (!entry.Read.IsValueCreated || !entry.Read.Value.IsCompleted)
            return false;
        var task = entry.Read.Value;
        var ttl = task.IsCompletedSuccessfully && task.Result != null ? SuccessTtl : FailureTtl;
        return now - entry.At > ttl;
    }

    private async Task<string> FetchMemberJson(string uuid, string profileId)
    {
        var request = new RestRequest($"api/profile/{uuid}/{profileId}/data/full", Method.Get) { Timeout = TimeSpan.FromSeconds(15) };
        var response = await profileClient.ExecuteAsync(request);
        if (response.IsSuccessful)
            return response.Content;
        logger.LogWarning("profile for {uuid} unavailable for task requirements: {status}", uuid, response.StatusCode);
        return null;
    }

    private async Task<PlayerProfileSnapshot> Load(string uuid, string profileId)
    {
        try
        {
            // the Garden read runs next to the member download; it never throws, so an unused task is harmless
            var gardenTask = LoadGardenExperience(uuid, profileId);
            var json = await fetchMemberJson(uuid, profileId);
            var snapshot = PlayerProfileSnapshot.FromMemberJson(json);
            if (snapshot == null)
            {
                if (json != null)
                    logger.LogWarning("profile for {uuid} was not a member object, ignoring it for task requirements", uuid);
                return null;
            }
            snapshot.GardenExperience = await gardenTask;
            return snapshot;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "failed to load profile for {uuid} for task requirements", uuid);
            return null;
        }
    }

    /// <summary>
    /// Longest wait for the Garden source, applied here so every adapter inherits it. Below the caller's optional read timeout
    /// (<see cref="TaskExecutionService.OptionalReadTimeout"/>), so a slow Garden source costs the level, not the whole snapshot.
    /// </summary>
    internal static readonly TimeSpan GardenTimeout = TimeSpan.FromSeconds(1.5);

    /// <summary>A failing or slow Garden source leaves the Garden level unknown instead of dropping the whole snapshot.</summary>
    private async Task<double?> LoadGardenExperience(string uuid, string profileId)
    {
        try
        {
            // not linked to a request token: the load is shared and cached for every caller
            using var timeout = new CancellationTokenSource(gardenTimeout);
            if (gardenSource == null)
                return null;
            return await gardenSource.GetExperience(uuid, profileId, timeout.Token).WaitAsync(gardenTimeout);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "failed to load garden experience for {uuid}", uuid);
            return null;
        }
    }
}
