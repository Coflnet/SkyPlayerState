using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Gains of a period that were crafted from items the player already had: the ingredients left in the same period. They
/// are no loot of the activity, and the ingredients' loss is not booked for most tasks, so the output counted in full
/// (2027-01-01: one Fel Rose crafted in the Village as Festival Fishing loot, Figstone as Birch Foraging loot).
/// </summary>
internal static class CraftedGains
{
    /// <summary>
    /// A copy of <paramref name="items"/> without the gains crafted from spent ingredients, and without those ingredients: a
    /// compacted form gained beside them would book them as its input. Only an exact match of all amounts counts as a craft,
    /// so that a real catch stays when some of its recipe's ingredients happened to be used. Kept are a declared drop of
    /// <paramref name="task"/>, a compaction (<see cref="TaskPeriodFolder.IsCompactionInput"/> books its input) and a craft
    /// whose ingredients the task books as its costs.
    /// </summary>
    public static Dictionary<string, int> Without(Dictionary<string, int> items, MethodTask task,
        Func<string, IReadOnlyList<CraftRecipe>> recipesOf)
    {
        var result = new Dictionary<string, int>(items);
        if (!items.Values.Any(count => count < 0))
            return result;
        var costTags = task?.KeepableCostTags() ?? [];
        bool IsFree(string ingredient) => !(task?.IsConsumedCost(ingredient, -1, costTags) ?? false);
        foreach (var (tag, count) in items.Where(e => e.Value > 0 && !PseudoItems.IsPseudo(e.Key)))
        {
            if (task?.ProducesItem(tag) ?? false)
                continue;
            var recipe = recipesOf(tag).FirstOrDefault(r => IsCraft(r, count, result)
                && r.Ingredients.Keys.All(i => IsFree(i) && !EnchantedForms.IsCompactedInto(i, tag)));
            if (recipe == null)
                continue;
            result.Remove(tag);
            foreach (var ingredient in recipe.Ingredients.Keys)
                result.Remove(ingredient);
        }
        return result;
    }

    /// <summary>Whether exactly the ingredients of <paramref name="count"/> items left.</summary>
    private static bool IsCraft(CraftRecipe recipe, int count, Dictionary<string, int> items)
    {
        var perCraft = Math.Max(1, recipe.ResultCount);
        return count % perCraft == 0 && recipe.Ingredients.Count > 0
            && recipe.Ingredients.All(i => items.GetValueOrDefault(i.Key) == -(long)i.Value * (count / perCraft));
    }
}
