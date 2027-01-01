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
    /// A copy of <paramref name="items"/> without the gains the spent ingredients explain. Kept are a declared drop of
    /// <paramref name="task"/> (its parts may have been sold at the same time), a compaction (<see cref="TaskPeriodFolder.IsCompactionInput"/> books its input) and a craft
    /// whose ingredients the task books as its costs.
    /// </summary>
    public static Dictionary<string, int> Without(Dictionary<string, int> items, MethodTask task,
        Func<string, IReadOnlyList<CraftRecipe>> recipesOf)
    {
        var result = new Dictionary<string, int>(items);
        var spent = items.Where(e => e.Value < 0).ToDictionary(e => e.Key, e => -(long)e.Value);
        if (spent.Count == 0 || recipesOf == null)
            return result;
        var costTags = task?.KeepableCostTags() ?? [];
        bool IsFree(string ingredient) => !(task?.IsConsumedCost(ingredient, -1, costTags) ?? false);
        foreach (var (tag, count) in items.Where(e => e.Value > 0 && !PseudoItems.IsPseudo(e.Key)))
        {
            if (task?.ProducesItem(tag) ?? false)
                continue;
            var recipe = recipesOf(tag).FirstOrDefault(r => CraftsPaid(r, spent) > 0
                && r.Ingredients.Keys.All(i => IsFree(i) && !EnchantedForms.IsCompactedInto(i, tag)));
            if (recipe != null)
                TakeCrafted(result, spent, tag, count, recipe);
        }
        return result;
    }

    private static void TakeCrafted(Dictionary<string, int> result, Dictionary<string, long> spent, string tag, int count, CraftRecipe recipe)
    {
        var perCraft = Math.Max(1, recipe.ResultCount);
        var crafts = Math.Min(CraftsPaid(recipe, spent), (count + perCraft - 1) / perCraft);
        foreach (var (ingredient, needed) in recipe.Ingredients)
            spent[ingredient] -= needed * crafts;
        var left = count - crafts * perCraft;
        if (left > 0)
            result[tag] = (int)left;
        else
            result.Remove(tag);
    }

    /// <summary>How many crafts of <paramref name="recipe"/> the spent items pay for in full.</summary>
    private static long CraftsPaid(CraftRecipe recipe, Dictionary<string, long> spent)
        => recipe.Ingredients.Count == 0 ? 0
            : recipe.Ingredients.Min(i => i.Value <= 0 ? 0 : spent.GetValueOrDefault(i.Key) / i.Value);
}
