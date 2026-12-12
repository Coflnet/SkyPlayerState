using System;
using System.Threading;
using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// One cached value that is never awaited for long: a stale value is served while a single background refresh runs,
/// and the very first load is waited for until <c>firstLoadCap</c> after it started (not per caller), after which callers get the default until it arrives.
/// A failed load is retried after <c>retryAfterFailure</c>; the last good value stays.
/// </summary>
public sealed class StaleWhileRevalidate<T>
{
    private readonly Func<Task<T>> load;
    private readonly TimeSpan ttl, firstLoadCap, retryAfterFailure;
    private readonly TimeProvider time;
    private readonly Action<Exception>? onError;
    private readonly object sync = new();
    private Task<T>? running;
    private DateTimeOffset nextLoad = DateTimeOffset.MinValue, loadStartedAt;

    public StaleWhileRevalidate(Func<Task<T>> load, TimeSpan ttl, TimeSpan firstLoadCap, TimeProvider time, TimeSpan? retryAfterFailure = null, Action<Exception>? onError = null)
    {
        this.onError = onError;
        this.load = load;
        this.ttl = ttl;
        this.firstLoadCap = firstLoadCap;
        this.time = time;
        this.retryAfterFailure = retryAfterFailure ?? TimeSpan.FromMinutes(1);
    }

    /// <summary>Whether a load succeeded yet.</summary>
    public bool HasValue { get; private set; }
    internal bool IsLoading { get { lock (sync) return running != null; } }
    private T? value;

    /// <summary>Makes the next read load again, keeping the old value meanwhile.</summary>
    public void Invalidate()
    {
        lock (sync)
            nextLoad = DateTimeOffset.MinValue;
    }

    /// <summary>The cached value, or the default when none could be loaded within the cap.</summary>
    public async Task<T?> Get()
    {
        var started = StartLoadIfDue();
        if (HasValue)
            return value;
        if (started == null)
            return default;
        var remaining = loadStartedAt + firstLoadCap - time.GetUtcNow();
        if (remaining > TimeSpan.Zero)
            await Task.WhenAny(started, Task.Delay(remaining, time));
        return HasValue ? value : default;
    }

    /// <summary>The running load (or a new one when due), null when nothing is due or running.</summary>
    private Task? StartLoadIfDue()
    {
        lock (sync)
        {
            if (running != null)
                return running;
            if (time.GetUtcNow() < nextLoad)
                return null;
            loadStartedAt = time.GetUtcNow();
            return running = Run();
        }
    }

    private async Task<T> Run()
    {
        await Task.Yield();
        try
        {
            var loaded = await load();
            lock (sync)
            {
                value = loaded;
                HasValue = true;
                nextLoad = time.GetUtcNow() + ttl;
            }
            return loaded;
        }
        catch (Exception e)
        {
            onError?.Invoke(e);
            lock (sync)
                nextLoad = time.GetUtcNow() + retryAfterFailure;
            return default!;
        }
        finally
        {
            lock (sync)
                running = null;
        }
    }
}
