using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services.Gear;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tasks.Gear;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// States, estimates and contexts for the investment tests. The task is a real one ("Coal Mining", category mining-ore) so the
/// stat and gear filters keep the mining stats; the profiles are the SYNTHETIC <see cref="GearFixtures"/>.
/// </summary>
internal static class InvestmentFixtures
{
    public const string CoalMining = "Coal Mining";
    public const string Speed = "Mining Speed";
    public const string Fortune = "Mining Fortune";
    public const string GemFortune = "Gemstone Fortune";
    public static readonly DateTime Now = RecommendationFixtures.Now;
    public static readonly string[] OldArmor = ["H1", "C1", "L1", "B1"];
    public static readonly string[] NewArmor = ["H2", "C2", "L2", "B2"];

    public static TaskEstimate Estimate(double rate = 1_000_000, string source = "personal", double trackedMinutes = 600, string task = CoalMining)
        => new() { TaskName = task, CoinsPerHour = rate, Source = source, PersonalTrackedMinutes = trackedMinutes };

    public static FakeTaskSource TaskSource(params TaskEstimate[] estimates) => new()
    {
        Params = new TaskParams
        {
            ServerEstimates = estimates.ToDictionary(e => e.TaskName, StringComparer.OrdinalIgnoreCase),
            OwnedItemTags = new HashSet<string>()
        }
    };

    /// <summary>A state whose current task is <paramref name="task"/>, with tab stats read two minutes ago when given.</summary>
    public static StateObject Doing(string task = CoalMining, Dictionary<string, double>? liveStats = null)
    {
        var state = RecommendationFixtures.State();
        var info = state.ExtractedInfo;
        info.CurrentTask = task;
        info.CurrentTaskSince = Now.AddMinutes(-30);
        if (liveStats != null)
        {
            info.LiveStats = liveStats;
            info.LiveStatsAt = Now.AddMinutes(-2);
        }
        return state;
    }

    public static Dictionary<string, double> Stats(double speed, double fortune = 100, double gemFortune = 10) => new()
    {
        [Speed] = speed, [Fortune] = fortune, [GemFortune] = gemFortune
    };

    /// <summary>Worn armor read an hour ago; no tool candidates, so the tool is unknown.</summary>
    public static GearSnapshot Armor(string[] tags, Dictionary<string, double>? helmetStats = null)
    {
        var gear = new GearSnapshot { ArmorAt = Now.AddHours(-1) };
        for (var i = 0; i < GearSnapshot.ArmorSlots.Length; i++)
            gear.Slots[GearSnapshot.ArmorSlots[i]] = new GearPiece { Tag = tags[i] };
        if (helmetStats != null)
            gear.Slots[GearSnapshot.Helmet].Stats = helmetStats;
        return gear;
    }

    /// <summary>Adds the test drill (Mining Speed +600 in its lore) as the only tool candidate, read an hour ago.</summary>
    public static GearSnapshot WithDrill(this GearSnapshot gear)
    {
        gear.ToolCandidates = OptimalTool.Candidates(GearTestItems.BareInventory(hotbar: [GearTestItems.Drill()]));
        gear.ToolAt = Now.AddHours(-1);
        return gear;
    }

    public static RecommendationContext Context(StateObject state, FakeTaskSource? tasks, Dictionary<string, long>? prices = null)
        => new(RecommendationFixtures.Player, state, Now, new RecommendationPreferences(), prices ?? new(), tasks);

    public static ResolvedGearProfile Profile(string json, string task)
    {
        GearFixtures.Catalog(json).TryGet(task, out var bound).Should().BeTrue();
        return GearBindingResolver.Resolve(bound.Profile, bound.Binding);
    }

    public static InvestmentOption Option(string id, double? cost, double? gain, double? perWeek = null) => new()
    {
        Id = id, TaskName = CoalMining, Title = id, Summary = "", Items = [], Cost = cost, DeltaCoinsPerHour = gain,
        ActiveHoursPerWeek = perWeek, Confidence = "medium", Basis = "test"
    };
}
