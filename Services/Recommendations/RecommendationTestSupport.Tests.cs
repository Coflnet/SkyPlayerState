using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using Microsoft.Extensions.Logging.Abstractions;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualTimeProvider(DateTime start) : TimeProvider
{
    public DateTime Now { get; set; } = start;
    public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>Canned task results; counts how often parameters, single tasks and the full list were requested.</summary>
internal sealed class FakeTaskSource : IRecommendationTaskSource
{
    public Dictionary<string, TaskResult> Results { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<TaskResult> All { get; set; } = [];
    /// <summary>What <see cref="Parameters"/> hands out; tests set <c>BazaarPrices</c> on it.</summary>
    public TaskParams Params { get; set; } = new();
    public int ParameterCalls;
    public int ExecuteCalls;
    public int ExecuteAllCalls;

    public Task<TaskParams> Parameters()
    {
        Interlocked.Increment(ref ParameterCalls);
        return Task.FromResult(Params);
    }

    public Task<TaskResult> Execute(string registryName)
    {
        Interlocked.Increment(ref ExecuteCalls);
        return Task.FromResult(Results.GetValueOrDefault(registryName));
    }

    public Task<IReadOnlyList<TaskResult>> ExecuteAll()
    {
        Interlocked.Increment(ref ExecuteAllCalls);
        return Task.FromResult<IReadOnlyList<TaskResult>>(All);
    }
}

/// <summary>Builds contexts from in-memory states through the real preference reader; counts its calls.</summary>
internal sealed class FakeContextFactory(ManualTimeProvider time, IRecommendationPreferenceStore preferences) : IRecommendationContextFactory
{
    public RecommendationPreferenceReader Reader { get; } = new(preferences, time, NullLogger<RecommendationPreferenceReader>.Instance);
    public Dictionary<string, StateObject> States { get; } = new(StringComparer.OrdinalIgnoreCase);
    public FakeTaskSource Tasks { get; set; } = new();
    /// <summary>Throws from Create when set, like a state read that fails.</summary>
    public Exception Failure { get; set; }
    /// <summary>The event states fingerprint the created contexts carry, see RecommendationContext.EventFingerprint.</summary>
    public string EventFingerprint { get; set; } = "";
    public int Creates;
    /// <summary>Creates that had to read the state themselves.</summary>
    public int StateReads;

    public async Task<RecommendationContext> Create(string playerName, StateObject state, CancellationToken ct, bool forPush = false)
    {
        Interlocked.Increment(ref Creates);
        if (Failure != null)
            throw Failure;
        if (state == null)
        {
            Interlocked.Increment(ref StateReads);
            state = States.GetValueOrDefault(playerName);
        }
        var prefs = await Reader.Read(state?.McInfo?.Uuid ?? Guid.Empty, ct, allowFresh: forPush);
        return new RecommendationContext(playerName, state, time.Now, prefs.Preferences, new Dictionary<string, long>(), Tasks)
        {
            PreferencesDegraded = prefs.Degraded,
            EventFingerprint = EventFingerprint
        };
    }
}

/// <summary>A preference store that can be switched to failing reads, for outage tests.</summary>
internal sealed class FlakyPreferenceStore(IRecommendationPreferenceStore inner) : IRecommendationPreferenceStore
{
    public bool Failing { get; set; }
    public int Reads;

    public Task<RecommendationPreferences> Get(Guid playerUuid)
    {
        Interlocked.Increment(ref Reads);
        return Failing ? throw new InvalidOperationException("store down") : inner.Get(playerUuid);
    }

    public Task Set(Guid playerUuid, string kind, string itemId, bool disabled, DateTime? snoozedUntil)
        => inner.Set(playerUuid, kind, itemId, disabled, snoozedUntil);

    public Task Clear(Guid playerUuid, string kind, string itemId) => inner.Clear(playerUuid, kind, itemId);

    /// <summary>Runs inside <see cref="DeletePlayer"/> before the delete, like a read on another thread.</summary>
    public Func<Task> BeforeDelete { get; set; }

    public async Task DeletePlayer(Guid playerUuid)
    {
        if (Failing)
            throw new InvalidOperationException("store down");
        if (BeforeDelete != null)
            await BeforeDelete();
        await inner.DeletePlayer(playerUuid);
    }
}

/// <summary>A provider whose output the test sets; counts its runs.</summary>
internal sealed class StubProvider : IRecommendationProvider
{
    public StubProvider(params RecommendationKindInfo[] kinds) => Kinds = kinds;

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; }
    public Func<RecommendationContext, CancellationToken, Task<IReadOnlyList<Recommendation>>> Body { get; set; }
        = (_, _) => Task.FromResult<IReadOnlyList<Recommendation>>([]);
    public int Runs;

    public Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        Interlocked.Increment(ref Runs);
        return Body(ctx, ct);
    }

    public StubProvider Returning(params Recommendation[] items)
    {
        Body = (_, _) => Task.FromResult<IReadOnlyList<Recommendation>>(items);
        return this;
    }

    /// <summary>Like <see cref="Returning"/>, but answers only after <paramref name="delay"/>, like a slow task list.</summary>
    public StubProvider ReturningAfter(TimeSpan delay, params Recommendation[] items)
    {
        Body = async (_, ct) =>
        {
            await Task.Delay(delay, ct);
            return items;
        };
        return this;
    }
}

internal static class RecommendationFixtures
{
    public static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
    public const string Player = "Ekwav";

    /// <summary>An inventory item; a PET_ tag carries its petInfo with <paramref name="tier"/>, like the real item does.</summary>
    public static Item InventoryItem(string tag, int count, string tier = "COMMON") => new()
    {
        Tag = tag, Count = count,
        ExtraAttributes = tag.StartsWith("PET_") ? new() { ["petInfo"] = $"{{\"type\":\"{tag[4..]}\",\"tier\":\"{tier}\"}}" } : null
    };
    public static readonly Guid Uuid = Guid.Parse("11111111-2222-3333-4444-555555555555");

    public static RecommendationKindInfo Kind(string kind, bool needsTaskList = false, double activeMinutes = 2)
        => new() { Kind = kind, DisplayName = kind + " name", Group = "Test", DefaultActiveMinutesMin = activeMinutes, DefaultActiveMinutesMax = activeMinutes, NeedsTaskList = needsTaskList };

    public static Recommendation Item(string kind, string suffix, string type = RecommendationTypes.Slot,
        double? oneOff = null, DateTime? dueAt = null, double? coinsPerHour = null) => new()
    {
        Kind = kind, Id = $"{kind}:{suffix}", Type = type, Title = $"{kind} {suffix}", DueAt = dueAt,
        Value = oneOff == null && coinsPerHour == null ? null : new ValueEstimate { OneOffProfit = oneOff, CoinsPerHour = coinsPerHour }
    };

    /// <summary>A composter read an hour ago that holds nothing, so it is due for a refill; the upgrades were never read.</summary>
    public static Composter EmptyComposter() => new() { SeenAt = Now.AddHours(-1), MatterCap = 250_000, FuelCap = 280_000 };

    public static StateObject State(Guid? uuid = null) => new()
    {
        PlayerId = Player,
        McInfo = new McInfo { Uuid = uuid ?? Uuid, Name = Player },
        ExtractedInfo = new ExtractedInfo()
    };

    public static RecommendationContext Context(StateObject state, FakeTaskSource tasks = null, RecommendationPreferences prefs = null, DateTime? now = null)
        => new(Player, state, now ?? Now, prefs ?? new RecommendationPreferences(), new Dictionary<string, long>(), tasks);

    /// <summary>Engine over the given providers with an in-memory preference store (switchable to failing) and a fake context factory.</summary>
    public static (RecommendationEngine Engine, FakeContextFactory Contexts, FlakyPreferenceStore Prefs, ManualTimeProvider Time)
        Engine(params IRecommendationProvider[] providers)
    {
        var time = new ManualTimeProvider(Now);
        var prefs = new FlakyPreferenceStore(new InMemoryRecommendationPreferenceStore(time));
        var contexts = new FakeContextFactory(time, prefs);
        contexts.States[Player] = State();
        var engine = new RecommendationEngine(providers, contexts, prefs, contexts.Reader, time, NullLogger<RecommendationEngine>.Instance);
        return (engine, contexts, prefs, time);
    }

    public static IEnumerable<Recommendation> AllItems(RecommendationPlan plan)
        => plan.Checklist.Concat(plan.Scans).Concat(plan.ActiveTaskAlternatives).Append(plan.ActiveTask).Where(i => i != null);
}
