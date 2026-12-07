using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.Api.Client.Model;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>The best pet to level per skill exp type, from the flip service.</summary>
public interface IPetLevelingSource
{
    /// <summary>The flip of an exp type ("MINING"), null when unknown or the service is not answering.</summary>
    Task<PetLevelingFlip?> ForExpType(string expType);
}

/// <summary>
/// <c>ApiFlipPetLevelingGetAsync</c> of the generated client, cached 10 minutes stale-while-revalidate with a 2 s cap on the
/// first load, so a slow flip service only costs the pet name.
/// </summary>
public sealed class PetLevelingSource : IPetLevelingSource
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan FirstLoadCap = TimeSpan.FromSeconds(2);
    private readonly StaleWhileRevalidate<List<PetLevelingFlip>> flips;

    public PetLevelingSource(IFlipApi api, TimeProvider time, ILogger<PetLevelingSource> logger)
    {
        flips = new(() => api.ApiFlipPetLevelingGetAsync(), Ttl, FirstLoadCap, time,
            onError: e => logger.LogWarning(e, "could not load the pet leveling flips"));
    }

    public async Task<PetLevelingFlip?> ForExpType(string expType)
    {
        var all = await flips.Get();
        return all?.FirstOrDefault(f => string.Equals(f.ExpType, expType, StringComparison.OrdinalIgnoreCase));
    }
}
