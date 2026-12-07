using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Regression tests for the 2026-09-28 fishing evidence fix (section A of the production log
/// analysis): location-only fishing tasks used to act as catch-alls for whole islands, absorbing
/// Hub purchases, slayer drops, farming, hard-stone/powder mining and wolf slayer that happened to
/// occur in the same zones. Every non-dedicated fishing task now requires <see cref="FishingEvidence"/>
/// (or WORM_MEMBRANE for the Water Worm tasks, or the Lava set for Crimson fishing).
/// </summary>
public class FishingTasksTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly TaskClassifier Classifier = new(Registry);

    [Test]
    public void FlamingWormFormula_UsesTheCurrentDropTableAndFishingRequirement()
    {
        var task = new FlamingWormFishingTask();
        var prices = new Dictionary<string, double>
        {
            ["WORM_MEMBRANE"] = 22_472, ["ROUGH_SAPPHIRE_GEM"] = 2.66, ["ETERNAL_FLAME_RING"] = 29_400
        };

        TaskEstimator.FormulaRate(task, prices).Should().BeApproximately(5_933_280, 1);
        task.AllRequirements.Select(r => r.Label).Should().Contain(["Fishing 19", "Heart of the Mountain 4"]);
        task.EffectiveWarpCommandForTest.Should().Be("/warp crystals");
        task.ObservedCostItemsForTest.Should().Contain(["FISH_BAIT", "WORM_BAIT", "SPIKED_BAIT"]);
    }

    private static void ClassifiesToNoFishingTask(string location, Dictionary<string, int> items)
    {
        var result = Classifier.Classify(location, items, 10);
        (result == null || !result.TaskName.Contains("Fishing"))
            .Should().BeTrue($"expected no fishing task, got {result?.TaskName ?? "null"}");
    }

    // ── Negative cases: real production periods that used to be swallowed by location-only fishing tasks ──

    [Test]
    public void HubAuctionHouseSpringBootsPurchase_DoesNotClassifyAsFishing()
        => ClassifiesToNoFishingTask("Auction House", new() { { "SPRING_BOOTS", 6 } });

    [Test]
    public void BazaarAlleyMutantNetherStalkPurchase_DoesNotClassifyAsFishing()
        => ClassifiesToNoFishingTask("Bazaar Alley", new() { { "MUTANT_NETHER_STALK", 2539 } });

    [Test]
    public void CryptsZombieSlayerDrops_DoNotClassifyAsFishing()
        => ClassifiesToNoFishingTask("Crypts", new() { { "ROTTEN_FLESH", 43 }, { "REVENANT_FLESH", 126 }, { "GOLD_INGOT", 89 } });

    [Test]
    public void SoulCaveWolfSlayerDrops_DoNotClassifyAsFishing()
        => ClassifiesToNoFishingTask("Soul Cave", new() { { "WOLF_TOOTH", 257 }, { "BONE", 36 }, { "LOG", 11 } });

    [Test]
    public void MinesOfDivanHardStoneMining_DoesNotClassifyAsFishing()
        => ClassifiesToNoFishingTask("Mines of Divan", new() { { "HARD_STONE", 263 }, { "ENCHANTED_HARD_STONE", 5 }, { "ENCHANTED_GOLD", 1493 } });

    [Test]
    public void CourtyardMageOutlawDrops_DoNotClassifyAsFishing()
        => ClassifiesToNoFishingTask("Courtyard", new() { { "GLOWSTONE_DUST", 30 }, { "SPELL_POWDER", 1 }, { "COAL", 30 } });

    [Test]
    public void BazaarAlleyShardPurchase_DoesNotClassifyAsFishing()
        => ClassifiesToNoFishingTask("Bazaar Alley", new() { { "SHARD_MINER_ZOMBIE", 81 }, { "SHARD_COD", 5 } });

    // ── Positive cases: real fishing must still classify correctly ──

    [Test]
    public void VillageWithRawFish_ClassifiesToWaterFishing()
    {
        var items = new Dictionary<string, int> { { "RAW_FISH", 40 }, { "RAW_FISH:1", 12 }, { "CLAY_BALL", 9 } };
        var result = Classifier.Classify("Village", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Water Fishing");
    }

    [Test]
    public void StrongholdWithMagmaFishAndTrophyFish_ClassifiesToCrimsonFishing()
    {
        var items = new Dictionary<string, int> { { "MAGMA_FISH", 6 }, { "BLOBFISH_BRONZE", 6 }, { "LAVA_HORSE_BRONZE", 2 }, { "MOOGMA_PELT", 1 } };
        var result = Classifier.Classify("Stronghold", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Crimson Fishing");
    }

    [Test]
    public void GoblinHoldoutWithWormMembrane_ClassifiesToWaterWormTask()
    {
        var items = new Dictionary<string, int> { { "WORM_MEMBRANE", 2 }, { "ROUGH_AMBER_GEM", 30 }, { "RAW_FISH", 5 } };
        var result = Classifier.Classify("Goblin Holdout", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Water Worm Fishing");
    }

    [Test]
    public void GoblinHoldoutHardStoneMining_DoesNotClassifyAsWaterWormFishing()
    {
        // Water Worm Fishing used to be island-wide ("Crystal Hollows") and swallowed hard-stone/
        // powder mining periods - it is now restricted to the Goblin Holdout zone AND requires
        // WORM_MEMBRANE or Water evidence, neither of which a pure mining period has.
        var items = new Dictionary<string, int> { { "HARD_STONE", 300 }, { "ENCHANTED_GOLD", 40 } };
        var result = Classifier.Classify("Goblin Holdout", items, 10);
        (result == null || result.TaskName != "Water Worm Fishing").Should().BeTrue();
    }

    [Test]
    public void ThePark_WaterFishingWinsTieOverSpookyFishing()
    {
        // Both require the same Water evidence and share "The Park" - Spooky Fishing has a lower
        // Priority so plain Water Fishing wins whenever the classifier cannot tell whether the
        // Spooky Festival is actually running.
        var items = new Dictionary<string, int> { { "RAW_FISH", 40 } };
        var result = Classifier.Classify("The Park", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Water Fishing");
    }

    [Test]
    public void HubFestivalPeriodWithShardsAndAWerewolfSkin_IsSpookyFishing()
        => Classifier.Classify("Hub", new() { { "RAW_FISH", 100 }, { "SHARD_STRIDER_SURFER", 2 }, { "WEREWOLF_SKIN", 3 } }, 10)!
            .TaskName.Should().Be("Spooky Fishing");

    [Test]
    public void HubPeriodWithShardsAndOnlyCandy_IsWaterFishingHunting()
        => Classifier.Classify("Hub", new() { { "RAW_FISH", 100 }, { "SHARD_STRIDER_SURFER", 2 }, { "GREEN_CANDY", 4 } }, 10)!
            .TaskName.Should().Be("Water Fishing (Hunting)");

    [Test]
    public void HubPeriodWithShardsAndNoSpookyDrop_IsWaterFishingHunting()
        => Classifier.Classify("Hub", new() { { "RAW_FISH", 100 }, { "SHARD_STRIDER_SURFER", 2 } }, 10)!
            .TaskName.Should().Be("Water Fishing (Hunting)");

    [Test]
    public void CrimsonFishing_LavaEvidenceCoversGeneratedTrophyFishTags()
    {
        // Spot check a couple of the 72 generated SPECIES_TIER tags to guard the generation logic itself.
        FishingEvidence.Lava.Should().Contain("VOLCANIC_STONEFISH_DIAMOND");
        FishingEvidence.Lava.Should().Contain("SLUGFISH_SILVER");
        FishingEvidence.Lava.Should().HaveCount(12 + 18 * 4, "12 base lava drops + 18 species * 4 tiers of Trophy Fish");
    }

    [Test]
    public void LoneMagmaLordFragmentAtStronghold_ClassifiesToCrimsonFishing()
    {
        // Lord Jawbus drop; the non-hunting variant (ExcludeShardItems) is right for a fragment without shards
        Classifier.Classify("Stronghold", new() { { "MAGMA_LORD_FRAGMENT", 1 } }, 10)!.TaskName.Should().Be("Crimson Fishing");
    }

    [Test]
    public void LoneFlashBookAtCrimsonFields_ClassifiesToCrimsonFishing()
    {
        Classifier.Classify("Crimson Fields", new() { { "ENCHANTMENT_ULTIMATE_FLASH_1", 1 } }, 10)!.TaskName.Should().Be("Crimson Fishing");
    }

    [Test]
    public void LonePrimordialShardAtBurningDesert_ClassifiesToTarantulaSlayerCrimsonIsle()
    {
        Classifier.Classify("Burning Desert", new() { { "SHARD_PRIMORDIAL", 1 } }, 10)!.TaskName.Should().Be("Tarantula Slayer (Crimson Isle)");
    }

    [Test]
    public void MatriarchPearlsAtMagmaChamber_ClassifiesToHeavyPearls()
    {
        Classifier.Classify("Magma Chamber", new() { { "HEAVY_PEARL", 3 } }, 10)!.TaskName.Should().Be("Heavy Pearls");
    }

    [Test]
    public void MagmaChamberLavaFishingWithoutPearls_StillClassifiesToCrimsonFishing()
    {
        var items = new Dictionary<string, int> { { "MAGMA_FISH", 6 }, { "BLOBFISH_BRONZE", 6 }, { "MOOGMA_PELT", 1 } };
        Classifier.Classify("Magma Chamber", items, 10)!.TaskName.Should().Be("Crimson Fishing");
    }

    [Test]
    public void TorrhusFishing_RecognizesLootBesideLogsAndKeepsTreeGiftsWithForaging()
    {
        var prices = new Dictionary<string, double> { ["ENCHANTED_HELIX_LOG"] = 3_294, ["SEA_BRINE"] = 701 };
        var items = new Dictionary<string, int> { ["ENCHANTED_HELIX_LOG"] = 60, ["SEA_BRINE"] = 1 };
        Classifier.Classify("Torrhus Springs", items, 10, prices: prices)!.TaskName.Should().Be("Torrhus Fishing");
        (Classifier.Classify("Critter Safari", items, 10, prices: prices)?.TaskName).Should().NotBe("Torrhus Fishing");
        items["SHARD_PUCK"] = 1;
        Classifier.Classify("Torrhus Springs", items, 10, prices: prices)!.TaskName.Should().Be("Helix Foraging");
    }

    [Test]
    public void TorrhusFishing_FormulaPricesTheCatchAndChargesBait()
    {
        var task = new TorrhusFishingTask();
        var prices = new Dictionary<string, double>
        {
            ["HELIX_LOG"] = 18, ["RUBY_VEILSHROOM"] = 85, ["ENCHANTED_HELIX_LOG"] = 3294,
            ["ENCHANTED_RUBY_VEILSHROOM"] = 25_402, ["SUBLIME_SILK"] = 128_595, ["WATER_HYACINTH"] = 1_818_470,
            ["ISOPOD_HUSK"] = 5_900_000, ["DISTANT_ECHO"] = 3_886_682, ["SEA_BRINE"] = 701, ["FISH_BAIT"] = 100
        };
        var rate = TaskEstimator.FormulaRate(task, prices);
        rate.Should().BeInRange(700_000, 900_000);
        prices["FISH_BAIT"] = 200;
        TaskEstimator.FormulaRate(task, prices).Should().BeApproximately(rate - 20_000, 1);
        task.EffectiveWarpCommandForTest.Should().Be("/warp torrhus");
    }

    [Test]
    public void MoongladeRodFishing_RecognizesNessieLootAndCreditsMangroveLogsBesideSeaCreatureShards()
    {
        var prices = new Dictionary<string, double> { ["ENCHANTED_MANGROVE_LOG"] = 2_539, ["SHARD_WETWING"] = 4_579 };
        Classifier.Classify("Driptoad Delve", new() { ["MOUND_OF_SEAGRASS"] = 1 }, 10, prices: prices)!
            .TaskName.Should().Be("Galatea Fishing");
        var items = new Dictionary<string, int> { ["ENCHANTED_MANGROVE_LOG"] = 50, ["SHARD_WETWING"] = 5 };
        Classifier.Classify("Driptoad Delve", items, 10, prices: prices)!.TaskName.Should().Be("Moonglade Sea Creatures (Hunting)");
        items.Remove("SHARD_WETWING");
        Classifier.Classify("Driptoad Delve", items, 10, prices: prices)!.TaskName.Should().Be("Mangrove Foraging");
    }

    [TestCase("FRIED_FEATHER")]
    [TestCase("SCORCHED_CRAB_STICK")]
    [TestCase("SEARED_ESCARGOT")]
    [TestCase("SINGED_POWDER")]
    public void CrimsonHotspotFishing_RequiresACrimsonIslandHotspotDrop(string drop)
    {
        var items = new Dictionary<string, int> { ["MAGMA_FISH_SILVER"] = 100 };
        Classifier.Classify("Stronghold", items, 10)!.TaskName.Should().Be("Crimson Fishing");
        items["SHARD_THUNDER"] = 1;
        Classifier.Classify("Stronghold", items, 10)!.TaskName.Should().Be("Crimson Fishing (Hunting)");
        items[drop] = 1;
        Classifier.Classify("Stronghold", items, 10)!.TaskName.Should().Be("Crimson Hotspot Fishing");
        (Classifier.Classify("Village", items, 10)?.TaskName).Should().NotBe("Crimson Hotspot Fishing");
    }

    [Test]
    public void CrimsonHotspotFishing_SeparatesPurchasedLootInClassificationAndPersonalPeriods()
    {
        var prices = new Dictionary<string, double> { ["SINGED_POWDER"] = 2_000_000 };
        var purchase = new Period { ItemsCollected = new() { [PseudoItems.BAZAAR_PURCHASE] = 2_000_000, ["SINGED_POWDER"] = 1 } };
        var ordinary = new Period { ItemsCollected = new() { ["MAGMA_FISH"] = 10 } };
        var hotspot = new Period { ItemsCollected = new(purchase.ItemsCollected) { ["MAGMA_FISH"] = 10, ["CHUM"] = 4 } };
        var parameters = new TaskParams { LocationProfit = new() { ["Stronghold"] = [purchase, ordinary, hotspot] } };
        Classifier.Classify("Stronghold", purchase.ItemsCollected, 10, prices: prices)?.TaskName.Should().Be("Bazaar Purchases");
        Classifier.Classify("Stronghold", hotspot.ItemsCollected, 10, prices: prices)?.TaskName.Should().Be("Crimson Hotspot Fishing");
        new CrimsonHotspotFishingTask().FindMatchingPeriodsForAggregation(parameters).Should().Equal(hotspot);
        new CrimsonFishingTask().FindMatchingPeriodsForAggregation(parameters).Should().Equal(ordinary);
    }

    [TestCase("INK_SPLAT")]
    [TestCase("BLUE_RING")]
    [TestCase("BROKEN_RADAR")]
    public void BayouHotspotFishing_RequiresCorroboratedHotspotLootAndLeavesSpookyCatches(string drop)
    {
        var items = new Dictionary<string, int> { [drop] = 1, ["RAW_FISH"] = 10 };
        Classifier.Classify("Backwater Bayou", items, 10)?.TaskName.Should().Be("Bayou Hotspot Fishing");
        Classifier.Classify("Village", items, 10)?.TaskName.Should().Be("Water Fishing");
        items["SHARD_ALLIGATOR"] = 1;
        Classifier.Classify("Backwater Bayou", items, 10)?.TaskName.Should().Be("Bayou Hotspot Fishing");
        items["WEREWOLF_SKIN"] = 1;
        Classifier.Classify("Backwater Bayou", items, 10)?.TaskName.Should().Be("Spooky Fishing");
    }

    /// <summary>
    /// Regression: spent Spooky Bait vetoed the hotspot claim, but a session classifies only its gains, so the period and
    /// the session path disagreed. Only spooky creature loot keeps the event now, on both paths.
    /// </summary>
    [Test]
    public void BayouHotspotFishing_SpentSpookyBaitAloneKeepsTheHotspotClaimOnBothPaths()
    {
        var items = new Dictionary<string, int> { ["INK_SPLAT"] = 1, ["RAW_FISH"] = 10, ["SHARD_ALLIGATOR"] = 1, ["SPOOKY_BAIT"] = -6 };

        Classifier.Classify("Backwater Bayou", items, 10)?.TaskName.Should().Be("Bayou Hotspot Fishing");
        EmptyChumBucketsTaskTests.ClassifyAsSession(Classifier, "Backwater Bayou", items, new()).Should().Be("Bayou Hotspot Fishing");
    }

    /// <summary>
    /// Regression: any spent alternative bait zeroed the whole bait cost, so in a summed community aggregate one player's
    /// 9 Hotspot Bait dropped the 200 Whale Bait an hour (about 1.7M/h). Alternatives now count toward the observed bait.
    /// Before the top-up start any observed bait still replaces the estimate (today's waiver); from it, 160 are estimated.
    /// </summary>
    [TestCase("Moonglade Sea Creatures (Hunting)", false, 0)]
    [TestCase("Moonglade Sea Creatures (Hunting)", true, 160)]
    [TestCase("Torrhus Sea Creatures (Hunting)", false, 0)]
    [TestCase("Torrhus Sea Creatures (Hunting)", true, 160)]
    public void SeaCreatureHunting_AnotherSpentBaitCountsTowardTheBaitInsteadOfWaivingIt(string name, bool afterTopUpStart, double unobserved)
    {
        ScheduledChanges.SetNowForTest(afterTopUpStart ? ScheduledChanges.FormulaCostTopUpFrom : ScheduledChanges.FormulaCostTopUpFrom.AddDays(-1));
        try
        {
            var task = (MethodTask)Registry.GetByName(name);
            var counts = new Dictionary<string, double> { ["SHARD_NESSIE"] = 20, ["SHARD_HAGGARD"] = 55, ["WHALE_BAIT"] = -31, ["HOTSPOT_BAIT"] = -9 };
            var prices = new Dictionary<string, double> { ["WHALE_BAIT"] = 8_662, ["HOTSPOT_BAIT"] = 5_482 };

            task.ScaledFormulaCost(counts, 1, prices.GetValueOrDefault).Should().BeApproximately(unobserved * 8_662, 1e-6);
            var whale = TaskEstimator.BuildCostRows(task, counts, 3600, prices).Single(r => r.ItemTag == "WHALE_BAIT");
            whale.RatePerHour.Should().BeApproximately(-(31 + unobserved), 1e-9, "the 31 observed plus what is still estimated");
        }
        finally
        {
            ScheduledChanges.SetNowForTest(null);
        }
    }

    /// <summary>
    /// Regression: only the newly seeded fishing tasks kept spent bait, so Crimson Fishing, the Bayou and Spooky variants and
    /// the others dropped it at fold time and ranked above siblings that paid for theirs. Every fishing task keeps it now.
    /// </summary>
    [Test]
    public void EveryFishingTask_KeepsSpentBaitAsACost()
    {
        var fishing = Registry.MethodTasks.OfType<BaseFishingTask>().ToList();

        fishing.Should().HaveCountGreaterThan(15);
        foreach (var task in fishing)
            task.KeepableCostTags().Should().Contain(["FISH_BAIT", "WORM_BAIT", "CARROT_BAIT", "DARK_BAIT", "SPOOKY_BAIT"], task.GetType().Name);
        TaskPeriodFolder.FilterOwnedItems(new() { ["MAGMA_FISH"] = 40, ["HOT_BAIT"] = -20, ["ENCHANTED_COAL"] = -3 }, new CrimsonFishingTask())
            .Should().BeEquivalentTo(new Dictionary<string, int> { ["MAGMA_FISH"] = 40, ["HOT_BAIT"] = -20 });
    }

    [Test]
    public void FlamingWorm_HasNoFormulaBaitButSubtractsTheMeasuredSpend()
    {
        var task = new FlamingWormFishingTask();
        var prices = new Dictionary<string, double> { ["WORM_MEMBRANE"] = 10_000, ["WORM_BAIT"] = 500 };
        var aggregate = new BucketAggregate { WSeconds = 3600, ItemCounts = new() { ["WORM_MEMBRANE"] = 200, ["WORM_BAIT"] = -100 } };

        task.FormulaCostsForTest.Should().BeEmpty();
        TaskEstimator.RateFromAggregate(task, aggregate, prices).Should().BeApproximately(200 * 10_000 - 100 * 500, 1e-6);
    }

    /// <summary>
    /// Regression: raw Lushlilac (a 3-coin flower, the bonbons' crafting input) counted as a salt, so one spent flower waived
    /// the Exalted Bonbon cost and gained flowers were dropped as a supply of the sea-creature hunts.
    /// </summary>
    [TestCase("Moonglade Sea Creatures (Hunting)")]
    [TestCase("Torrhus Sea Creatures (Hunting)")]
    public void SeaCreatureHunting_RawLushlilacIsNoSalt(string name)
    {
        ScheduledChanges.SetNowForTest(ScheduledChanges.FormulaCostTopUpFrom.AddDays(-1));
        try
        {
            var task = (MethodTask)Registry.GetByName(name);
            var counts = new Dictionary<string, double> { ["SHARD_NESSIE"] = 20, ["WHALE_BAIT"] = -200, ["LUSHLILAC"] = -5 };
            var prices = new Dictionary<string, double> { ["EXALTED_LUSHLILAC_BONBON"] = 120_000, ["LUSHLILAC"] = 3 };

            task.ScaledFormulaCost(counts, 1, prices.GetValueOrDefault).Should().BeApproximately(120_000d / 24, 1e-6);
            task.KeepableCostTags().Should().NotContain("LUSHLILAC");
            TaskPeriodFolder.FilterOwnedItems(new() { ["SHARD_NESSIE"] = 1, ["LUSHLILAC"] = 4 }, task).Should().ContainKey("LUSHLILAC");
        }
        finally
        {
            ScheduledChanges.SetNowForTest(null);
        }
    }

    [Test]
    public void BayouHotspotFishing_SeparatesPersonalFishingFromAnIsolatedPurchase()
    {
        var purchase = new Period { ItemsCollected = new() { [PseudoItems.BAZAAR_PURCHASE] = 500_000, ["BROKEN_RADAR"] = 1 } };
        var ordinary = new Period { ItemsCollected = new() { ["RAW_FISH"] = 10, ["HALF_EATEN_MUSHROOM"] = 1 } };
        var hotspot = new Period { ItemsCollected = new(ordinary.ItemsCollected) { ["HALF_EATEN_MUSHROOM"] = 8 } };
        var parameters = new TaskParams { LocationProfit = new() { ["Backwater Bayou"] = [purchase, ordinary, hotspot] } };
        Classifier.Classify("Backwater Bayou", purchase.ItemsCollected, 10)?.TaskName.Should().NotBe("Bayou Hotspot Fishing");
        Classifier.Classify("Backwater Bayou", new() { ["HALF_EATEN_MUSHROOM"] = 8 }, 10)?.TaskName.Should().NotBe("Bayou Hotspot Fishing");
        new BayouHotspotFishingTask().FindMatchingPeriodsForAggregation(parameters).Should().Equal(hotspot);
        new BayouFishingTask().FindMatchingPeriodsForAggregation(parameters).Should().Contain(ordinary).And.NotContain(hotspot);
    }

    [Test]
    public void BayouHotspotFishing_HasAPricedSoloCatchAndBaitRate()
    {
        var task = new BayouHotspotFishingTask();
        var prices = new Dictionary<string, double>
        {
            ["HALF_EATEN_MUSHROOM"] = 660, ["INK_SACK"] = 3_770, ["INK_SPLAT"] = 27_883, ["BROKEN_RADAR"] = 561_393,
            ["BLUE_RING"] = 84_498, ["OCTOPUS_TENDRIL"] = 1_327_638, ["ALLIGATOR_SKIN"] = 229_072,
            ["TIKI_MASK"] = 117_600_000, ["FISH_BAIT"] = 140
        };
        var rate = TaskEstimator.FormulaRate(task, prices);
        rate.Should().BeInRange(600_000, 800_000);
        prices["FISH_BAIT"] += 10;
        TaskEstimator.FormulaRate(task, prices).Should().BeApproximately(rate - 2_000, 1);
        task.EffectiveWarpCommandForTest.Should().Be("/warp bayou");
    }

    [TestCase("Tranquility Sanctum", "SHARD_MOCHIBEAR", "Mochibear")]
    [TestCase("Murkwater Loch", "SHARD_MURKBAT", "Mangrove Honey Lathering")]
    [TestCase("Murkwater Loch", "TENDER_WOOD", "Fig Foraging")]
    public void MoongladeSeaCreatures_KeepDirectEvidenceOfOtherActivities(string location, string drop, string task)
    {
        var items = new Dictionary<string, int> { ["ENCHANTED_MANGROVE_LOG"] = 50, ["DIVER_FRAGMENT"] = 1, ["SHARD_SEA_EMPEROR"] = 3, [drop] = 10 };
        var prices = new Dictionary<string, double> { ["ENCHANTED_MANGROVE_LOG"] = 2_500, ["DIVER_FRAGMENT"] = 2_300_000, [drop] = 40_000 };
        Classifier.Classify(location, items, 10, prices: prices)?.TaskName.Should().Be(task);
    }

    [TestCase("Driptoad Delve", "ENCHANTED_MANGROVE_LOG", "SHARD_WETWING", "Mangrove Foraging", "Moonglade Sea Creatures (Hunting)")]
    [TestCase("Spring Shallows", "ENCHANTED_HELIX_LOG", "SHARD_HAGGARD", "Helix Foraging", "Torrhus Sea Creatures (Hunting)")]
    public void ASingleShardBesideBulkLogsNeedsCatchEvidence(string location, string logs, string shard, string foraging, string fishing)
    {
        var items = new Dictionary<string, int> { [logs] = 50, [shard] = 1 };
        var prices = new Dictionary<string, double> { [logs] = 3_000, [shard] = 10_000 };
        Classifier.Classify(location, items, 10, prices: prices)?.TaskName.Should().Be(foraging);
        items["CHUM"] = 3;
        Classifier.Classify(location, items, 10, prices: prices)?.TaskName.Should().Be(fishing);
    }

    [Test]
    public void TorrhusSeaCreatures_KeepLatheringButRecognizeALargeFishingCatchBesideASepialot()
    {
        var items = new Dictionary<string, int>
        {
            ["ENCHANTED_HELIX_LOG"] = 77, ["SHARD_HAGGARD"] = 9, ["SHARD_SILKBREEZE"] = 5, ["SHARD_BRINELING"] = 5, ["CHUM"] = 18
        };
        var prices = new Dictionary<string, double>
        {
            ["ENCHANTED_HELIX_LOG"] = 3_300, ["SHARD_HAGGARD"] = 10_400, ["SHARD_SILKBREEZE"] = 10_000,
            ["SHARD_BRINELING"] = 28_500, ["SHARD_GOLDOLOT"] = 268_000, ["SHARD_HIVETHIEF"] = 350_000
        };
        items["SHARD_GOLDOLOT"] = 2;
        Classifier.Classify("Spring Depths", items, 10, prices: prices)?.TaskName.Should().Be("Torrhus Sea Creatures (Hunting)");
        items.Remove("SHARD_GOLDOLOT");
        items["SUBLIME_SILK"] = 1;
        items["SHARD_HIVETHIEF"] = 5;
        Classifier.Classify("Spring Depths", items, 10, prices: prices)?.TaskName.Should().Be("Helix Honey Lathering");
    }

    [Test]
    public void CrimsonHotspotFishing_FormulaChargesHotspotBait()
    {
        var task = new CrimsonHotspotFishingTask();
        var prices = new Dictionary<string, double>
        {
            ["FRIED_FEATHER"] = 91_792, ["SEARED_ESCARGOT"] = 80_692, ["SINGED_POWDER"] = 2_005_217,
            ["SCORCHED_CRAB_STICK"] = 142_746, ["SCUTTLER_SHELL"] = 9_666_400, ["SEVERED_PINCER"] = 4_270_158,
            ["MAGMA_LORD_FRAGMENT"] = 3_301_018, ["HOTSPOT_BAIT"] = 5_483
        };
        var rate = TaskEstimator.FormulaRate(task, prices);
        rate.Should().BeInRange(700_000, 1_100_000);
        prices["HOTSPOT_BAIT"] += 100;
        TaskEstimator.FormulaRate(task, prices).Should().BeApproximately(rate - 20_000, 1);
        task.EffectiveWarpCommandForTest.Should().Be("/warp isle");
    }

    // Bazaar/AH prices of 2026-12-07 (sky.coflnet.com/api/item/price/<tag>/current, sell side).
    private static Dictionary<string, double> LavaPrices() => new()
    {
        ["MAGMA_LORD_FRAGMENT"] = 3_242_150, ["THUNDER_SHARDS"] = 31_340, ["RADIOACTIVE_VIAL"] = 12_748_981, ["ENCHANTMENT_ULTIMATE_FLASH_1"] = 2_631_743,
        ["BOBBIN_SCRIPTURES"] = 216_051, ["MAGMA_FISH"] = 23, ["MAGMA_FISH_SILVER"] = 3_323, ["MOOGMA_PELT"] = 4,
        ["LUMP_OF_MAGMA"] = 2, ["CUP_OF_BLOOD"] = 83, ["PYROCLASTIC_SCALE"] = 8, ["FLAMING_HEART"] = 66,
        ["HORN_OF_TAURUS"] = 271, ["ORB_OF_ENERGY"] = 2_289, ["TAURUS_HELMET"] = 284_200, ["BLADE_OF_THE_VOLCANO"] = 117_600,
        ["STAFF_OF_THE_VOLCANO"] = 196_000, ["FLAMING_CHESTPLATE"] = 127_400, ["SLUG_BOOTS"] = 9_799,
        ["MOOGMA_LEGGINGS"] = 87_220, ["PITCHIN_KOI"] = 12_000, ["ENCHANTMENT_CHARM_1"] = 8_013
    };

    [Test]
    public void CrimsonFishing_FormulaContainsJawbusAndThunderLoot()
    {
        var drops = new CrimsonFishingTask().FormulaDropsForTest.ToDictionary(d => d.ItemTag, d => d.RatePerHour);

        drops.Keys.Should().Contain(["MAGMA_FISH", "MAGMA_LORD_FRAGMENT", "RADIOACTIVE_VIAL", "ENCHANTMENT_ULTIMATE_FLASH_1", "THUNDER_SHARDS"]);
        drops.Keys.Should().NotContain("THUNDER_FRAGMENT");
        drops["THUNDER_SHARDS"].Should().BeApproximately(900 * 40d / 4648 * 0.5, 1e-9);
        // 900 creatures/h, Jawbus is 8 of 4648 weight and drops a fragment half of the time
        drops["MAGMA_LORD_FRAGMENT"].Should().BeApproximately(900 * 8d / 4648 * 0.5, 1e-9);
        drops["ENCHANTMENT_ULTIMATE_FLASH_1"].Should().BeApproximately(900 * 40d / 4648 * 0.04, 1e-9);
    }

    [Test]
    public void CrimsonFishing_FormulaIsInTheMillionsNotJustMagmafish()
    {
        var task = new CrimsonFishingTask();
        var prices = LavaPrices();
        var rate = TaskEstimator.FormulaRate(task, prices);

        rate.Should().BeInRange(5_000_000, 9_000_000);
        var magmafishOnly = prices["MAGMA_FISH"] * 150;
        rate.Should().BeGreaterThan(magmafishOnly * 1000);
        prices["MAGMA_LORD_FRAGMENT"] += 1_000_000;
        TaskEstimator.FormulaRate(task, prices).Should().BeGreaterThan(rate + 700_000);
    }

    [Test]
    public void CrimsonFishing_FishingLevelRequirementsAreSoftSoLowLevelPlayersKeepTheEstimate()
    {
        var requirements = new CrimsonFishingTask().AllRequirements.Where(r => r.Label.StartsWith("Fishing")).ToList();

        requirements.Select(r => r.Label).Should().Contain("Fishing 45");
        requirements.Should().OnlyContain(r => !r.Hard);
    }

    [Test]
    public void CrimsonHotspotFishing_ObservedBaitScalesWithTimeRatherThanRareDrops()
    {
        var task = new CrimsonHotspotFishingTask();
        foreach (var drop in new[] { "SCORCHED_CRAB_STICK", "BURNT_TEXTS" })
        {
            task.ScaledFormulaCost(new() { [drop] = 1 }, 0.1, _ => 5_000).Should().Be(100_000);
        }
        task.ObservedCostItemsForTest.Should().Contain("HOT_BAIT");
        task.ScaledFormulaCost(new() { ["SCORCHED_CRAB_STICK"] = 1, ["HOT_BAIT"] = -20 }, 0.1, _ => 5_000)
            .Should().Be(0, "the bait spent is already included in the observed item counts");
    }
}
