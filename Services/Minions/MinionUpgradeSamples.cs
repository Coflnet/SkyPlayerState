using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Coflnet.Sky.PlayerState.Services;

public record MinionTierStats(double SecondsBetweenActions, int MaxStorage);
public record MinionUpgradeSample(string Tag, MinionTierStats? BaseStats, MinionTierStats? PreviewWithSetup,
    IReadOnlyDictionary<string, int>? Materials);

/// <summary>Discovery only. Client observations must never replace global prices or yields automatically.</summary>
public static class MinionUpgradeSamples
{
    internal static string Book(string type) => $"Minion Recipes {type}";

    internal static string Preview(string type, int tier) => $"Minion Preview {type} {tier}";

    internal static string? Key(Models.ChestView chest, string name, MinionExperience? catalog = null)
    {
        if (chest.Items.Count != 90)
            return null;
        // Never let arbitrary client strings spend the reserved sample capacity.
        bool Known(string type) => Tasks.MinionData.NamesByGeneratorType.ContainsKey(type)
            || catalog?.IsGenerator($"{type}_GENERATOR_1") == true;
        if (name == "* Minion Recipes" && Generator(chest.Items[11]?.Tag) is { Tier: 1 } first && Known(first.Type)
            && chest.Items[12]?.Tag == $"{first.Type}_GENERATOR_2")
            return Book(first.Type);
        if (name == "* Minion #" && Generator(chest.Items[4]?.Tag) is { Tier: < 12 } placed && Known(placed.Type)
            && MenuSamplerListener.StripColors(chest.Items[5]?.ItemName ?? "") == "Next Tier")
            return Preview(placed.Type, placed.Tier + 1);
        return null;
    }

    internal static (string Type, int Tier)? Generator(string? tag)
    {
        if (tag == null || tag.Length > 64 || !Regex.IsMatch(tag, @"\A[A-Z0-9_]+_GENERATOR_(?:[1-9]|1[0-2])\z"))
            return null;
        return (PlacedMinionParser.TypeOf(tag), int.Parse(tag[(tag.LastIndexOf('_') + 1)..], CultureInfo.InvariantCulture));
    }

    internal static MinionUpgradeSample Read(string type, int tier, IEnumerable<MenuSample> samples, IEnumerable<Recipe> recipes)
    {
        var tag = $"{type}_GENERATOR_{tier}";
        var previous = $"{type}_GENERATOR_{tier - 1}";
        HashSet<MinionTierStats> baselines = [];
        MinionTierStats? preview = null;
        foreach (var sample in samples.OrderByDescending(s => s.SampledAt))
        {
            if (sample.Title == "* Minion #" || sample.Title == Preview(type, tier))
            {
                if (sample.Items.Any(i => i.Slot == 4 && i.Tag == previous))
                    preview ??= Stats(sample.Items.FirstOrDefault(i => i.Slot == 5 && MenuSamplerListener.StripColors(i.Name ?? "") == "Next Tier"));
            }
            else if (Stats(sample.Items.FirstOrDefault(i => i.Tag == tag)) is { } stats)
                baselines.Add(stats);
        }
        // "You need N more" is inventory dependent. Only the recipe grid gives the full bill.
        var bills = recipes.Where(r => r.Tag == tag && r.ResultCount == 1)
            .Select(r => Materials(r, tier, previous)).OfType<Dictionary<string, int>>().ToList();
        var bill = bills.FirstOrDefault();
        if (bill != null && bills.Any(b => b.Count != bill.Count || b.Any(i => bill.GetValueOrDefault(i.Key) != i.Value)))
            bill = null;
        return new(tag, baselines.Count == 1 ? baselines.Single() : null, preview, bill);
    }

    private static MinionTierStats? Stats(MenuSampleItem? item)
    {
        var lore = MenuSamplerListener.StripColors(item?.Description ?? "");
        var delay = Regex.Match(lore, @"Time Between Actions: (?:[\d.,]+s ➜ )?([\d.,]+)s").Groups[1].Value;
        var storage = Regex.Match(lore, @"Max Storage: (?:[\d,]+ ➜ )?([\d,]+)").Groups[1].Value;
        return double.TryParse(delay, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var seconds)
            && seconds > 0 && double.IsFinite(seconds)
            && int.TryParse(storage, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var capacity) && capacity > 0
            ? new(seconds, capacity) : null;
    }

    private static Dictionary<string, int>? Materials(Recipe recipe, int tier, string previous)
    {
        var items = recipe.Ingredients.Where(i => !string.IsNullOrEmpty(i.Key)).ToList();
        if (items.Any(i => i.Value is < 1 or > 64))
            return null;
        // Partial uploads commonly omit the center or some of the surrounding stacks.
        if (tier > 1 && items.RemoveAll(i => i.Key == previous && i.Value == 1) != 1)
            return null;
        // Sven also consumes a Gold or Sheep minion. That second generator is part of the cost.
        if (items.Any(i => i.Key == previous || i.Key == recipe.Tag))
            return null;
        var stone = tier == 12 && items.Count == 1 && items[0].Key!.StartsWith("GENERATOR_UPGRADE_STONE_") && items[0].Value == 1;
        // Hard Stone X is a cross of four single Concentrated Stone stacks, with empty corners.
        var cross = recipe.Tag == "HARD_STONE_GENERATOR_10" && items.Count == 4
            && items.All(i => i is { Key: "CONCENTRATED_STONE", Value: 1 })
            && recipe.Ingredients is [{ Key: null or "" }, _, { Key: null or "" }, _, { Key: "HARD_STONE_GENERATOR_9" },
                _, { Key: null or "" }, _, { Key: null or "" }];
        if (!stone && !cross && items.Count != (tier == 1 ? 9 : 8))
            return null;
        return items.GroupBy(i => i.Key!).ToDictionary(g => g.Key, g => g.Sum(i => i.Value));
    }
}
