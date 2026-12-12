using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Task tracking precision items from docs/tasks/meta-audit-2026-12.md: Moonglade woodcutting, Crystal Hollows and Bayou
/// fishing, the Fishing Festival seed, Flare and Thyst.
/// </summary>
public class TaskPrecisionTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly TaskClassifier Classifier = new(Registry);
    private static MethodTask Task(string name) => (MethodTask)Registry.GetByName(name);
    private static string NameAt(string zone, Dictionary<string, int> items) => Classifier.Classify(zone, items, 10, prices: Prices)?.TaskName;

    // classifier weights need prices, otherwise every tie falls through to the task name
    private static readonly Dictionary<string, double> Prices = new()
    {
        ["FIG_LOG"] = 5, ["ENCHANTED_FIG_LOG"] = 3_000, ["ENCHANTED_MANGROVE_LOG"] = 3_000, ["VINESAP"] = 1_300,
        ["SHARD_INVISIBUG"] = 20_000, ["SHARD_MUDWORM"] = 20_000, ["SHARD_BIRRIES"] = 20_000, ["SHARD_CORALOT"] = 20_000,
        ["SHARD_DREADWING"] = 20_000, ["SHARD_FLARE"] = 20_000, ["SHARD_ABYSSAL_MINER"] = 30_000, ["SHARD_SEA_WITCH"] = 30_000,
        ["RAW_FISH"] = 5, ["SOUL_FRAGMENT"] = 1_000_000, ["DEEP_SEA_ORB"] = 10_000_000, ["PURPLE_CANDY"] = 100_000,
        ["SHARD_THYST"] = 20_000, ["FLAWED_AMETHYST_GEM"] = 500, ["INK_SPLAT"] = 24_000, ["BROKEN_RADAR"] = 700_000, ["CHUM"] = 100
    };

    // ── Moonglade woodcutting yields to foraging ──

    [TestCase("SHARD_INVISIBUG", "Invisibug (Hunting)")]
    [TestCase("SHARD_MUDWORM", "Mudworm (Hunting)")]
    [TestCase("SHARD_BIRRIES", "Birries (Hunting)")]
    [TestCase("SHARD_CORALOT", "Coralot")]
    [TestCase("SHARD_DREADWING", "Dreadwing")]
    public void MoongladeShardsOnly_StayInTheHunt(string shard, string expected)
        => NameAt("Moonglade Marsh", new() { [shard] = 30, ["FIG_LOG"] = 5 }).Should().Be(expected);

    [TestCase("SHARD_INVISIBUG")]
    [TestCase("SHARD_MUDWORM")]
    [TestCase("SHARD_BIRRIES")]
    [TestCase("SHARD_CORALOT")]
    [TestCase("SHARD_DREADWING")]
    public void LogHeavyMoongladePeriodWithAFewShards_IsFigForaging(string shard)
        => NameAt("Moonglade Marsh", new() { [shard] = 2, ["ENCHANTED_FIG_LOG"] = 300, ["FIG_LOG"] = 400 }).Should().Be("Fig Foraging");

    [Test]
    public void MangroveHeavyPeriodWithAShard_IsMangroveForaging()
        => NameAt("Murkwater Loch", new() { ["SHARD_INVISIBUG"] = 2, ["ENCHANTED_MANGROVE_LOG"] = 200, ["VINESAP"] = 80 }).Should().Be("Mangrove Foraging");

    [TestCase("TENDER_WOOD", 100)]
    [TestCase("VINESAP", 50)]
    public void TreeLootAloneMakesAPeriodBulk(string tag, int count)
        => MoongladeWoodcutting.Rule.IsBulk(new() { [tag] = count }, 10).Should().BeTrue();

    [TestCase("FIGSTONE", 3)]
    [TestCase("MANGCORE", 1)]
    public void ARareTreeDrop_AloneDoesNotMakeAPeriodBulk(string tag, int count)
        => MoongladeWoodcutting.Rule.IsBulk(new() { [tag] = count }, 10).Should().BeFalse();

    [Test]
    public void InvisibugPeriodWithOneMangcore_StaysInvisibug()
        => NameAt("Murkwater Loch", new() { ["SHARD_INVISIBUG"] = 30, ["MANGCORE"] = 1 }).Should().Be("Invisibug (Hunting)");

    [Test]
    public void ASmallTreeSideDrop_IsNotBulk()
        => MoongladeWoodcutting.Rule.IsBulk(new() { ["TENDER_WOOD"] = 5, ["FIGSTONE"] = 0, ["SHARD_DREADWING"] = 4 }, 10).Should().BeFalse();

    // ── Crystal Hollows fishing ──

    [Test]
    public void CrystalHollowsJungleFishingWithShards_IsTheCrystalHollowsTask()
        => NameAt("Jungle", new() { ["RAW_FISH"] = 120, ["SHARD_ABYSSAL_MINER"] = 3 }).Should().Be("Crystal Hollows Fishing (Hunting)");

    [Test]
    public void HubWaterFishingWithShards_StaysWaterFishingHunting()
        => NameAt("Village", new() { ["RAW_FISH"] = 120, ["SHARD_SEA_WITCH"] = 3 }).Should().Be("Water Fishing (Hunting)");

    [Test]
    public void HubWaterFishingWithoutShards_StaysWaterFishing()
        => NameAt("Village", new() { ["RAW_FISH"] = 120 }).Should().Be("Water Fishing");

    [TestCase("Water Fishing")]
    [TestCase("Water Fishing (Hunting)")]
    public void WaterTasks_NoLongerListCrystalHollows(string name)
    {
        var task = Task(name);

        task.GetDetectionSignature().Locations.Should().NotContain("Crystal Hollows");
        SkyblockZones.Matches(task.GetDetectionSignature().Locations, "Jungle", task.GetDetectionSignature().ExcludedZones).Should().BeFalse();
    }

    [Test]
    public void CrystalHollowsFishing_DeclaresEveryShard()
        => Task("Crystal Hollows Fishing (Hunting)").DeclaresDrop("SHARD_SOME_NEW_CREATURE").Should().BeTrue();

    [Test]
    public void CrystalHollowsFishing_DoesNotDeclareOtherItems()
        => Task("Crystal Hollows Fishing (Hunting)").DeclaresDrop("DIAMOND").Should().BeFalse();

    [Test]
    public void GoblinHoldoutShardFishing_IsNotTheCrystalHollowsTask()
        => NameAt("Goblin Holdout", new() { ["RAW_FISH"] = 120, ["SHARD_ABYSSAL_MINER"] = 3 }).Should().NotBe("Crystal Hollows Fishing (Hunting)");

    // ── Festival fishing seed ──

    [Test]
    public void FestivalFormula_ContainsSharkLoot()
    {
        var tags = Task("Festival Fishing").FormulaDropsAt(null).Select(d => d.ItemTag).ToList();

        tags.Should().Contain(["SHARK_FIN", "NURSE_SHARK_TOOTH", "BLUE_SHARK_TOOTH", "TIGER_SHARK_TOOTH", "GREAT_WHITE_SHARK_TOOTH"]);
    }

    [Test]
    public void FestivalFormula_IsWorthSomethingWithSharkPrices()
    {
        var prices = new Dictionary<string, double> { ["SHARK_FIN"] = 100, ["GREAT_WHITE_SHARK_TOOTH"] = 5_000_000 };

        TaskEstimator.FormulaRate(Task("Festival Fishing"), prices).Should().BeGreaterThan(1_000_000);
    }

    // ── Spooky fishing at Backwater Bayou ──

    [Test]
    public void SpookyBayouPeriod_IsTheBayouSpookyTask()
        => NameAt("Backwater Bayou", new() { ["RAW_FISH"] = 100, ["SOUL_FRAGMENT"] = 2, ["PURPLE_CANDY"] = 30 }).Should().Be("Spooky Fishing (Backwater Bayou)");

    [Test]
    public void SpookyBayouHotspotPeriod_IsMeasuredInTheBayouTask()
        => NameAt("Backwater Bayou", new() { ["RAW_FISH"] = 100, ["DEEP_SEA_ORB"] = 1, ["INK_SPLAT"] = 2, ["BROKEN_RADAR"] = 1 })
            .Should().Be("Spooky Fishing (Backwater Bayou)");

    [Test]
    public void SpookyHubPeriod_IsStillSpookyFishing()
        => NameAt("Village", new() { ["RAW_FISH"] = 100, ["SOUL_FRAGMENT"] = 2 }).Should().Be("Spooky Fishing");

    [Test]
    public void PlainBayouHotspotPeriod_IsStillBayouHotspotFishing()
        => NameAt("Backwater Bayou", new() { ["RAW_FISH"] = 100, ["INK_SPLAT"] = 2, ["CHUM"] = 3 }).Should().Be("Bayou Hotspot Fishing");

    [Test]
    public void SpookyBayouTask_IsGatedOnTheSpookyEvent()
        => Task("Spooky Fishing (Backwater Bayou)").RequiredEvent.Should().BeSameAs(SkyblockEvents.SpookyFestival);

    // ── Flare ──

    [Test]
    public void FlareShardInTheMagmaChamber_IsFlareHunting()
        => NameAt("Magma Chamber", new() { ["SHARD_FLARE"] = 2 }).Should().Be("Flare (Hunting)");

    [TestCase("Blazing Volcano")]
    [TestCase("Burning Desert")]
    public void FlareShardElsewhereOnTheCrimsonIsle_IsNotFlareHunting(string zone)
        => NameAt(zone, new() { ["SHARD_FLARE"] = 2 }).Should().NotBe("Flare (Hunting)");

    [Test]
    public void FlareFormula_UsesTheLiveShardRate()
        => Task("Flare (Hunting)").FormulaDropsAt(null).Single(d => d.ItemTag == "SHARD_FLARE").RatePerHour.Should().BeApproximately(49, 1);

    // ── Thyst ──

    [Test]
    public void ThystFormula_UsesTheLiveShardRate()
        => Task("Thyst (Hunting)").FormulaDropsAt(null).Single(d => d.ItemTag == "SHARD_THYST").RatePerHour.Should().BeApproximately(39, 1);

    [Test]
    public void JunglePeriodWhereGemsOutvalueTheShards_IsThystHunting()
        => NameAt("Jungle", new() { ["SHARD_THYST"] = 3, ["FLAWED_AMETHYST_GEM"] = 400 }).Should().Be("Thyst (Hunting)");

    [Test]
    public void JunglePeriodWithOneShard_StaysThystMining()
        => NameAt("Jungle", new() { ["SHARD_THYST"] = 1, ["FLAWED_AMETHYST_GEM"] = 400 }).Should().Be("Thyst Mining");

    [TestCase(1, false)]
    [TestCase(2, true)]
    [TestCase(8, true)]
    public void ThystShardVolume_DecidesTheHandoffFromMining(int shards, bool handedOff)
        => ThystHuntingTask.ShardBulk.IsBulk(new() { ["SHARD_THYST"] = shards }, 10).Should().Be(handedOff);
}
