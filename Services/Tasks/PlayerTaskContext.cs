using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The loaded player state plus a lazy, memoised <see cref="TaskParams"/> (see
/// <see cref="TaskExecutionService.BuildContext"/>). Building the parameters reads history, estimates, owned
/// items and the profile (seconds), so it only happens when a caller asks for them.
/// </summary>
public sealed class PlayerTaskContext
{
    private readonly Lazy<Task<TaskParams>> parameters;

    public PlayerTaskContext(string playerId, StateObject state, Func<Task<TaskParams>> buildParameters)
    {
        PlayerId = playerId;
        State = state;
        parameters = new Lazy<Task<TaskParams>>(buildParameters, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The id the state was requested under (normally the Minecraft name).</summary>
    public string PlayerId { get; }

    /// <summary>The player state, null when it could not be read.</summary>
    public StateObject State { get; }

    /// <summary>The Minecraft uuid from the state, <see cref="Guid.Empty"/> when unknown.</summary>
    public Guid PlayerUuid => State?.McInfo?.Uuid ?? Guid.Empty;

    /// <summary>
    /// Coins in the purse, null when unknown. Unlike <see cref="TaskParams.MaxAvailableCoins"/>, which assumes
    /// 1,000,000,000 when the purse was never seen, this does not invent a value.
    /// </summary>
    public long? Purse => PurseOf(State);

    /// <summary>True once <see cref="Parameters"/> was called (the build may still be running).</summary>
    public bool ParametersRequested => parameters.IsValueCreated;

    /// <summary>The task parameters, built on the first call and shared by every later one.</summary>
    public Task<TaskParams> Parameters() => parameters.Value;

    /// <summary>
    /// The most recent purse reading on the current profile. A timestamp distinguishes an observed zero
    /// from a missing reading in older state.
    /// </summary>
    public static long? PurseOf(StateObject state)
    {
        var purse = state?.ExtractedInfo?.Purse ?? -1;
        var seenAt = state?.DataReceivedAt?.GetValueOrDefault(ReceivedAtGuard.Purse) ?? default;
        var switchedAt = ReceivedAtGuard.LastProfileSwitch(state);
        return seenAt >= switchedAt && (purse > 0 || purse == 0 && seenAt != default) ? purse : null;
    }
}
