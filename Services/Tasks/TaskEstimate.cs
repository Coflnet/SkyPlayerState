using System;
using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// A single task's estimated coins per hour for one player, with the inputs that produced it.
/// Produced server side by <see cref="TaskEstimator"/> (personal/stat-bucket/global blending,
/// saturation), consumed in-process by <see cref="MethodTask.ComputeFromServerEstimate"/> to render
/// the final <see cref="TaskResult"/>, and exposed to SkyModCommands as-is via the generated
/// PlayerState.Client (this shape must stay in sync with the OpenAPI schema).
/// </summary>
public class TaskEstimate
{
    public string TaskName { get; set; }
    public string Category { get; set; }
    /// <summary>What the method is, same text as /Task/methods (MethodTask.Description).</summary>
    public string Description { get; set; }
    /// <summary>Active, Passive or Limited - see MethodTask.TaskType. Serialized as a number like TaskResult.Type.</summary>
    public TaskType Type { get; set; }
    public string Source { get; set; }         // personal | stat_bucket | global | formula
    public byte StatBucket { get; set; }
    // Both already net of ingredient cost for recipe tasks (MethodTask.FormulaCosts, e.g. the 16
    // Fine gems a Gemstone Mixture consumes) - see TaskEstimator.RateFromAggregate/
    // RateFromPlayerStat/FormulaRate, all of which subtract MethodTask.ScaledFormulaCost before
    // this reaches either field. MethodTask.ComputeFromServerEstimate must not subtract it again.
    public double CoinsPerHour { get; set; }   // after saturation penalty
    public double RawCoinsPerHour { get; set; }// before saturation penalty
    public double PersonalTrackedMinutes { get; set; }
    public double CommunityTrackedHours { get; set; }
    /// <summary>
    /// What the top players make: the community coins/hour plus how far the 95th percentile of the per player rates lies
    /// above their pooled rate (see TopPlayersRate). Null without community data, for a personal headline, with fewer than 20
    /// players of at least 1 hour, or when it is not above <see cref="CoinsPerHour"/>.
    /// </summary>
    public double? TopPlayersCoinsPerHour { get; set; }
    /// <summary>Players of at least 1 hour behind <see cref="TopPlayersCoinsPerHour"/> ("top 5% of N players"), null when it is null.</summary>
    public int? TopPlayersSampleSize { get; set; }
    public int Contributors { get; set; }
    public int CurrentDoers { get; set; }
    public int DoersChange20m { get; set; }
    public List<TaskDropRate> Drops { get; set; } = new();
    /// <summary>What a player needs for this task (hard ones block it, soft ones are recommended). Declared data only, never per player.</summary>
    public List<TaskRequirementInfo> Requirements { get; set; } = new();
    public string TraceId { get; set; }
    /// <summary>Wiki page explaining the method/main item, or null if not curated - see MethodTask.WikiUrl.</summary>
    public string WikiUrl { get; set; }
    /// <summary>The exact zone to stand in to do this method - see MethodTask.Where.</summary>
    public string Where { get; set; }
    /// <summary>The SkyBlock island Where belongs to, or null if unknown - see SkyblockZones.IslandOf.</summary>
    public string Island { get; set; }
    /// <summary>Wiki page for Island (has the island's map), or null if unknown.</summary>
    public string WhereWikiUrl { get; set; }
    /// <summary>Warp command to get close: the task's own, else the island's, else null.</summary>
    public string Warp { get; set; }
    /// <summary>Ordered, followable steps a total beginner can click through - see MethodTask.Steps.</summary>
    public List<TaskStep> Steps { get; set; } = new();
    /// <summary>Up to 3 best zones by coins/hour (same thresholds as <see cref="BestZone"/>), best first, empty when none qualifies.</summary>
    public List<BestZoneEntry> BestZones { get; set; } = new();
    /// <summary>Zone where the highest coins/hour was observed across several players, null when no zone qualifies - see TaskEstimator.PickBestZone.</summary>
    public string BestZone { get; set; }
    /// <summary>Observed coins per hour in <see cref="BestZone"/>, 0 when none.</summary>
    public double BestZoneCoinsPerHour { get; set; }
    /// <summary>Distinct players the <see cref="BestZone"/> rate was observed from, 0 when none.</summary>
    public int BestZonePlayers { get; set; }
    /// <summary>The SkyBlock event or mayor perk the task needs (e.g. "Spooky Festival"), null when it is always doable - see MethodTask.RequiredEvent.</summary>
    public string RequiredEvent { get; set; }
    /// <summary>False while <see cref="RequiredEvent"/> is known not to run; true when it runs, the task needs none, or that could not be checked.</summary>
    public bool Available { get; set; } = true;
    /// <summary>Why the task is not (or maybe not) possible right now and what has to be active, null when plainly available.</summary>
    public string AvailabilityNote { get; set; }
    /// <summary>When an unavailable task is possible again (UTC), null when available or unknown.</summary>
    public DateTime? NextAvailableAt { get; set; }
}

/// <summary>The public, player independent part of a <see cref="TaskRequirement"/>.</summary>
public class TaskRequirementInfo
{
    public string Label { get; set; }
    /// <summary>One of <see cref="RequirementKinds"/>.</summary>
    public string Kind { get; set; }
    public string Key { get; set; }
    public int Target { get; set; }
    /// <summary>True when the game blocks the player without it, false when only recommended.</summary>
    public bool Hard { get; set; }

    public static TaskRequirementInfo From(TaskRequirement r) =>
        new() { Label = r.Label, Kind = r.Kind, Key = r.Key, Target = r.Target, Hard = r.Hard };
}

public class TaskDropRate
{
    public string ItemTag { get; set; }
    public double RatePerHour { get; set; }
    public double PriceEach { get; set; }
    public double ContributionPerHour { get; set; }
    /// <summary>
    /// Null for a regular drop; <see cref="RareKind"/> for an item of the rare/EV pool, whose rate is its share of the
    /// pool (drift and evidence scaled like the coins/hour) divided by its price.
    /// </summary>
    public string Kind { get; set; }

    /// <summary>Value of <see cref="Kind"/> for a rare pool drop.</summary>
    public const string RareKind = "rare";
    /// <summary>Display label of a <see cref="RareKind"/> drop.</summary>
    public const string RareLabel = "Rare drop";
}

/// <summary>A zone with the coins/hour observed there and the distinct players it came from.</summary>
public class BestZoneEntry
{
    public string Zone { get; set; }
    public double CoinsPerHour { get; set; }
    public int Players { get; set; }
}
