using System;
using System.Threading;
using System.Threading.Tasks;
using Cassandra;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Infrastructure;

/// <summary>
/// Checks the database over a new connection with the settings of the main session, which may itself be broken.
/// The driver can't cancel a connection attempt, so one can outlive its caller's timeout. It is never replaced
/// before it ended and disposed its cluster, which limits this to one open attempt.
/// </summary>
public class FreshDatabaseCheck(Func<ICluster> createCluster, ILogger logger, TimeSpan? timeout = null, TimeSpan? stuckAfter = null)
{
    private readonly TimeSpan timeout = timeout ?? TimeSpan.FromSeconds(10);
    private readonly TimeSpan stuckAfter = stuckAfter ?? TimeSpan.FromMinutes(3);
    private Task running = Task.CompletedTask;
    private DateTime startedAt;

    /// <summary>
    /// Also returns true for an attempt stuck longer than the limit: it can't answer anymore and only the
    /// restart frees it. Not thread safe, only the single stalled consumer uses it.
    /// </summary>
    public async Task<bool> AllowsRestart(CancellationToken cancellationToken)
    {
        if (running.IsCompleted)
        {
            startedAt = DateTime.UtcNow;
            running = Task.Run(ConnectAndQuery, CancellationToken.None);
        }
        else if (DateTime.UtcNow - startedAt >= stuckAfter)
        {
            logger.LogError("Fresh database connection is stuck, allowing the restart that frees it");
            return true;
        }
        try
        {
            await running.WaitAsync(timeout, cancellationToken);
            return true;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Fresh database connection failed with {ErrorType}", e.GetType().Name);
            return false;
        }
    }

    private async Task ConnectAndQuery()
    {
        using var cluster = createCluster();
        using var session = await cluster.ConnectAsync(null);
        await DatabaseReadiness.QueryAsync(session);
    }
}
