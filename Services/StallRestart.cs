using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Decides when a process whose consumer stalled may restart. Restarting can't fix a database that no replica
/// reaches, and replicas that stalled together should not all stop at the same moment.
/// </summary>
internal static class StallRestart
{
    private static readonly Prometheus.Gauge waitingForDatabase = Prometheus.Metrics.CreateGauge(
        "sky_playerstate_stall_waiting_for_database",
        "1 while a stalled consumer delays its restart because a fresh database connection fails.");
    /// <summary>Covers the shutdown (below the 30s grace period), a normal start and the different check times.</summary>
    private static readonly TimeSpan staggerPerOrdinal = TimeSpan.FromSeconds(90);
    private const int maxStaggerSteps = 10;
    private static readonly TimeSpan firstCheckDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan maxCheckDelay = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Delay derived from the StatefulSet ordinal at the end of the pod name, zero when there is none.
    /// </summary>
    public static TimeSpan Stagger(string podName)
    {
        var separator = podName.LastIndexOf('-');
        if (separator < 0 || !int.TryParse(podName.AsSpan(separator + 1), out var ordinal) || ordinal < 0)
            return TimeSpan.Zero;
        return staggerPerOrdinal * Math.Min(ordinal, maxStaggerSteps);
    }

    /// <summary>
    /// Returns once the database was reachable both before and after the stagger delay.
    /// </summary>
    public static async Task WaitUntilAllowed(Func<CancellationToken, Task<bool>> isReachable, TimeSpan stagger,
        Func<TimeSpan, CancellationToken, Task> delay, ILogger logger, CancellationToken stoppingToken)
    {
        var reachable = await isReachable(stoppingToken);
        do
        {
            if (!reachable)
                await WaitForDatabase(isReachable, delay, logger, stoppingToken);
            logger.LogWarning("Restart allowed, restarting the stalled consumer in {Delay}", stagger);
            await delay(stagger, stoppingToken);
            reachable = await isReachable(stoppingToken);
        } while (!reachable);
    }

    private static async Task WaitForDatabase(Func<CancellationToken, Task<bool>> isReachable,
        Func<TimeSpan, CancellationToken, Task> delay, ILogger logger, CancellationToken stoppingToken)
    {
        using var waiting = Prometheus.GaugeExtensions.TrackInProgress(waitingForDatabase);
        var wait = firstCheckDelay;
        do
        {
            logger.LogWarning("Consumer stalled and the database is unreachable, not restarting; next check in {Delay}", wait);
            await delay(wait, stoppingToken);
            wait = wait * 2 < maxCheckDelay ? wait * 2 : maxCheckDelay;
        } while (!await isReachable(stoppingToken));
    }
}
