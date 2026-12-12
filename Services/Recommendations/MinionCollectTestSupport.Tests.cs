using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Api.Client.Model;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>A Derpy schedule with a fixed answer.</summary>
internal sealed class StubDerpy(DerpyOutlook? outlook = null) : IDerpySchedule
{
    public DerpyOutlook Outlook { get; set; } = outlook ?? DerpyOutlook.Unknown;
    public Task<DerpyOutlook> GetOutlook() => Task.FromResult(Outlook);
}

/// <summary>A row store that counts reads and can fail or hang.</summary>
internal sealed class CountingMinionStore : IPlacedMinionStore
{
    public Dictionary<Guid, List<PlacedMinion>> Rows { get; } = new();
    public int Reads;
    public Exception? Failure { get; set; }
    public TaskCompletionSource? Gate { get; set; }

    public async Task<IReadOnlyList<PlacedMinion>> Get(Guid profileId)
    {
        Interlocked.Increment(ref Reads);
        if (Gate != null)
            await Gate.Task;
        if (Failure != null)
            throw Failure;
        return Rows.GetValueOrDefault(profileId) ?? [];
    }

    public Task Record(Guid profileId, PlacedMinion minion) => Task.CompletedTask;
    public Task DeleteProfiles(IEnumerable<Guid> profileIds) => Task.CompletedTask;
}

/// <summary>Item experience by tag.</summary>
internal sealed class FakeMinionExperience : IMinionExperience
{
    public Dictionary<string, ItemExperience> Items { get; } = new();
    public bool IsLoaded => Items.Count > 0;
    public ItemExperience? Of(string tag) => Items.GetValueOrDefault(tag);
}

/// <summary>Pet leveling flips by exp type.</summary>
internal sealed class FakePetSource : IPetLevelingSource
{
    public Dictionary<string, PetLevelingFlip> Flips { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Task<PetLevelingFlip?> ForExpType(string expType) => Task.FromResult(Flips.GetValueOrDefault(expType));
}
