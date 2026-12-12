using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Core;
using Coflnet.Sky.Core.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>Skill experience of one collected item.</summary>
public record ItemExperience(string Skill, double Xp);

/// <summary>What collecting a minion's items is worth in skill experience, from the loaded item data only (never loads).</summary>
public interface IMinionExperience
{
    bool IsLoaded { get; }
    /// <summary>The skill and experience of one item taken out of a minion, null when unknown or not loaded yet.</summary>
    ItemExperience? Of(string tag);
}

/// <summary>
/// The "MINION_STORAGE" experience of <c>Item.Experience</c> of the Hypixel item data. Loading is slow and retried by
/// <see cref="MinionExperienceWarmup"/>; until it succeeded <see cref="Of"/> knows nothing and the advice goes without figures.
/// </summary>
public sealed class MinionExperience(Func<IHypixelItemStore> items, ILogger<MinionExperience> logger) : IMinionExperience
{
    private const string MinionAction = "MINION_STORAGE";
    private volatile Dictionary<string, ItemExperience>? loaded;
    private volatile HashSet<string> generators = [];

    internal bool IsGenerator(string tag) => generators.Contains(tag);

    public bool IsLoaded => loaded != null;

    public ItemExperience? Of(string tag) => loaded != null && loaded.TryGetValue(tag, out var xp) ? xp : null;

    private Task<Dictionary<string, Coflnet.Sky.Core.Services.Item>?>? pending;

    /// <summary>
    /// Waits up to <paramref name="wait"/> for the item data; false when it is not there (yet). The source call is started once and
    /// reused: it can retry internally without end, so asking again must not start a second loop. A failed call is dropped so the
    /// next attempt starts a new one. Never blocks past <paramref name="ct"/>.
    /// </summary>
    public async Task<bool> Load(TimeSpan wait, CancellationToken ct)
    {
        if (loaded != null)
            return true;
        pending ??= Start();
        try
        {
            var all = await pending.WaitAsync(wait, ct);
            if (all == null)
                return false;
            generators = all.Keys.Where(tag => tag.Contains("_GENERATOR_")).ToHashSet();
            loaded = all.Values.Select(ExperienceOf).OfType<(string, ItemExperience)>().ToDictionary(e => e.Item1, e => e.Item2);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception)
        {
            pending = null;
            return false;
        }
    }

    private async Task<Dictionary<string, Coflnet.Sky.Core.Services.Item>?> Start()
    {
        await Task.Yield();
        return await items().GetItemsAsync();
    }

    private static (string, ItemExperience)? ExperienceOf(Coflnet.Sky.Core.Services.Item item)
    {
        if (item.Id == null || item.Experience == null)
            return null;
        foreach (var (skill, actions) in item.Experience)
            if (actions != null && actions.TryGetValue(MinionAction, out var xp) && xp > 0)
                return (item.Id, new ItemExperience(skill, xp));
        return null;
    }
}

/// <summary>
/// Loads <see cref="MinionExperience"/> in the background; never delays the app start or the shutdown. Attempts wait a bounded time
/// with a growing delay between them, and at most one warning is logged per pod (the item source is not reachable from every network).
/// </summary>
public sealed class MinionExperienceWarmup(MinionExperience experience, ILogger<MinionExperienceWarmup> logger) : BackgroundService
{
    public static TimeSpan AttemptWait { get; set; } = TimeSpan.FromMinutes(2);
    public static TimeSpan RetryDelay { get; set; } = TimeSpan.FromMinutes(5);
    public static TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var delay = RetryDelay;
        var warned = false;
        while (!stoppingToken.IsCancellationRequested && !await experience.Load(AttemptWait, stoppingToken))
        {
            if (!warned)
                logger.LogWarning("item experience not available, retrying with growing delay (first delay {Delay})", delay);
            warned = true;
            await DelayOrStop(delay, stoppingToken);
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks));
        }
    }

    private static async Task DelayOrStop(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
