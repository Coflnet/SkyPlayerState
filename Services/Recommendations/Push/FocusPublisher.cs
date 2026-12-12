using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Coflnet.Sky.PlayerState.Recommendations.Push;

/// <summary>Sends "focus changed" to the per-user mod channel.</summary>
public interface IFocusPublisher
{
    /// <summary>False when the events Redis is not configured: then nothing is pushed.</summary>
    bool Enabled { get; }
    /// <summary>
    /// Returns how many subscribers (mod service pods holding a session of the user) received it, or null when it was
    /// not sent (events Redis unreachable, slow, or skipped after a recent failure).
    /// </summary>
    Task<long?> PublishFocusChanged(string userId, Guid minecraftUuid, long revision);
}

/// <summary>Used when <c>EVENTS_REDIS_HOST</c> is not set.</summary>
public sealed class DisabledFocusPublisher : IFocusPublisher
{
    public bool Enabled => false;
    public Task<long?> PublishFocusChanged(string userId, Guid minecraftUuid, long revision) => Task.FromResult<long?>(0L);
}

/// <summary>
/// Publishes on the events Redis (<c>EVENTS_REDIS_HOST</c>, the one SkyApi and SkyModCommands use for the mod channel),
/// not on the state Redis (<c>REDIS_HOST</c>). Connects asynchronously on the first publish and never blocks startup or a
/// thread on it. Every publish, the connect included, is bounded by <see cref="PublishTimeout"/>; a failed connect is
/// retried later instead of being remembered. After a failure a circuit breaker skips publishes for
/// <see cref="FirstPause"/>, doubling up to <see cref="MaxPause"/>, and logs once per pause, not per failure.
/// </summary>
public sealed class RedisFocusPublisher : IFocusPublisher
{
    public const string HostKey = "EVENTS_REDIS_HOST";
    public static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxPause = TimeSpan.FromMinutes(5);

    private readonly Func<Task<IConnectionMultiplexer>> connect;
    private readonly TimeProvider time;
    private readonly ILogger logger;
    private readonly object sync = new();
    private Task<IConnectionMultiplexer> connection;
    private DateTime pausedUntil;
    private TimeSpan pause;

    public RedisFocusPublisher(string host, TimeProvider time, ILogger<RedisFocusPublisher> logger)
        : this(() => Connect(host), time, logger)
    {
    }

    internal RedisFocusPublisher(Func<Task<IConnectionMultiplexer>> connect, TimeProvider time, ILogger logger)
    {
        this.connect = connect;
        this.time = time;
        this.logger = logger ?? NullLogger.Instance;
    }

    public bool Enabled => true;

    /// <summary>Budget of one publish including a (re)connect.</summary>
    public TimeSpan PublishTimeout { get; set; } = TimeSpan.FromSeconds(1);

    public async Task<long?> PublishFocusChanged(string userId, Guid minecraftUuid, long revision)
    {
        if (IsPaused())
            return null;
        try
        {
            var receivers = await Publish(userId, minecraftUuid, revision).WaitAsync(PublishTimeout);
            Succeeded();
            return receivers;
        }
        catch (Exception e)
        {
            Failed(e);
            return null;
        }
    }

    private async Task<long> Publish(string userId, Guid minecraftUuid, long revision)
    {
        var redis = await Connection();
        var channel = RedisChannel.Literal(ModUserChannelContract.Channel(userId));
        return await redis.GetSubscriber().PublishAsync(channel, ModUserChannelContract.FocusChanged(revision, minecraftUuid));
    }

    /// <summary>One connect shared by concurrent publishes; a failed one is dropped so a later publish tries again.</summary>
    private Task<IConnectionMultiplexer> Connection()
    {
        lock (sync)
        {
            if (connection == null || connection.IsFaulted || connection.IsCanceled)
                connection = Task.Run(connect);
            return connection;
        }
    }

    private bool IsPaused()
    {
        lock (sync)
            return pausedUntil > Now;
    }

    private void Succeeded()
    {
        lock (sync)
            pause = TimeSpan.Zero;
    }

    private void Failed(Exception e)
    {
        TimeSpan wait;
        lock (sync)
        {
            if (pausedUntil > Now)
                return; // a concurrent publish already opened this pause
            pause = pause == TimeSpan.Zero ? FirstPause : TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, MaxPause.Ticks));
            pausedUntil = Now + pause;
            wait = pause;
        }
        logger.LogWarning(e, "focus push to the events Redis failed, pausing pushes for {Pause}", wait);
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>The configured publisher: Redis when <see cref="HostKey"/> is set, otherwise the disabled one.</summary>
    public static IFocusPublisher FromConfiguration(IConfiguration config, TimeProvider time, ILogger<RedisFocusPublisher> logger)
    {
        var host = config[HostKey];
        return string.IsNullOrWhiteSpace(host) ? new DisabledFocusPublisher() : new RedisFocusPublisher(host, time, logger);
    }

    /// <summary>Same options as the events Redis connections in SkyApi and SkyModCommands.</summary>
    private static async Task<IConnectionMultiplexer> Connect(string host)
    {
        var options = ConfigurationOptions.Parse(host);
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = 1000;
        options.AsyncTimeout = 1000;
        options.ConnectRetry = 0;
        return await ConnectionMultiplexer.ConnectAsync(options);
    }
}
