using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class MinionDataTests
{
    [Test]
    public void EveryMinionProductTag_IsInDetectionItems()
    {
        // "Reflects the minion command's numbers" guarantee: MinionCollectionTask must never miss a
        // tag the minion command itself already knows about.
        MinionData.Minions.Should().NotBeEmpty("the embedded minion_data.json must load");
        foreach (var minion in MinionData.Minions)
        foreach (var product in minion.Products ?? [])
        {
            MinionData.DetectionItems.Should().Contain(product.Tag,
                $"{minion.Name}'s product {product.Tag} must be tracked");
        }
    }

    [Test]
    public void InfernoMinionMainProduct_IsDetected()
    {
        MinionData.ForType("INFERNO")!.Products.Select(p => p.Tag).Should().Equal("CRUDE_GABAGOOL");
        MinionData.DetectionItems.Should().Contain("INFERNO_APEX");
        new TaskClassifier(new TaskRegistry())
            .Classify("Your Island", new() { ["CRUDE_GABAGOOL"] = 628, ["VERY_CRUDE_GABAGOOL"] = 544 }, 10)
            ?.TaskName.Should().Be("Minion Collection");
    }

    [Test]
    public void DetectionItems_IncludesCompactedForms()
    {
        MinionData.ProductTags.Should().Contain("SLIME_BALL");
        MinionData.DetectionItems.Should().Contain("ENCHANTED_SLIME_BALL");
        MinionData.DetectionItems.Should().Contain("ENCHANTED_SLIME_BLOCK");
        MinionData.DetectionItems.Should().Contain(["ENCHANTED_EGG", "ENCHANTED_FLINT", "ENCHANTED_SULPHUR",
            "ENCHANTED_DANDELION", "ENCHANTED_POPPY", "ENCHANTED_LUSH_BERBERIS", "ENCHANTED_SULPHUR_CUBE",
            "HYPERGOLIC_IONIZED_CERAMICS", "COPPER_BLOCK", "SOULFLOW", "ABSOLUTE_ENDER_PEARL", "OMEGA_EGG",
            "WHIPPED_MAGMA_CREAM", "POLISHED_PUMPKIN", "ENCHANTED_GLASS", "ENCHANTED_CLAY_BLOCK",
            "ENCHANTED_COOKIE", "HEMOGLASS", "ENCHANTED_PRISMARINE_CRYSTALS", "ENCHANTED_PRISMARINE_SHARD",
            "BOX_OF_SEEDS", "ENCHANTED_HAY_BALE", "FRENCH_FRIES", "TARANTULA_WEB", "WOLF_TOOTH"]);
    }

    /// <summary>
    /// Kept byte-identical to the minion command's own source of truth so MinionCollectionTask never
    /// silently drifts from what /cofl minion (or the equivalent) reports. Ignored when the sibling
    /// repo checkout isn't present (e.g. CI without the full collection checked out).
    /// </summary>
    [Test]
    public void EmbeddedMinionData_IsByteIdenticalToSkyBackendForFrontendCopy()
    {
        var siblingPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "SkyBackendForFrontend", "Services", "minion_data.json"));
        if (!File.Exists(siblingPath))
        {
            Assert.Ignore($"sibling repo copy not found at {siblingPath} - skip when SkyBackendForFrontend isn't checked out alongside this repo");
            return;
        }

        var embeddedPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "Services", "Tasks", "minion_data.json"));
        if (!File.Exists(embeddedPath))
        {
            Assert.Ignore($"local copy not found at {embeddedPath}");
            return;
        }

        var embeddedBytes = File.ReadAllBytes(embeddedPath);
        var siblingBytes = File.ReadAllBytes(siblingPath);
        embeddedBytes.Should().Equal(siblingBytes, "Services/Tasks/minion_data.json must be an exact copy of the minion command's source data");
    }

    /// <summary>
    /// Every mapped enchanted/compacted tag must be a real item - verified against
    /// NotEnoughUpdates-REPO/items/&lt;TAG&gt;.json (the same repo TaskCatalog's research verdicts were
    /// checked against). Ignored when that repo isn't checked out alongside this one.
    /// </summary>
    [Test]
    public void ProductionVerifiedCompactedForms_AreDetected()
    {
        // regression: these were dropped because the NEU repo lacks them, but production periods
        // report them (wheat/sunflower minions with a compactor) - they must classify as minion output
        new MinionCollectionTask().GetDetectionSignature().DetectionItems
            .Should().Contain(["ENCHANTED_WHEAT", "ENCHANTED_SUNFLOWER"]);
    }

    [Test]
    public void EveryMappedEnchantedTag_ExistsAsANotEnoughUpdatesItem()
    {
        var itemsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "NotEnoughUpdates-REPO", "items"));
        if (!Directory.Exists(itemsDir))
        {
            Assert.Ignore($"NotEnoughUpdates-REPO/items not found at {itemsDir} - skip when that repo isn't checked out alongside this one");
            return;
        }

        var missing = EnchantedForms.MapForTest.Values.SelectMany(v => v).Distinct()
            .Where(tag => !EnchantedForms.ProductionVerified.Contains(tag))
            .Where(tag => !File.Exists(Path.Combine(itemsDir, tag + ".json")))
            .ToList();

        missing.Should().BeEmpty("every enchanted form mapped in EnchantedForms must be a real, verified item id");
    }

    [Test]
    public void EveryMinionOfTheDataFile_HasAGeneratorType_AndEveryMappingFindsItsMinion()
    {
        var mapped = MinionData.NamesByGeneratorType.Values.ToList();

        MinionData.Minions.Select(m => m.Name).Should().BeEquivalentTo(mapped);
        foreach (var type in MinionData.NamesByGeneratorType.Keys)
            MinionData.ForType(type)!.Name.Should().Be(MinionData.NamesByGeneratorType[type]);
    }

    /// <summary>Pins the type to name mapping taken from the displayname of NEU's <c>*_GENERATOR_1.json</c> items.</summary>
    [TestCase("REDSTONE", "Redstone Minion")]
    [TestCase("ENDER_STONE", "End Stone Minion")]
    [TestCase("NETHER_WARTS", "Nether Wart Minion")]
    [TestCase("CAVESPIDER", "Cave Spider Minion")]
    [TestCase("COCOA", "Cocoa Beans Minion")]
    [TestCase("SUGAR_CANE", "Sugar Cane Minion")]
    [TestCase("MAGMA_CUBE", "Magma Cube Minion")]
    [TestCase("DARK_OAK", "Dark Oak Minion")]
    [TestCase("RED_SAND", "Red Sand Minion")]
    [TestCase("HARD_STONE", "Hard Stone Minion")]
    [TestCase("INFERNO", "Inferno Minion")]
    [TestCase("LILY_PAD", "Lily Pad Minion")]
    [TestCase("COD", "Cod Minion")]
    [TestCase("FISHING", "Cod Minion")]
    [TestCase("COPPER", "Copper Minion")]
    [TestCase("PUFFERFISH", "Pufferfish Minion")]
    [TestCase("SALMON", "Salmon Minion")]
    [TestCase("SPONGE", "Sponge Minion")]
    [TestCase("SQUID", "Squid Minion")]
    [TestCase("SVEN", "Sven Minion")]
    [TestCase("TROPICAL_FISH", "Tropical Fish Minion")]
    [TestCase("redstone", "Redstone Minion")]
    public void ForType_FindsTheMinionByItsGeneratorType(string type, string name)
        => MinionData.ForType(type)!.Name.Should().Be(name);

    [Test]
    public void ForType_IsNullForUnknownOrNullType()
    {
        MinionData.ForType("NOT_A_MINION").Should().BeNull();
        MinionData.ForType(null).Should().BeNull();
    }

    [Test]
    public void Redstone_TierDelayAndStorage_AreRead()
    {
        var redstone = MinionData.ForType("REDSTONE")!;

        redstone.TierDelay.Should().HaveCount(12);
        redstone.TierDelay[8].Should().Be(21, "tier IX base delay: 21 s / 1.25 (Enchanted Lava Bucket) = the 16.8 s of the real lore");
        redstone.TierDelay[5].Should().Be(25, "the real VI lore without fuel shows 25 s");
        redstone.Storage[5].Should().Be(576);
        redstone.Storage[8].Should().Be(768);
        redstone.Products[0].PerTime.Should().Be(4.5);
    }

    [Test]
    public void EveryMinion_HasATierDelayAndStoragePerTier_AndDelaysNeverGrow()
    {
        foreach (var minion in MinionData.Minions)
        {
            minion.TierDelay.Should().NotBeEmpty(minion.Name);
            minion.Storage.Should().HaveCount(minion.TierDelay.Count, minion.Name);
            minion.TierDelay.Should().BeInDescendingOrder(minion.Name);
        }
    }

    /// <summary>The mapping equals the displaynames of NEU's tier 1 generator items (NotEnoughUpdates-REPO next to this repo; ignored without it).</summary>
    [Test]
    public void NamesByGeneratorType_MatchesTheNeuGeneratorItems()
    {
        var itemsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "NotEnoughUpdates-REPO", "items"));
        if (!Directory.Exists(itemsDir))
        {
            Assert.Ignore($"NotEnoughUpdates-REPO/items not found at {itemsDir}");
            return;
        }
        var neu = Directory.GetFiles(itemsDir, "*_GENERATOR_1.json").ToDictionary(
            f => Path.GetFileNameWithoutExtension(f)[..^"_GENERATOR_1".Length],
            f => System.Text.RegularExpressions.Regex.Replace(
                System.Text.Json.JsonDocument.Parse(File.ReadAllText(f)).RootElement.GetProperty("displayname").GetString()!, "§.| I$", ""));

        foreach (var (type, name) in neu.Where(item => MinionData.NamesByGeneratorType.ContainsKey(item.Key)))
            MinionData.NamesByGeneratorType[type].Should().Be(name);
    }
}
