using System;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Single-flight background refresh that runs at most once per <see cref="Interval"/>: callers on the hot path ask
/// <see cref="RunIfDue"/> and never wait for the work. The refresh must catch its own errors; a failed one is retried
/// after the next interval, not on the next call.
/// </summary>
public sealed class PeriodicRefresh(TimeSpan interval)
{
    private readonly object sync = new();
    private Task running = Task.CompletedTask;
    private DateTime lastStart = DateTime.MinValue;

    public TimeSpan Interval { get; } = interval;

    /// <summary>Starts <paramref name="refresh"/> when due and returns the running (or last) refresh, for tests to await.</summary>
    public Task RunIfDue(DateTime now, Func<Task> refresh)
    {
        lock (sync)
        {
            if (!running.IsCompleted || now - lastStart < Interval)
                return running;
            lastStart = now;
            running = Task.Run(refresh);
            return running;
        }
    }
}
