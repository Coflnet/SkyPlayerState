using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class MinionUpgradeSamplesTests
{
    [TestCase(0, "LILY_PAD", 8, 18.9, 768)]
    [TestCase(1, "REDSTONE", 7, 23, 576)]
    public void NextTierShowsEffectiveStatsAndNeverTreatsTheShortfallAsTheCost(int index, string type, int tier, double delay, int storage)
    {
        var chest = new ChestView { Items = PlacedMinionParserTests.Sample(index) };
        var key = MinionUpgradeSamples.Key(chest, "* Minion #");
        key.Should().Be($"Minion Preview {type} {tier}");
        var menu = MenuSamplerListener.BuildSample(chest, key!, default, new());
        var result = MinionUpgradeSamples.Read(type, tier, [menu], []);
        result.PreviewWithSetup.Should().Be(new MinionTierStats(delay, storage));
        result.Observations.Should().BeEmpty("the preview belongs to the previous tier");
        result.BaseStats.Should().BeNull();
        result.Materials.Should().BeNull();
    }

    [Test]
    public void MinionSamplesPreserveStackSizesAndExcludePlayerInventory()
    {
        var chest = new ChestView { Items = PlacedMinionParserTests.Sample(0) };
        chest.Items[21] = new Item { Tag = "WATER_LILY", Count = 32 };
        chest.Items[22] = new Item { Tag = "WATER_LILY", Count = 5 };
        chest.Items[23] = new Item { Tag = "ENCHANTED_WATER_LILY" };
        chest.Items[24] = new Item { Tag = "ENCHANTED_WATER_LILY", Count = 12 };
        chest.Items[54] = new Item { Tag = "WATER_LILY", Count = 64 };
        var menu = MenuSamplerListener.BuildSample(chest, "Minion Preview LILY_PAD 8", default, new());
        menu.Items.Single(i => i.Slot == 21).Count.Should().Be(32);
        menu.Items.Should().NotContain(i => i.Slot >= 54);
        var result = MinionUpgradeSamples.Read("LILY_PAD", 7, [menu], []);
        result.BaseStats.Should().BeNull();
        var setup = result.Observations.Single();
        setup.Storage["WATER_LILY"].Should().Be(37);
        setup.Storage["ENCHANTED_WATER_LILY"].Should().BeNull();
        setup.Upgrades.Should().Equal("SUPER_COMPACTOR_3000", "MINION_EXPANDER");
        setup.Fuel.Should().Be("ENCHANTED_LAVA_BUCKET");
        setup.SecondsBetweenActions.Should().Be(18.9);
    }

    [Test]
    public void MissingNextTierOnAnUpgradeableMinionLeavesTheMaxedBucketFree()
    {
        var chest = new ChestView { Items = PlacedMinionParserTests.Sample(0) };
        chest.Items[5] = new Item();
        MinionUpgradeSamples.Key(chest, "* Minion #").Should().BeNull();
        chest.Items[4].Tag = "LILY_PAD_GENERATOR_12";
        MinionUpgradeSamples.Key(chest, "* Minion #").Should().Be("Minion Setup LILY_PAD");
    }

    [Test]
    public void MaxedMinionRetainsEquipmentWithoutContaminatingBaseStats()
    {
        var chest = new ChestView { Items = PlacedMinionParserTests.Sample(2) };
        chest.Items[4].Tag = "REDSTONE_GENERATOR_12";
        chest.Items[5] = new Item();
        var key = MinionUpgradeSamples.Key(chest, "* Minion #");
        key.Should().Be("Minion Setup REDSTONE");
        var menu = MenuSamplerListener.BuildSample(chest, key!, default, new());
        var result = MinionUpgradeSamples.Read("REDSTONE", 12, [menu], []);
        result.BaseStats.Should().BeNull();
        result.PreviewWithSetup.Should().BeNull();
        result.Observations.Single().Shipping.Should().Be("ENCHANTED_HOPPER");
        result.Observations.Single().Upgrades.Should().Equal("DIAMOND_SPREADING", "SUPER_COMPACTOR_3000");
        MinionUpgradeSamples.Read("REDSTONE", 11, [menu], []).Observations.Should().BeEmpty();
    }

    [Test]
    public void RecipeBookIsSampledPerFamilyAndOnlyCompleteGridsSetTheBill()
    {
        var view = new ChestView { Name = "Copper Minion Recipes", Items = Enumerable.Range(0, 90).Select(_ => new Item()).ToList() };
        view.Items[11].Tag = "COPPER_GENERATOR_1";
        view.Items[12].Tag = "COPPER_GENERATOR_2";
        view.Items[12].Description = "§7Time Between Actions: §a17s\n§7Max Storage: §e192";
        var key = MinionUpgradeSamples.Key(view, MenuTitleNormalizer.Normalize(view.Name));
        key.Should().Be("Minion Recipes COPPER");
        var sample = MenuSamplerListener.BuildSample(view, key!, default, new());
        Recipe Grid(int count, string previous = "COPPER_GENERATOR_1") => new()
        {
            Tag = "COPPER_GENERATOR_2", ResultCount = 1,
            Ingredients = [new(previous, 1), .. Enumerable.Repeat(new KeyValuePair<string?, int>("COPPER_INGOT", count), 8)]
        };
        var partial = Grid(20);
        partial.Ingredients.RemoveAt(2);
        var wrong = Grid(20, "SHEEP_GENERATOR_1");
        var result = MinionUpgradeSamples.Read("COPPER", 2, [sample], [partial, wrong, Grid(20)]);
        result.BaseStats.Should().Be(new MinionTierStats(17, 192));
        view.Items[12].Description = "Time Between Actions: 10s\nMax Storage: 192";
        var conflict = MenuSamplerListener.BuildSample(view, key!, default, new());
        MinionUpgradeSamples.Read("COPPER", 2, [sample, conflict], []).BaseStats.Should().BeNull();
        view.Items[11].Tag = "IMAGINARY_GENERATOR_1";
        view.Items[12].Tag = "IMAGINARY_GENERATOR_2";
        MinionUpgradeSamples.Key(view, "* Minion Recipes").Should().BeNull();
        MinionUpgradeSamples.Generator("COPPER_GENERATOR_99").Should().BeNull();
        result.Materials.Should().BeEquivalentTo(new Dictionary<string, int> { ["COPPER_INGOT"] = 160 });
        MinionUpgradeSamples.Read("COPPER", 2, [], [partial, wrong]).Materials.Should().BeNull();
        MinionUpgradeSamples.Read("COPPER", 2, [], [Grid(20), Grid(10)]).Materials.Should().BeNull();
    }

    [Test]
    public void InfernoBookAndPreviewAllowThousandsSeparators()
    {
        MenuSample book = new() { Title = "Minion Recipes INFERNO", Items = [
            new() { Slot = 11, Tag = "INFERNO_GENERATOR_1", Description = "Time Between Actions: 1,013s\nMax Storage: 64" }] };
        MenuSample preview = new() { Title = "Minion Preview INFERNO 2", Items = [
            new() { Slot = 4, Tag = "INFERNO_GENERATOR_1" },
            new() { Slot = 5, Name = "Next Tier", Description = "Time Between Actions: 1,013s ➜ 982s\nMax Storage: 64 ➜ 192" }] };
        MinionUpgradeSamples.Read("INFERNO", 1, [book], []).BaseStats.Should().Be(new MinionTierStats(1013, 64));
        MinionUpgradeSamples.Read("INFERNO", 2, [preview], []).PreviewWithSetup.Should().Be(new MinionTierStats(982, 192));
    }

    [Test]
    public void HardStoneTenNeedsTheWholeCross()
    {
        KeyValuePair<string?, int> stone = new("CONCENTRATED_STONE", 1);
        Recipe recipe = new() { Tag = "HARD_STONE_GENERATOR_10", ResultCount = 1,
            Ingredients = [default, stone, default, stone, new("HARD_STONE_GENERATOR_9", 1), stone, default, stone, default] };
        MinionUpgradeSamples.Read("HARD_STONE", 10, [], [recipe]).Materials.Should().Contain("CONCENTRATED_STONE", 4);
        recipe.Ingredients[1] = default;
        MinionUpgradeSamples.Read("HARD_STONE", 10, [], [recipe]).Materials.Should().BeNull();
    }

    [Test]
    public void RecipeCannotUseItsOwnResultAsAnIngredient()
    {
        Recipe recipe = new() { Tag = "SPONGE_GENERATOR_1", ResultCount = 1,
            Ingredients = [new("SPONGE_GENERATOR_1", 1), .. Enumerable.Repeat(new KeyValuePair<string?, int>("SPONGE", 8), 8)] };
        MinionUpgradeSamples.Read("SPONGE", 1, [], [recipe]).Materials.Should().BeNull();
    }

    [Test]
    public void SvenKeepsTheAdditionalMinionAsAnIngredient()
    {
        Recipe recipe = new() { Tag = "SVEN_GENERATOR_2", ResultCount = 1,
            Ingredients = [new("SVEN_GENERATOR_1", 1), new("GOLD_GENERATOR_1", 1),
                .. Enumerable.Repeat(new KeyValuePair<string?, int>("WOLF_TOOTH", 20), 7)] };
        MinionUpgradeSamples.Read("SVEN", 2, [], [recipe]).Materials.Should().BeEquivalentTo(
            new Dictionary<string, int> { ["WOLF_TOOTH"] = 140, ["GOLD_GENERATOR_1"] = 1 });
    }

    [Test]
    public void TierTwelveStoneIsACompleteUpgradeWithThePreviousMinion()
    {
        var stone = "GENERATOR_UPGRADE_STONE_FISHING_12";
        Recipe recipe = new() { Tag = "COD_GENERATOR_12", ResultCount = 1, Ingredients = [new("COD_GENERATOR_11", 1), new(stone, 1)] };
        MinionUpgradeSamples.Read("COD", 12, [], [recipe]).Materials.Should().ContainKey(stone);
    }
}
