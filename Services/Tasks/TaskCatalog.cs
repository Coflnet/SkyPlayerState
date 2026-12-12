using System;
using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Tasks;

internal static class TaskCatalog
{
    /// <summary>
    /// Task classes that exist but are deliberately not offered to users,
    /// mostly because a more specific task supersedes them.
    /// Kept explicit so the completeness test catches genuinely forgotten registrations.
    /// </summary>
    internal static readonly HashSet<Type> IntentionallyUnregistered =
    [
        typeof(SlayerTask),             // superseded by per-tier tasks in SlayerTasks.cs
        typeof(CatacombsTask),          // superseded by M4-M7 dungeon tasks
        typeof(CrystalHollowsTask),     // superseded by gem/powder mining tasks
        typeof(DwarvenMinesTask),       // superseded by DwarvenMinesMiningTask
        typeof(CrimsonIsleFishingTask), // superseded by CrimsonFishingTask variants
        typeof(TheParkForagingTask),    // superseded by TheParkTask
        typeof(RiftTask),               // superseded by RiftAccessTask
        typeof(HubTask),                // not a money making area
        typeof(DungeonHubTask),         // not a money making area
        typeof(FarmingIslandsTask),     // superseded by GardenTask
        typeof(SpidersDenTask),         // superseded by tarantula slayer tasks
        // Profit-level slayer trackers with no detection signature: they counted every period in their zones, so the
        // same activity showed twice in /Task/{player}/results next to the MethodTask below.
        typeof(T3InfernoDemonlordTask), // superseded by BlazeSlayerTask
        typeof(T4InfernoDemonlordTask), // superseded by BlazeSlayerTask
        typeof(T4TarantulaTask),        // superseded by TarantulaSlayerTask
        typeof(T5TarantulaTask),        // superseded by TarantulaSlayerTask

        // ── Unregistered 2026-07 after per-task web research found the data fabricated. ──
        // Kept as classes (not deleted) so they can be re-added once corrected. See task-verdicts.json.
        typeof(SporeTask),                  // no "Spore" mob / SHARD_SPORE exists on Galatea (fabricated)
        typeof(ExtremelyRealShurikenTask),  // real item (FAKE_SHURIKEN) but a Rift NPC purchase, not a forge craft
        typeof(SoulOfTheAlphaTask),         // "Soul of the Alpha" is a Wolf-slayer mob, not a forge-craftable item
        typeof(BladeSoulBzTask),            // BLADESOUL_FRAGMENT / BLADESOUL_BLADE do not exist
        typeof(AshfangBzTask),              // DERELICT_ASHE -> EMBER_ROD flip is fabricated (unrelated items)
        typeof(EmptyChumcapBucketTask),     // wrong input tag + items are AH-only, not a bazaar flip
        typeof(EndermanPetFdTask),          // NULL_SPHERE -> ENDERMAN_PET_ITEM fabricated; pets are not bz-craftable

        // ── Deactivated 2026-07: real activity exists but the definition is broken/uncertain. ──
        // Kept as classes so they can be corrected and re-added; see task-verdicts.json for the research.
        typeof(PiscaryFishingTask),         // "Piscary" is a rod enchantment, not a location; dup of Galatea fishing
        typeof(PiscaryFishingHuntingTask),  // same fabricated "Piscary" location
        typeof(QuarryFishingTask),          // "Abandoned Quarry" bestiary grind, not an efficient coin/h method
        typeof(QuarryFishingHuntingTask),   // same
        typeof(FestivalFishingHuntingTask), // conflates the Fishing Festival with Tomb Floodway shard fishing
        typeof(SpookyFishingHuntingTask),   // conflates Spooky Festival fishing with shard hunting (different systems)
        typeof(WinterFishingHuntingTask),   // fishing nets (shard hunting) do not work at Jerry's Workshop
        typeof(OasisFishingHuntingTask),    // real activity is Tomb Floodway shard fishing, mislabeled as Oasis
        typeof(CinderbatTask),              // Galatea zones were wrong (it lives on the Crimson Isle); superseded by CinderbatHuntingTask (HuntingGapTasks.cs)
        typeof(XyzMobTask),                 // duplicate of XyzHuntingTask; wrong location (Exe mob is on Crimson Isle)
        typeof(GhostMobTask),               // duplicate of GhostHuntingTask; GHOST_COIN is not a real item id
        typeof(SludgeMiningCoalTask),       // fabricated "coal from sludge" variant; sludge is a Crystal Hollows grind
        // FigTask (the old fabricated FIG/ENCHANTED_FIG-tagged Garden crop) deleted 2026-09 -
        // superseded by FigForagingTask (ForagingTasks.cs), Fig is a Galatea foraging tree, not a
        // Garden crop.
        typeof(ExportableCarrotsCraftTask), // recipe fabricated; inputs are Rift-only, not a bazaar flip
        typeof(ExportableCarrotsTask),      // same fabricated recipe as a bazaar craft
        typeof(GrandmasKnittingNeedleTask), // bought from a Rift NPC, not a forge craft
        typeof(BluetoothRingTask),          // Collections-menu craft, not a forge craft (ForgeCraftTask never matches)
        typeof(DiscriteTask),               // crafting-table Rift item, not a forge craft
        typeof(CaducousFeederTask),         // crafting-table Rift item, not a forge craft
        typeof(ShimmeringLightHoodTask),    // likely a crafting-table (Mycelium IX) craft, not a forge recipe
        typeof(RiftAccessTask),             // MOTES are non-transferable currency with no coin value

        // ── Unregistered 2026-11: no data could ever reach them (production week: 0 contributors, 0 hours). ──
        typeof(BayouHotspotFishingHuntingTask), // the single Bayou Hotspot Fishing method covers catches with or without shards
        typeof(WaterWormFishingHuntingTask), // Water Worm has no hunting shard; ordinary membrane fishing remains registered
        typeof(SquidFishingTask),           // ordinary squid do not spawn on Galatea; Lumisquid has its own net-catching task
        typeof(SquidFishingHuntingTask),    // same unsupported Galatea squid-rod activity
        typeof(ReaperScytheTask),           // ordinary Zombie VII recipe, not a Forge craft
        typeof(GauntletOfContagionTask),    // ordinary Mycelium X recipe, not a Forge craft
        typeof(PolarvoidBookTask),          // Rift recipe, not a Forge craft
        typeof(ShimmeringLightSlippersTask), // ordinary Mycelium IX recipe, not a Forge craft

        // ── Unregistered 2026-12-08 (user decision): a loot share run is no task of its own. ──
        typeof(CritterSafariPartyTask),     // its shards are split by biome among the Critter Safari biome tasks (CritterSafariLootShare)
    ];

    internal static ClassNameDictonary<ProfitTask> Create()
    {
        var tasks = new ClassNameDictonary<ProfitTask>();

        // Core tasks (special logic)
        tasks.Add<KatTask>();
        tasks.Add<ForgeTask>();
        tasks.Add<ComposterTask>();

        // Generic location trackers
        tasks.Add<GalateaDivingTask>();
        tasks.Add<GalateaFishingTask>();
        tasks.Add<GalateaTask>();
        tasks.Add<JerryTask>();
        tasks.Add<GolemforgeTask>();
        tasks.Add<DeepCavernsTask>();
        tasks.Add<DwarvenMinesMiningTask>();
        tasks.Add<TheEndTask>();
        tasks.Add<TheParkTask>();
        tasks.Add<BackwaterBayouTask>();
        tasks.Add<GardenTask>();
        tasks.Add<CrimsonIsleTask>();

        // Fishing tasks (regular)
        // tasks.Add<PiscaryFishingTask>();     // deactivated: "Piscary" is a rod enchantment, not a place
        tasks.Add<BayouFishingTask>();
        tasks.Add<BayouHotspotFishingTask>();
        tasks.Add<SpookyFishingTask>();
        tasks.Add<SpookyBayouFishingTask>();
        tasks.Add<WinterFishingTask>();
        tasks.Add<DefendJerrysWorkshopTask>();
        tasks.Add<WaterWormFishingTask>();
        // tasks.Add<QuarryFishingTask>();      // deactivated: bestiary grind, not an efficient money method
        tasks.Add<CrimsonFishingTask>();
        tasks.Add<CrimsonHotspotFishingTask>();
        tasks.Add<FestivalFishingTask>();
        tasks.Add<ParkSquidFishingTask>();
        tasks.Add<GalateaFishingMethodTask>();
        tasks.Add<LotusAtollTask>();
        tasks.Add<OasisFishingTask>();
        tasks.Add<WaterFishingTask>();
        tasks.Add<MagmaCoreFishingTask>();
        tasks.Add<FlamingWormFishingTask>();

        // Fishing tasks (hunting)
        // tasks.Add<PiscaryFishingHuntingTask>();  // deactivated: fabricated "Piscary" location
        tasks.Add<BayouFishingHuntingTask>();
        // tasks.Add<BayouHotspotFishingHuntingTask>(); // unregistered: see IntentionallyUnregistered (never wins against Bayou Fishing (Hunting))
        // tasks.Add<SpookyFishingHuntingTask>();   // deactivated: conflates Spooky fishing with shard hunting
        // tasks.Add<WinterFishingHuntingTask>();   // deactivated: shard hunting impossible at Jerry's Workshop
        // tasks.Add<QuarryFishingHuntingTask>();   // deactivated: see QuarryFishingTask
        // Crimson Fishing (Hunting) was merged into Crimson Fishing 2026-12-07 (see RetiredTasks)
        // tasks.Add<FestivalFishingHuntingTask>(); // deactivated: conflates Festival with Tomb Floodway shard fishing
        tasks.Add<GalateaFishingHuntingTask>();
        tasks.Add<MoongladeSeaCreaturesHuntingTask>();
        tasks.Add<TorrhusFishingTask>();
        // tasks.Add<OasisFishingHuntingTask>();    // deactivated: real spot is Tomb Floodway, mislabeled as Oasis
        tasks.Add<WaterFishingHuntingTask>();
        tasks.Add<CrystalHollowsFishingHuntingTask>();

        // Kuudra tasks
        tasks.Add<KuudraT1Task>();
        tasks.Add<KuudraT2Task>();
        tasks.Add<KuudraT3Task>();
        tasks.Add<KuudraT4Task>();
        tasks.Add<KuudraT5Task>();
        tasks.Add<KuudraChestClaimsTask>();
        // Crimson Isle mob task, not a Kuudra run (kept here to leave the registration order unchanged)
        tasks.Add<HeavyPearlsTask>();

        // Slayer tasks
        // T3/T4 Inferno Demonlord and T4/T5 Tarantula were unregistered: see IntentionallyUnregistered
        tasks.Add<BarbarianDukeXTask>();
        tasks.Add<T4VoidgloomsTask>();
        tasks.Add<T4VoidgloomsFdTask>();
        // discovered from unclassified production revenue 2026-09-28
        tasks.Add<RevenantSlayerTask>();
        tasks.Add<SvenSlayerTask>();
        tasks.Add<TarantulaSlayerCrimsonIsleTask>();
        tasks.Add<TarantulaSlayerTask>();
        // Renamed from BlazeFarmingTask 2026-09 (was "Mob farm tasks"): Derelict Ashe only drops
        // from the Inferno Demonlord boss, so this is a Blaze Slayer session, not mob farming.
        tasks.Add<BlazeSlayerTask>();

        // Mob farm tasks (Galatea)
        // tasks.Add<CinderbatTask>();      // deactivated: Crimson Isle mob (not Galatea); replaced by CinderbatHuntingTask
        tasks.Add<BurningsoulTask>();    // re-registered 2026-09: Inferno Demonlord (Blaze Slayer boss, Crimson Isle) - see MobFarmTasks.cs
        tasks.Add<LumisquidTask>();
        tasks.Add<ShellwiseTask>();
        tasks.Add<MatchoTask>();
        tasks.Add<StridersurferTask>();     // re-registered 2026-10: SHARD_STRIDER_SURFER confirmed in production
        // tasks.Add<SporeTask>();          // removed 2026-07: no such Galatea mob/shard (see IntentionallyUnregistered)
        tasks.Add<BladesoulTask>();
        tasks.Add<JoydiveTask>();
        tasks.Add<DrownedTask>();
        tasks.Add<CoralotTask>();
        tasks.Add<BambuleafTask>();
        tasks.Add<HideonleafTask>();
        tasks.Add<DreadwingTask>();
        tasks.Add<SpikeTask>();
        tasks.Add<SeerTask>();
        tasks.Add<MochibearkTask>();
        tasks.Add<MossybitTask>();

        // Mob farm tasks (non-Galatea)
        tasks.Add<VoraciousSpiderTask>();
        tasks.Add<GoldenGhoulTask>();
        tasks.Add<StarSentryTask>();
        tasks.Add<AutomatonTask>();
        tasks.Add<KeyGuardianTask>();
        // tasks.Add<XyzMobTask>();         // deactivated: duplicate of XyzHuntingTask, wrong location
        // tasks.Add<GhostMobTask>();       // deactivated: duplicate of GhostHuntingTask; GHOST_COIN is not a real item

        // Mob farm tasks - discovered from unclassified production revenue 2026-09
        tasks.Add<GhostMistTask>();
        // BlazeFarmingTask renamed to BlazeSlayerTask and moved to the Slayer tasks section above.
        // discovered from unclassified production revenue 2026-09-28
        tasks.Add<GoblinFarmingTask>();
        tasks.Add<MageOutlawTask>();
        // catch-alls for frequent unclassified activity 2026-10 (CoverageGapTasks.cs)
        tasks.Add<CrimsonIsleMobsTask>();
        tasks.Add<GalateaContestsTask>();
        tasks.Add<GlaciteWalkerTask>();
        tasks.Add<ChillHuntingTask>();
        tasks.Add<HoneybuzzHuntingTask>();
        tasks.Add<TorrhusSpringsHuntingTask>();
        tasks.Add<SpiritCaveHuntingTask>();
        tasks.Add<LapisZombieHuntingTask>();
        tasks.Add<YogAndBalTask>();
        tasks.Add<BarnAnimalsTask>();
        tasks.Add<FarmAndBarnCropsTask>();
        tasks.Add<DungeonChestClaimsTask>();

        // Hunting tasks
        tasks.Add<RainSlimeHuntingTask>();
        tasks.Add<HellwispHuntingTask>();
        tasks.Add<XyzHuntingTask>();
        tasks.Add<KadaKnightHuntingTask>();
        tasks.Add<InvisibugHuntingTask>();
        tasks.Add<YogHuntingTask>();
        tasks.Add<FlareHuntingTask>();
        tasks.Add<BezalHuntingTask>();
        tasks.Add<GhostHuntingTask>();
        tasks.Add<FlamingSpiderHuntingTask>();
        tasks.Add<ObsidianDefenderHuntingTask>();
        tasks.Add<WitherSpecterHuntingTask>();
        tasks.Add<ZealotHuntingTask>();
        tasks.Add<BruiserHuntingTask>();
        tasks.Add<PestHuntingTask>();
        tasks.Add<LunarMothTrappingTask>();
        // discovered from unclassified production revenue 2026-09-28
        tasks.Add<TikiHuntingTask>();
        tasks.Add<TreasureHoarderHuntingTask>();
        tasks.Add<GlaciteWalkerHuntingTask>();
        tasks.Add<MinerZombieHuntingTask>();
        tasks.Add<MudwormHuntingTask>();
        tasks.Add<BirriesHuntingTask>();
        tasks.Add<DungBeetleHuntingTask>();
        tasks.Add<HideonsunHuntingTask>();
        tasks.Add<TorrhusCanyonHuntingTask>();
        tasks.Add<CritterSafariTask>();
        // Critter Safari Party (Loot Share) unregistered 2026-12-08: loot share runs are split by biome (see IntentionallyUnregistered)
        // per-shard and per-method hunts split out of broader tasks (HuntingGapTasks.cs)
        tasks.Add<CritterSafariHauntedTask>();
        tasks.Add<CritterSafariForestTask>();
        tasks.Add<CritterSafariCavernTask>();
        tasks.Add<CritterSafariIcyTask>();
        tasks.Add<MangroveHoneyLatheringTask>();
        tasks.Add<FigHoneyLatheringTask>();
        tasks.Add<HelixHoneyLatheringTask>();
        tasks.Add<LotusLilyPadCrittersTask>();
        tasks.Add<TewtilHuntingTask>();
        tasks.Add<LotumHuntingTask>();
        tasks.Add<TorrhusSeaCreaturesHuntingTask>();
        tasks.Add<SepialotGoldolotHuntingTask>();
        tasks.Add<AntHuntingTask>();
        tasks.Add<ThystHuntingTask>();
        tasks.Add<SoulOfTheAlphaHuntingTask>();
        tasks.Add<DiveGhastHuntingTask>();
        tasks.Add<CinderbatHuntingTask>();

        // Diana / Mythological event tasks
        tasks.Add<SpookyCandyTask>();
        tasks.Add<DianaTask>();

        // Mining tasks (gemstone)
        tasks.Add<ThystMiningTask>();
        tasks.Add<JasperMiningTask>();
        tasks.Add<JadeMiningTask>();
        tasks.Add<AmberMiningTask>();
        tasks.Add<SapphireMiningTask>();
        tasks.Add<PeridotMiningTask>();
        tasks.Add<RubyMiningTask>();
        tasks.Add<TopazMiningTask>();
        tasks.Add<AquamarineMiningTask>();
        tasks.Add<CitrineMiningTask>();
        tasks.Add<OnyxMiningTask>();

        // Mining tasks (ore)
        tasks.Add<CoalMiningTask>();
        tasks.Add<DiamondMiningTask>();
        tasks.Add<RedstoneMiningTask>();
        tasks.Add<CobblestoneMiningTask>();
        tasks.Add<ObsidianMiningTask>();
        tasks.Add<EndStoneMiningTask>();
        tasks.Add<TungstenMiningTask>();
        tasks.Add<UmberMiningTask>();
        // discovered from unclassified production revenue 2026-09-27
        tasks.Add<MithrilMiningTask>();
        tasks.Add<GlaciteMiningTask>();
        tasks.Add<GlaciteMineshaftTask>();
        tasks.Add<FlintMiningTask>();
        tasks.Add<FossilExcavationTask>();
        // pure ores, discovered from production periods 2026-10-02/03
        tasks.Add<GoldMiningTask>();
        tasks.Add<IronMiningTask>();
        tasks.Add<LapisMiningTask>();
        tasks.Add<EmeraldMiningTask>();
        // Golemforge (SkyBlock 0.28)
        tasks.Add<CopperMiningTask>();
        tasks.Add<GolemheartMiningTask>();

        // Mining tasks (special)
        tasks.Add<NucleusMiningTask>();
        tasks.Add<SludgeMiningTask>();
        tasks.Add<SludgeMiningGemMixtureTask>();
        // tasks.Add<SludgeMiningCoalTask>(); // deactivated: fabricated "coal from sludge" variant
        tasks.Add<ScathaMiningTask>();
        tasks.Add<PrecursorCityPowderMiningTask>();
        tasks.Add<JunglePowderMiningTask>();
        tasks.Add<MithrilDepositsPowderMiningTask>();
        tasks.Add<GoblinHoldoutPowderMiningTask>();
        // island-wide fallback, lower Priority - discovered from unclassified production revenue 2026-09-28
        tasks.Add<CrystalHollowsPowderMiningTask>();

        // Foraging tasks - discovered from unclassified production revenue 2026-09
        tasks.Add<HelixForagingTask>();
        tasks.Add<FigForagingTask>();
        // discovered from unclassified production revenue 2026-09-27
        tasks.Add<MangroveForagingTask>();
        // discovered from unclassified production revenue 2026-09-28
        tasks.Add<HoneycombGatheringTask>();
        // one task per Hub/Park wood, discovered from production periods 2026-10-02/03
        tasks.Add<OakForagingTask>();
        tasks.Add<BirchForagingTask>();
        tasks.Add<SpruceForagingTask>();
        tasks.Add<DarkOakForagingTask>();
        tasks.Add<AcaciaForagingTask>();
        tasks.Add<JungleForagingTask>();

        // Crafting tasks
        // tasks.Add<ExportableCarrotsCraftTask>(); // deactivated: fabricated recipe, Rift-only inputs
        // tasks.Add<ExtremelyRealShurikenTask>(); // removed 2026-07: Rift NPC item, not a forge craft
        // tasks.Add<ShimmeringLightHoodTask>();    // deactivated: likely a crafting-table (Mycelium IX) craft, not forge
        // tasks.Add<GrandmasKnittingNeedleTask>(); // deactivated: bought from a Rift NPC, not a forge craft
        // tasks.Add<SoulOfTheAlphaTask>();        // removed 2026-07: it is a mob, not a forge-craftable item
        // tasks.Add<BluetoothRingTask>();          // deactivated: Collections-menu craft, not a forge craft
        // tasks.Add<DiscriteTask>();               // deactivated: crafting-table Rift item, not a forge craft
        // tasks.Add<CaducousFeederTask>();         // deactivated: crafting-table Rift item, not a forge craft

        // Bazaar crafting tasks
        // removed 2026-07: fabricated item tags / not real bazaar flips (see IntentionallyUnregistered)
        // tasks.Add<BladeSoulBzTask>();
        // tasks.Add<AshfangBzTask>();
        // tasks.Add<EmptyChumcapBucketTask>();
        // tasks.Add<EndermanPetFdTask>();
        // tasks.Add<ExportableCarrotsTask>();      // deactivated: fabricated CARROT_ITEM->EXPORTABLE recipe

        // Dungeon tasks
        tasks.Add<F1Task>();
        tasks.Add<F2Task>();
        tasks.Add<F3Task>();
        tasks.Add<F4Task>();
        tasks.Add<F5Task>();
        tasks.Add<F6Task>();
        tasks.Add<F7Task>();
        tasks.Add<M1Task>();
        tasks.Add<M2Task>();
        tasks.Add<M3Task>();
        tasks.Add<M4Task>();
        tasks.Add<M5Task>();
        tasks.Add<M6Task>();
        tasks.Add<M7Task>();

        // Garden tasks
        tasks.Add<PestTask>();
        tasks.Add<GardenVisitorsTask>();
        tasks.Add<CropAnalyzerTask>(); // hidden
        // GardenFarmingTask (discovered from unclassified production revenue 2026-09) split 2026-09
        // into one task per crop - see GardenTasks.cs/BaseGardenCropTask.
        tasks.Add<WheatFarmingTask>();
        tasks.Add<CarrotFarmingTask>();
        tasks.Add<PotatoFarmingTask>();
        tasks.Add<PumpkinFarmingTask>();
        tasks.Add<MelonFarmingTask>();
        tasks.Add<SugarCaneFarmingTask>();
        tasks.Add<NetherWartFarmingTask>();
        tasks.Add<CactusFarmingTask>();
        tasks.Add<MushroomFarmingTask>();
        tasks.Add<CocoaBeansFarmingTask>();
        tasks.Add<SunflowerFarmingTask>();
        tasks.Add<MoonflowerFarmingTask>();
        tasks.Add<WildRoseFarmingTask>();

        // Misc tasks
        tasks.Add<ZealotsFdTask>();
        tasks.Add<EnderDragonTask>();
        tasks.Add<EnderNodesTask>();
        tasks.Add<EmptyChumBucketsTask>();
        tasks.Add<RedMushroomTask>();
        tasks.Add<BrownMushroomTask>();
        tasks.Add<MyceliumTask>();

        // Non-hunting methods that had no task (NonHuntingGapTasks.cs)
        tasks.Add<XyzMysticMarshTask>();
        tasks.Add<CorleoneTask>();
        tasks.Add<ToxicRainSlimeTask>();
        tasks.Add<ArachneTask>();
        tasks.Add<AshfangTask>();
        tasks.Add<MagmaBossTask>();
        tasks.Add<KadaKnightTask>();
        tasks.Add<RedSandMiningTask>();
        tasks.Add<NetherrackMiningTask>();
        tasks.Add<QuartzMiningTask>();
        tasks.Add<SandMiningTask>();
        tasks.Add<GlacialCaveTask>();

        // Passive tasks (TaskType.Passive: setup then wait)
        tasks.Add<HuntingTrapTask>();

        // Limited/daily tasks
        tasks.Add<DailyCrimsonQuestsTask>();
        tasks.Add<ExperimentationTableTask>();
        // tasks.Add<RiftAccessTask>();     // deactivated: MOTES are non-transferable, no coin value
        tasks.Add<ViperShardNpcFlipTask>();

        tasks.Add<RiftExportableCarrotsTask>();
        tasks.Add<WiltedBerberisFarmingTask>();

        // ── Hidden accounting tasks ── (HiddenTasks.cs) - never shown to players (MethodTask.Hidden),
        // but fully classify/fold so purchase spending and minion collection stop swamping the
        // unclassified-revenue signal - see the class doc comment in HiddenTasks.cs.
        tasks.Add<BazaarPurchaseTask>();
        tasks.Add<AuctionPurchaseTask>();
        tasks.Add<MinionCollectionTask>();
        // hidden zone tasks for zones where no money making method exists - discovered 2026-09-28
        tasks.Add<PrivateIslandActivityTask>();
        tasks.Add<ForgeClaimsTask>();
        tasks.Add<RiftActivityTask>();
        tasks.Add<UnknownLocationTask>();
        tasks.Add<HubTradingTask>();

        return tasks;
    }
}
