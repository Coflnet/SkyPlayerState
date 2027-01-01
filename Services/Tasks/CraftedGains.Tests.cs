using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Services;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Items crafted from the player's own stock are no loot of the activity (<see cref="CraftedGains"/>).</summary>
public class CraftedGainsTests
{
    private static readonly TaskRegistry Registry = new();

    private static readonly Dictionary<string, CraftRecipe> Recipes = new()
    {
        ["FEL_ROSE"] = Recipe(1, ("FEL_PEARL", 16), ("GOLEM_POPPY", 3)),
        ["FIGSTONE"] = Recipe(1, ("ENCHANTED_FIG_LOG", 160)),
        ["ENCHANTED_COAL"] = Recipe(1, ("COAL", 160)),
        ["ARROW_BUNDLE"] = Recipe(4, ("FLINT", 1)),
        ["PRECURSOR_APPARATUS"] = Recipe(1, ("CONTROL_SWITCH", 1), ("ROBOTRON_REFLECTOR", 1))
    };

    private static CraftRecipe Recipe(int resultCount, params (string tag, int count)[] ingredients)
        => new(ingredients.ToDictionary(i => i.tag, i => i.count), resultCount, DateTime.UnixEpoch);

    private static Dictionary<string, int> Without(string task, Dictionary<string, int> items)
        => CraftedGains.Without(items, (MethodTask)Registry.GetByName(task)
                ?? throw new AssertionException(task + " is not registered"),
            tag => Recipes.TryGetValue(tag, out var recipe) ? [recipe] : []);

    /// <summary>Recorded 2026-12: a Fel Rose crafted in the Village was the top loot of Festival Fishing.</summary>
    [Test]
    public void ItemCraftedFromOwnStock_IsNoLoot()
    {
        var result = Without("Water Fishing", new() { ["RAW_FISH"] = 90, ["FEL_ROSE"] = 1, ["FEL_PEARL"] = -16, ["GOLEM_POPPY"] = -3 });

        result.Should().NotContainKey("FEL_ROSE");
        result["RAW_FISH"].Should().Be(90);
    }

    /// <summary>Recorded 2026-12: three Figstone crafted from 480 logs as Birch Foraging loot.</summary>
    [Test]
    public void SeveralCrafts_AreNoLoot()
    {
        Without("Birch Foraging", new() { ["FIGSTONE"] = 3, ["ENCHANTED_FIG_LOG"] = -480 }).Should().BeEmpty();
        Without("Birch Foraging", new() { ["ARROW_BUNDLE"] = 8, ["FLINT"] = -2 }).Should().BeEmpty();
    }

    /// <summary>Other amounts left for another reason (sold, used): the gain is taken for a real one.</summary>
    [TestCase(-320)]
    [TestCase(-500)]
    public void GainNotMatchingTheSpentAmount_Stays(int spent)
        => Without("Birch Foraging", new() { ["FIGSTONE"] = 3, ["ENCHANTED_FIG_LOG"] = spent })["FIGSTONE"].Should().Be(3);

    [Test]
    public void GainWithoutAllIngredients_Stays()
        => Without("Water Fishing", new() { ["FEL_ROSE"] = 1, ["FEL_PEARL"] = -16 })["FEL_ROSE"].Should().Be(1);

    /// <summary>One set of ingredients explains one craft, not one per output.</summary>
    [Test]
    public void SpentIngredients_ExplainOnlyOneOutput()
    {
        var recipe = Recipe(1, ("FEL_PEARL", 16));
        var result = CraftedGains.Without(new() { ["FIRST"] = 1, ["SECOND"] = 1, ["FEL_PEARL"] = -16 }, null, _ => [recipe]);

        result.Where(i => i.Value > 0).Should().ContainSingle();
    }

    /// <summary>The spent ingredients go with the craft: beside a compacted form of them they would be booked as its input.</summary>
    [Test]
    public void IngredientsOfACraft_AreNoCostBesideACompactedForm()
    {
        var recipe = Recipe(1, ("ENCHANTED_COAL", 16));
        var items = new Dictionary<string, int> { ["ENCHANTED_COAL"] = -16, ["ENCHANTED_COAL_BLOCK"] = 1, ["CRAFTED"] = 1 };
        var task = (MethodTask)Registry.GetByName("Coal Mining");

        var left = CraftedGains.Without(items, task, tag => tag == "CRAFTED" ? [recipe] : []);

        TaskPeriodFolder.FilterOwnedItems(left, task).Should().BeEquivalentTo(new Dictionary<string, int> { ["ENCHANTED_COAL_BLOCK"] = 1 });
    }

    /// <summary>A compaction stays: its spent input is booked beside it (TaskPeriodFolder.IsCompactionInput).</summary>
    [Test]
    public void CompactedForm_Stays()
        => Without("Coal Mining", new() { ["ENCHANTED_COAL"] = 2, ["COAL"] = -320 })["ENCHANTED_COAL"].Should().Be(2);

    /// <summary>A real drop is no craft because its parts were sold meanwhile; Viscera is a declared rare drop.</summary>
    [TestCase("Ghost (The Mist)", "SORROW")]
    [TestCase("Revenant Slayer", "REVENANT_VISCERA")]
    public void DeclaredDropOfTheTask_Stays(string task, string drop)
    {
        var recipe = Recipe(1, ("FEL_PEARL", 1));

        CraftedGains.Without(new() { [drop] = 2, ["FEL_PEARL"] = -2 }, (MethodTask)Registry.GetByName(task), _ => [recipe])[drop]
            .Should().Be(2);
    }

    [Test]
    public void TheCallersItems_AreNotChanged()
    {
        var items = new Dictionary<string, int> { ["FEL_ROSE"] = 1, ["FEL_PEARL"] = -16, ["GOLEM_POPPY"] = -3 };

        Without("Water Fishing", items);

        items["FEL_ROSE"].Should().Be(1);
    }
}
