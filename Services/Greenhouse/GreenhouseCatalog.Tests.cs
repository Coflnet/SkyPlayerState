#nullable disable
using System.IO;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class GreenhouseCatalogTests
{
    private static readonly string[] Rarities = ["COMMON", "UNCOMMON", "RARE", "EPIC", "LEGENDARY"];

    [Test]
    public void EmbeddedFile_LoadsFortyMutationsWithProvenance()
    {
        var catalog = GreenhouseCatalog.Embedded;

        catalog.Mutations.Should().HaveCount(40);
        catalog.Mutations.Select(m => m.Tag).Should().OnlyHaveUniqueItems();
        catalog.Mutations.Should().OnlyContain(m => Rarities.Contains(m.Rarity));
        catalog.Provenance["date"].Should().Be("2026-12-07");
        catalog.Provenance["unverified"].Should().Contain("changes often");
    }

    [Test]
    public void EveryRecipeParentAndDrop_Exists()
    {
        var catalog = GreenhouseCatalog.Embedded;

        foreach (var mutation in catalog.Mutations)
        {
            mutation.Recipe.Should().OnlyContain(i => catalog.Crop(i.Item) != null || catalog.ByTag(i.Item) != null, mutation.Tag);
            mutation.Drops.Should().OnlyContain(d => catalog.Crop(d.Item).BazaarTag != null, mutation.Tag);
            (mutation.Advise ? mutation.SpawnChance : 1).Should().BeInRange(0.01, 1, mutation.Tag);
        }
    }

    [Test]
    public void UnknownRecipeParent_FailsTheLoad()
    {
        var json = """{"baseCrops":[{"id":"WHEAT","name":"Wheat","bazaarTag":"WHEAT"}],"mutations":[{"tag":"DUSTGRAIN","name":"Dustgrain","spawnChance":0.3,"recipe":[{"item":"WHEET","count":2}]}]}""";

        var load = () => GreenhouseCatalog.Load(json);

        load.Should().Throw<InvalidDataException>().WithMessage("*DUSTGRAIN*WHEET*");
    }

    [Test]
    public void MenuSamples_AgreeWithTheDataFile()
    {
        // every analyzed mutation of the real "All Mutations" samples: same stages, size and drops (amount and crop name) as the data file
        var catalog = GreenhouseCatalog.Embedded;
        var menu = new[] { ("greenhouseAllMutations1", 0), ("greenhouseAllMutations2", 0) }
            .SelectMany(s => ComposterParserTests.Sample(s.Item1, s.Item2)).Where(i => i?.Tag != null && i.Description.StartsWith("Mutation Crop")).ToList();

        menu.Should().HaveCount(40);
        foreach (var item in menu)
        {
            var mutation = catalog.ByTag(item.Tag);
            var lore = MenuTitleNormalizer.StripColors(item.Description);
            mutation.Should().NotBeNull(item.Tag);
            lore.Should().Contain($"Growth Stages: {mutation.Stages}\n", item.Tag);
            lore.Should().Contain($"Size: {mutation.Size}x{mutation.Size}", item.Tag);
            mutation.Drops.ForEach(d => lore.Should().Contain($"{d.Amount}x {catalog.Crop(d.Item).Name}", item.Tag));
        }
    }

    [Test]
    public void BigMutations_AreTwoOrThreeSlotsWide()
    {
        var catalog = GreenhouseCatalog.Embedded;

        catalog.Mutations.Where(m => m.Size == 2).Select(m => m.Tag).Should().BeEquivalentTo("NOCTILUME", "PLANTBOY_ADVANCE", "GLASSCORN");
        catalog.Mutations.Where(m => m.Size == 3).Select(m => m.Tag).Should().BeEquivalentTo("SNOOZLING", "GODSEED");
    }

    [Test]
    public void StagesToHarvest_FollowsTheHarvestStage()
    {
        var catalog = GreenhouseCatalog.Embedded;

        catalog.ByTag("DUSTGRAIN").StagesToHarvest.Should().Be(0, "instant mutations are harvestable as soon as they spawned");
        catalog.ByTag("MAGIC_JELLYBEAN").StagesToHarvest.Should().Be(12, "harvestable from stage 12 of 120");
        catalog.ByTag("DEVOURER").StagesToHarvest.Should().Be(16);
    }

    [Test]
    public void MutationsWithoutAPlainRecipe_AreNotAdvisable()
    {
        GreenhouseCatalog.Embedded.Mutations.Where(m => !m.Advise).Select(m => m.Tag).Should().BeEquivalentTo("JERRYFLOWER", "SHELLFRUIT", "GODSEED");
    }

    [Test]
    public void NpcPricesAndEnchantedTags_AreTheVerifiedOnes()
    {
        var catalog = GreenhouseCatalog.Embedded;

        catalog.Crop("WHEAT").NpcPrice.Should().Be(2.5);
        catalog.Crop("MELON").NpcPrice.Should().Be(0.5);
        catalog.Crop("COCOA_BEANS").NpcPrice.Should().Be(1);
        catalog.BaseCrops.Where(c => c.Stages != null).Should().OnlyContain(c => c.NpcPrice > 0 && c.EnchantedTag != null);
        catalog.Provenance["npcPrice"].Should().Contain("2026-12-02");
    }

    [Test]
    public void Fermento_IsBoughtNotGrown_AndBlocksCountPlants()
    {
        var catalog = GreenhouseCatalog.Embedded;

        catalog.Crop("FERMENTO").IsBought.Should().BeTrue();
        catalog.Crop("WHEAT").IsBought.Should().BeFalse();
        catalog.ByTag("PUFFERCLOUD").Recipe.Single(i => i.Item == "SNOOZLING").PlantCount.Should().Be(1);
        catalog.ByTag("DUSTGRAIN").Recipe.Single().PlantCount.Should().Be(2);
    }

    private static string Catalog(string recipeEntry, int bigSize = 2)
        => $$"""
            {"baseCrops":[{"id":"WHEAT","name":"Wheat","bazaarTag":"WHEAT","stages":8}],
             "mutations":[
              {"tag":"BIG","name":"Big","size":{{bigSize}},"spawnChance":0.3,"recipe":[{"item":"WHEAT","count":2}]},
              {"tag":"CHILD","name":"Child","spawnChance":0.3,"recipe":[{{recipeEntry}}]}]}
            """;

    [TestCase("""{"item":"BIG","count":2,"plants":0}""")]
    [TestCase("""{"item":"BIG","count":2,"plants":-1}""")]
    [TestCase("""{"item":"BIG","count":2}""")]
    public void InvalidPlants_FailTheLoad(string entry)
    {
        var load = () => GreenhouseCatalog.Load(Catalog(entry));

        load.Should().Throw<InvalidDataException>().WithMessage("*CHILD*BIG*plants*");
    }

    [Test]
    public void ValidPlants_AndOneSlotParentsWithoutThem_Load()
    {
        GreenhouseCatalog.Load(Catalog("""{"item":"BIG","count":2,"plants":1}""")).Mutations.Should().HaveCount(2);
        GreenhouseCatalog.Load(Catalog("""{"item":"BIG","count":2}""", bigSize: 1)).Mutations.Should().HaveCount(2);
    }
}
