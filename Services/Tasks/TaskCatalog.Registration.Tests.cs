using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Pins the exact set of task class names TaskCatalog registers (moved here from SkyModCommands,
/// which used to keep its own duplicate task definitions and pinned the same list against them -
/// see the SkyUserState/SkyModCommands task-definition dedup). Catches a registration mistake
/// (a task silently dropped or renamed) that TaskCatalogTests' count/uniqueness checks alone would
/// not, since those stay green as long as the registered set is internally consistent.
/// </summary>
public class TaskCatalogRegistrationTests
{
    /// <summary>
    /// Hidden accounting tasks (HiddenTasks.cs, MethodTask.Hidden) - registered like any other task
    /// but excluded from every user-facing listing. Kept as its own explicit set so this test also
    /// pins WHICH registered tasks are hidden, not just that they're registered.
    /// </summary>
    private static readonly string[] ExpectedHiddenTaskNames =
    [
        "BazaarPurchaseTask", "AuctionPurchaseTask", "MinionCollectionTask", "CropAnalyzerTask",
        // hidden zone tasks for zones where no money making method exists - see HiddenTasks.cs
        "PrivateIslandActivityTask", "ForgeClaimsTask", "HubTradingTask", "RiftActivityTask", "UnknownLocationTask",
        // location-only catch-alls whose personal view would otherwise swallow a whole island - see CoverageGapTasks.cs
        "CrimsonIsleMobsTask", "DungeonChestClaimsTask", "KuudraChestClaimsTask",
        // sink for Galatea contest rewards no foraging/hunting task earned: a contest cannot be done on its own (LateReward)
        "GalateaContestsTask",
        // run periods fold, but no rate is published until real runs were checked against live chat - see NucleusMiningTask
        "NucleusMiningTask",
        // batches fold, but no rate is published until it has sessions and a real sale price - see WiltedBerberisFarmingTask
        "WiltedBerberisFarmingTask"
    ];

    private static readonly string[] ExpectedRegisteredTaskNames =
    [
        "RiftExportableCarrotsTask", "WiltedBerberisFarmingTask",
        "AmberMiningTask", "AuctionPurchaseTask", "AutomatonTask", "BackwaterBayouTask", "BambuleafTask",
        "BarbarianDukeXTask", "BayouFishingHuntingTask", "BayouFishingTask", "BayouHotspotFishingTask",
        "BazaarPurchaseTask", "BezalHuntingTask", "BirriesHuntingTask", "BladesoulTask", "BlazeSlayerTask", "BrownMushroomTask", "BruiserHuntingTask",
        "BurningsoulTask", "CactusFarmingTask", "CarrotFarmingTask", "CoalMiningTask", "CobblestoneMiningTask", "CopperMiningTask",
        "CocoaBeansFarmingTask", "ComposterTask", "CoralotTask",
        "CrimsonFishingTask", "CrimsonHotspotFishingTask", "CrimsonIsleTask",
        "CritterSafariTask", "CrystalHollowsPowderMiningTask",
        "DailyCrimsonQuestsTask", "DeepCavernsTask", "DefendJerrysWorkshopTask", "DiamondMiningTask", "DianaTask",
        "DreadwingTask", "DrownedTask", "DwarvenMinesMiningTask", "EmptyChumBucketsTask", "EndStoneMiningTask", "EnderDragonTask", "EnderNodesTask", "ExperimentationTableTask",
        "F1Task", "F2Task", "F3Task", "F4Task", "F5Task", "F6Task", "F7Task",
        "FigForagingTask", "FlamingSpiderHuntingTask", "FlamingWormFishingTask", "FlareHuntingTask", "FlintMiningTask", "ForgeClaimsTask", "ForgeTask",
        "GalateaDivingTask", "GalateaFishingHuntingTask", "MoongladeSeaCreaturesHuntingTask", "GalateaFishingMethodTask", "GalateaFishingTask",
        "GalateaTask", "GardenTask", "GhostHuntingTask", "GhostMistTask",
        "GlaciteMiningTask", "GlaciteWalkerHuntingTask", "GoblinFarmingTask", "GoblinHoldoutPowderMiningTask",
        "GoldenGhoulTask", "GolemforgeTask", "GolemheartMiningTask", "HelixForagingTask", "HellwispHuntingTask", "HideonleafTask",
        "HoneycombGatheringTask", "HubTradingTask", "HuntingTrapTask",
        "InvisibugHuntingTask", "JadeMiningTask", "JasperMiningTask", "JerryTask", "JoydiveTask",
        "JunglePowderMiningTask", "KadaKnightHuntingTask", "KatTask", "KeyGuardianTask", "KuudraT1Task", "KuudraT2Task",
        "KuudraT3Task", "KuudraT4Task", "KuudraT5Task", "KuudraChestClaimsTask", "HeavyPearlsTask", "GardenVisitorsTask", "CropAnalyzerTask", "RiftActivityTask", "UnknownLocationTask", "LotusAtollTask", "LumisquidTask",
        "M1Task", "M2Task", "M3Task", "M4Task", "M5Task",
        "M6Task", "M7Task", "MageOutlawTask", "MagmaCoreFishingTask", "MangroveForagingTask", "MatchoTask", "MelonFarmingTask", "MithrilDepositsPowderMiningTask",
        "MinerZombieHuntingTask", "MinionCollectionTask", "MithrilMiningTask", "MochibearkTask", "MoonflowerFarmingTask", "MossybitTask", "MudwormHuntingTask", "MushroomFarmingTask", "MyceliumTask", "NetherWartFarmingTask", "NucleusMiningTask", "OasisFishingTask",
        "ObsidianDefenderHuntingTask", "ObsidianMiningTask", "PeridotMiningTask", "PestHuntingTask", "PestTask",
        "PotatoFarmingTask", "PrecursorCityPowderMiningTask", "PrivateIslandActivityTask", "PumpkinFarmingTask", "RainSlimeHuntingTask",
        "RedMushroomTask", "RedstoneMiningTask", "RevenantSlayerTask", "SapphireMiningTask", "ScathaMiningTask", "SeerTask",
        "ShellwiseTask", "SludgeMiningGemMixtureTask", "SludgeMiningTask",
        "SpookyCandyTask",
        "SpikeTask", "SpookyFishingTask", "StarSentryTask",
        "SugarCaneFarmingTask", "SunflowerFarmingTask", "SvenSlayerTask",
        "T4VoidgloomsFdTask",
        "T4VoidgloomsTask", "TarantulaSlayerCrimsonIsleTask", "TheEndTask", "TheParkTask", "ThystMiningTask",
        "TikiHuntingTask", "TreasureHoarderHuntingTask",
        "TungstenMiningTask", "UmberMiningTask", "ViperShardNpcFlipTask", "VoraciousSpiderTask",
        "WaterFishingHuntingTask", "WaterFishingTask", "WaterWormFishingTask", "FestivalFishingTask", "ParkSquidFishingTask", "SpookyBayouFishingTask", "CrystalHollowsFishingHuntingTask",
        "WheatFarmingTask", "WildRoseFarmingTask",
        "WinterFishingTask", "WitherSpecterHuntingTask", "XyzHuntingTask", "YogHuntingTask", "ZealotHuntingTask",
        "ZealotsFdTask",
        // NonHuntingGapTasks.cs
        "XyzMysticMarshTask", "CorleoneTask", "ToxicRainSlimeTask", "ArachneTask", "AshfangTask", "MagmaBossTask", "KadaKnightTask",
        "RedSandMiningTask", "NetherrackMiningTask", "QuartzMiningTask", "SandMiningTask", "GlacialCaveTask",
        // CoverageGapTasks.cs
        "CrimsonIsleMobsTask", "GalateaContestsTask", "GlaciteWalkerTask", "ChillHuntingTask", "HoneybuzzHuntingTask",
        "YogAndBalTask", "BarnAnimalsTask", "FarmAndBarnCropsTask", "DungeonChestClaimsTask",
        "TorrhusSpringsHuntingTask", "SpiritCaveHuntingTask", "LapisZombieHuntingTask",
        // production periods 2026-10-02/03
        "OakForagingTask", "BirchForagingTask", "SpruceForagingTask", "DarkOakForagingTask", "AcaciaForagingTask", "JungleForagingTask",
        "RubyMiningTask", "TopazMiningTask", "AquamarineMiningTask", "CitrineMiningTask", "OnyxMiningTask", "FossilExcavationTask",
        "GlaciteMineshaftTask", "GoldMiningTask", "IronMiningTask", "LapisMiningTask", "EmeraldMiningTask",
        "DungBeetleHuntingTask", "HideonsunHuntingTask", "TorrhusCanyonHuntingTask", "LunarMothTrappingTask", "StridersurferTask", "TarantulaSlayerTask",
        // HuntingGapTasks.cs: per-shard hunts split out of Critter Safari, Torrhus Springs, Spirit Cave, Helix/Honeycomb and the fallbacks
        "CritterSafariHauntedTask", "CritterSafariForestTask", "CritterSafariCavernTask", "CritterSafariIcyTask",
        "MangroveHoneyLatheringTask", "FigHoneyLatheringTask", "HelixHoneyLatheringTask", "LotusLilyPadCrittersTask",
        "TewtilHuntingTask", "LotumHuntingTask", "TorrhusSeaCreaturesHuntingTask", "TorrhusFishingTask", "SepialotGoldolotHuntingTask",
        "AntHuntingTask", "ThystHuntingTask", "SoulOfTheAlphaHuntingTask", "DiveGhastHuntingTask", "CinderbatHuntingTask"
    ];

    [Test]
    public void TaskCatalog_RegistersTheSameTaskNames_AsBeforeTheDedup()
    {
        var registeredNames = TaskCatalog.Create().Values.Distinct().Select(t => t.GetType().Name).OrderBy(n => n).ToList();
        var expected = ExpectedRegisteredTaskNames.OrderBy(n => n).ToList();
        registeredNames.Should().BeEquivalentTo(expected,
            "the registered task set must stay identical to what SkyModCommands used to register "
            + "from its own (now deleted) duplicate copy");
    }

    [Test]
    public void TaskCatalog_NoLongerContainsTheM7KismetVariant()
    {
        var catalog = TaskCatalog.Create();
        catalog.Keys.Should().NotContain(k => k.Contains("Kismet", StringComparison.OrdinalIgnoreCase));
        catalog.Values.Select(t => t.Name).Should().NotContain("M7 (Kismet)").And.Contain("M7");
    }

    /// <summary>
    /// Pins exactly which registered tasks are hidden (MethodTask.Hidden) - catches both a hidden
    /// task that was forgotten to be marked, and a real (non-hidden) task accidentally marked hidden.
    /// </summary>
    [Test]
    public void TaskCatalog_HiddenTasks_MatchExpectedSet()
    {
        var hiddenNames = TaskCatalog.Create().Values.Distinct()
            .OfType<MethodTask>().Where(t => t.IsHidden)
            .Select(t => t.GetType().Name).OrderBy(n => n).ToList();
        var expected = ExpectedHiddenTaskNames.OrderBy(n => n).ToList();
        hiddenNames.Should().BeEquivalentTo(expected,
            "hidden accounting tasks (HiddenTasks.cs) must never be shown to players; this test also "
            + "catches a real task accidentally marked Hidden");
    }
}

public class KuudraChestClaimsVisibilityTests
{
    [Test]
    public void KuudraChestClaims_IsHidden_ButStillRegistered()
    {
        var registry = new TaskRegistry();
        var task = registry.GetByName("Kuudra Chest Claims") as MethodTask;
        task.Should().NotBeNull("it stays registered so periods can still be classified to it");
        task.IsHidden.Should().BeTrue();
        registry.PublicTasks.Select(t => t.Name).Should().NotContain("Kuudra Chest Claims");
    }
}
