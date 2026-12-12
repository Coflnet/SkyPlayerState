using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Something with a one-time setup that is worth running before the first request.</summary>
public interface IWarmable
{
    /// <summary>Never throws: a failed warmup is retried by the first use.</summary>
    Task Warm();
}

/// <summary>
/// Runs the preference store's schema setup and statement preparation at app start, so the first advisor request
/// does not pay for it. Bounded and failure tolerant: a slow or failing store never keeps the app from starting.
/// </summary>
public class PreferenceStoreWarmup(IWarmable store, ILogger<PreferenceStoreWarmup> logger) : IHostedService
{
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await store.Warm().WaitAsync(MaxWait, cancellationToken);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Preference store warmup did not finish, the first request completes the setup");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
