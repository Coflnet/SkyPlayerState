using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>A base crop (or a spread condition that is no crop, like Fire, or a bought item like Fermento) of the Greenhouse.</summary>
public sealed record GreenhouseCrop
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Item tag whose price values one piece; null for things without a price (Fire, Dead Plant).</summary>
    public string? BazaarTag { get; init; }
    public int? Stages { get; init; }
    public int? BaseDrop { get; init; }
    /// <summary>A crop with growth stages is grown; one with a price and no stages (Fermento) has to be bought.</summary>
    public bool IsBought => Stages == null && BazaarTag != null;
    /// <summary>Coins an NPC pays per piece (UNVERIFIED, Greenhouse crops were cut on 2026-11-17); null when unknown.</summary>
    public double? NpcPrice { get; init; }
    /// <summary>The compacted item worth <see cref="CompactionRatio"/> pieces; null when unknown.</summary>
    public string? EnchantedTag { get; init; }

    /// <summary>Pieces in one enchanted item.</summary>
    public const int CompactionRatio = 160;
}

/// <summary>One recipe ingredient: a mutation tag or a <see cref="GreenhouseCrop.Id"/>.</summary>
public sealed record GreenhouseIngredient(string Item, int Count)
{
    /// <summary>Plants of a multi-slot parent the recipe needs when <see cref="Count"/> is in blocks (UNVERIFIED); null: one plant per count.</summary>
    public int? Plants { get; init; }

    public int PlantCount => Plants ?? Count;
}

/// <summary>One drop of a harvest: a <see cref="GreenhouseCrop.Id"/> and how many.</summary>
public sealed record GreenhouseDrop(string Item, int Amount);

/// <summary>A mutation of <c>greenhouse-mutations.json</c>.</summary>
public sealed record GreenhouseMutation
{
    public string Tag { get; init; } = "";
    public string Name { get; init; } = "";
    public string Rarity { get; init; } = "";
    public List<string> Surfaces { get; init; } = new();
    /// <summary>Growth stages, 0 when it is harvestable as soon as it spawned.</summary>
    public int Stages { get; init; }
    /// <summary>The stage it is harvested at when that is not the last one (Magic Jellybean).</summary>
    public int? HarvestStage { get; init; }
    /// <summary>False for mutations the advisor must not recommend: no plain recipe spreads them (Jerryflower, Shellfruit) or they need a special setup (Godseed).</summary>
    public bool Advise { get; init; } = true;
    /// <summary>Chance per growth cycle that an empty slot sprouts it when its recipe is met (UNVERIFIED); null when unknown.</summary>
    public double? SpawnChance { get; init; }
    /// <summary>Edge length of the square it covers (1, 2 or 3 plant slots).</summary>
    public int Size { get; init; } = 1;
    public List<GreenhouseIngredient> Recipe { get; init; } = new();
    /// <summary>What the recipe needs beyond <see cref="Recipe"/> ("0 adjacent crops", "Secret").</summary>
    public string? RecipeNote { get; init; }
    public List<GreenhouseDrop> Drops { get; init; } = new();
    public int CopperPerAnalysis { get; init; }
    public string? Note { get; init; }

    /// <summary>Growth stages (one growth cycle each) from spawn to harvest; 0 for an instant mutation.</summary>
    public int StagesToHarvest => HarvestStage ?? Stages;
}

/// <summary>
/// The Greenhouse mutation table (<c>Services/Greenhouse/greenhouse-mutations.json</c>, embedded). Its provenance is in
/// the file (<see cref="Provenance"/>): in-game menu samples of 2026-12-07 plus a wiki mirror, and the Greenhouse balance
/// changes often, so the numbers go stale.
/// </summary>
public sealed class GreenhouseCatalog
{
    public const string ResourceName = "Coflnet.Sky.PlayerState.Services.Greenhouse.greenhouse-mutations.json";
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private static readonly Lazy<GreenhouseCatalog> embedded = new(LoadEmbedded);

    public static GreenhouseCatalog Embedded => embedded.Value;

    public Dictionary<string, string> Provenance { get; init; } = new();
    public List<GreenhouseCrop> BaseCrops { get; init; } = new();
    public List<GreenhouseMutation> Mutations { get; init; } = new();

    private Dictionary<string, GreenhouseMutation>? byTag;
    private Dictionary<string, GreenhouseMutation>? byName;
    private Dictionary<string, GreenhouseCrop>? crops;

    public GreenhouseMutation? ByTag(string? tag) => tag != null && (byTag ??= Mutations.ToDictionary(m => m.Tag)).TryGetValue(tag, out var m) ? m : null;

    /// <summary>By the display name the menus show ("Do-not-eat-shroom"), colour codes already removed.</summary>
    public GreenhouseMutation? ByName(string? name)
        => name != null && (byName ??= Mutations.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase)).TryGetValue(name.Trim(), out var m) ? m : null;

    public GreenhouseCrop? Crop(string id) => (crops ??= BaseCrops.ToDictionary(c => c.Id)).TryGetValue(id, out var c) ? c : null;

    /// <summary>Parses and validates; throws <see cref="InvalidDataException"/> for a recipe or drop that names something unknown.</summary>
    public static GreenhouseCatalog Load(string json)
    {
        var catalog = JsonSerializer.Deserialize<GreenhouseCatalog>(json, Json) ?? new GreenhouseCatalog();
        catalog.Validate();
        return catalog;
    }

    private void Validate()
    {
        var duplicate = Mutations.GroupBy(m => m.Tag).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null)
            throw new InvalidDataException($"greenhouse mutation {duplicate.Key} is listed twice");
        foreach (var mutation in Mutations)
        {
            var problem = Problem(mutation);
            if (problem != null)
                throw new InvalidDataException($"greenhouse mutation {mutation.Tag}: {problem}");
        }
    }

    /// <summary>A stated plants count must be positive, and a parent that covers several slots must state it.</summary>
    private bool PlantsProblem(GreenhouseIngredient ingredient)
        => ingredient.Plants <= 0 || ingredient.Plants == null && (ByTag(ingredient.Item)?.Size ?? 1) > 1;

    private string? Problem(GreenhouseMutation mutation)
    {
        if (string.IsNullOrEmpty(mutation.Tag) || string.IsNullOrEmpty(mutation.Name))
            return "no tag or name";
        if (mutation.Stages < 0 || mutation.HarvestStage > mutation.Stages || mutation.Size < 1)
            return "invalid stages or size";
        if (mutation.Advise && mutation.SpawnChance is not (> 0 and <= 1))
            return "an advisable mutation needs a spawn chance";
        var parent = mutation.Recipe.FirstOrDefault(i => i.Count <= 0 || Crop(i.Item) == null && ByTag(i.Item) == null);
        if (parent != null)
            return $"unknown or empty recipe parent {parent.Item}";
        var plants = mutation.Recipe.FirstOrDefault(PlantsProblem);
        if (plants != null)
            return $"recipe parent {plants.Item} needs a positive plants count, and a multi-slot parent must state it";
        var drop = mutation.Drops.FirstOrDefault(d => d.Amount <= 0 || Crop(d.Item) == null);
        return drop == null ? null : $"unknown or empty drop {drop.Item}";
    }

    private static GreenhouseCatalog LoadEmbedded()
    {
        using var stream = typeof(GreenhouseCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"embedded resource {ResourceName} is missing");
        using var reader = new StreamReader(stream);
        return Load(reader.ReadToEnd());
    }
}
