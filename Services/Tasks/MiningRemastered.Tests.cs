using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services.Gear;
using Coflnet.Sky.PlayerState.Recommendations;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// SkyBlock 0.28 "Mining Remastered" (2026-12-08): new zones, the Golemforge, the changed mining requirements, the Hub sea
/// creatures and the data reset. Item periods are shortened copies of live profit summaries from 2026-12-08.
/// </summary>
public class MiningRemasteredTests
{
    private static readonly TaskClassifier Classifier = new(new TaskRegistry());

    private static readonly Dictionary<string, double> Prices = new()
    {
        ["COBBLESTONE"] = 1, ["ENCHANTED_COBBLESTONE"] = 160, ["COPPER_INGOT"] = 4, ["RAW_COPPER"] = 3,
        ["ENCHANTED_COPPER_INGOT"] = 640, ["REDSTONE"] = 4, ["RAW_FISH"] = 6, ["ROTTEN_FLESH"] = 2, ["BONE"] = 3,
        ["LOTUS"] = 500, ["CHUM"] = 300, ["SOGGY_SKULL"] = 20_000, ["GLISTENING_SCALE"] = 15_000, ["WALKER_SCUTE"] = 10_000,
        ["HYDRA_HEART"] = 30_000, ["LEECH_SUCKER"] = 8_000, ["ENDSTONE_ROSE"] = 5_000, ["WATER_HYDRA_HEAD"] = 100_000,
        ["SHARD_WATER_HYDRA"] = 50_000, ["WHALE_BAIT"] = 1_000
    };

    [TearDown]
    public void ResetClock() => ScheduledChanges.SetNowForTest(null);

    // ── Zones ──

    [Test]
    [TestCase("Golemforge", "Golemforge")]
    [TestCase("Copper Mine", "Golemforge")]
    [TestCase("Iron Mine", "Golemforge")]
    [TestCase("Gold Mine", "Golemforge")]
    [TestCase("Golemheart Mine", "Golemforge")]
    [TestCase("The Mint", "Golemforge")]
    [TestCase("Deep Caverns", "Deep Caverns")]
    [TestCase("Lapis Quarry", "Deep Caverns")]
    [TestCase("Redstone Caverns", "Deep Caverns")]
    [TestCase("Piglin's Den", "Deep Caverns")]
    [TestCase("Pigmen's Den", "Deep Caverns")]
    [TestCase("Slimehill", "Deep Caverns")]
    [TestCase("Diamond Reserve", "Deep Caverns")]
    [TestCase("Gunpowder Mines", "Deep Caverns")]
    [TestCase("Obsidian Sanctuary", "Deep Caverns")]
    [TestCase("Restless Cave", "Moonglade")]
    [TestCase("Soul Cave", "The Park")]
    [TestCase("Spirit Cave", "The Park")]
    [TestCase("Fishing Outpost", "Hub")]
    public void NewZones_BelongToTheirIsland(string zone, string island)
    {
        SkyblockZones.IslandOf(zone).Should().Be(island);
        SkyblockZones.NormalizeTabArea(zone).Should().Be(island);
    }

    [Test]
    public void Golemforge_HasItsWarp_AndWikiPage()
    {
        SkyblockZones.WarpCommandFor("Golemforge").Should().Be("/warp golem");
        SkyblockZones.IslandOfWarp("/warp golem").Should().Be("Golemforge");
        SkyblockZones.IslandWikiUrl("Golemforge").Should().EndWith("/Golemforge");
    }

    // ── Requirements ──

    private static TaskParams Params(PlayerProfileSnapshot snapshot) => new()
    {
        TestTime = new DateTime(2026, 12, 9, 17, 0, 0),
        ExtractedInfo = new ExtractedInfo(),
        Formatter = new SimpleTaskFormatProvider(),
        Cache = new ConcurrentDictionary<Type, TaskParams.CalculationCache>(),
        LocationProfit = [],
        CleanPrices = [],
        BazaarPrices = [],
        Names = [],
        ProfileSnapshot = snapshot
    };

    private static PlayerProfileSnapshot Miner(int miningLevel)
    {
        var snapshot = new PlayerProfileSnapshot { SkyBlockLevel = 50 };
        foreach (var skill in new[] { "combat", "foraging", "fishing" })
            snapshot.SkillLevels[skill] = 30;
        snapshot.SkillLevels["mining"] = miningLevel;
        return snapshot;
    }

    [Test]
    public async Task Golemforge_NeedsOnlyMiningOne()
    {
        (await new GolemforgeTask().ExecuteWithRequirements(Params(Miner(1)))).IsAccessible.Should().BeTrue();

        var blocked = await new GolemforgeTask().ExecuteWithRequirements(Params(Miner(0)));

        blocked.InaccessibleReason.Should().Be("Needs Mining 1 (you: 0)");
    }

    [Test]
    public void CopperMining_HardRequirementIsMiningOne()
    {
        new CopperMiningTask().AllRequirements.Where(r => r.Hard).Select(r => r.Label).Should().Equal("Mining 1");
        new GolemheartMiningTask().AllRequirements.Where(r => r.Hard).Select(r => r.Label).Should().Equal("Mining 1");
    }

    [Test]
    public async Task DeepCaverns_NoLongerNeedMiningFive_TheChapterIsOnlyRecommended()
    {
        var result = await new DeepCavernsTask().ExecuteWithRequirements(Params(Miner(1)));

        result.IsAccessible.Should().BeTrue("Golemforge Chapter progress is not readable and must not block");
        var chapter = new LapisMiningTask().AllRequirements.Single(r => r.Kind == RequirementKinds.ChapterTier);
        chapter.Hard.Should().BeFalse();
        chapter.Label.Should().Be("Golemforge Chapter 3");
    }

    [Test]
    public void IronMining_RecommendsTheFirstGolemforgeChapter()
    {
        new IronMiningTask().AllRequirements.Should().Contain(r =>
            r.Kind == RequirementKinds.ChapterTier && r.Key == "golemforge" && r.Target == 1 && !r.Hard);
    }

    [Test]
    public async Task DwarvenMines_NeedTheHotmUnlock_NotMiningTwelve()
    {
        var unknownTier = await new DwarvenMinesMiningTask().ExecuteWithRequirements(Params(Miner(5)));
        unknownTier.IsAccessible.Should().BeTrue("an unread Heart of the Mountain tier never blocks");

        var parameters = Params(Miner(5));
        parameters.ExtractedInfo.HeartOfTheMountain = new HeartOfThe { Tier = 1 };
        (await new DwarvenMinesMiningTask().ExecuteWithRequirements(parameters)).IsAccessible.Should().BeTrue();
    }

    [Test]
    public void ChapterTier_IsInformational()
    {
        var requirement = TaskRequirement.ChapterTier("Golemforge", 2);

        requirement.Hard.Should().BeFalse();
        requirement.Key.Should().Be("golemforge");
        requirement.Label.Should().Be("Golemforge Chapter 2");
    }

    [Test]
    public void ToolReforgeTip_MentionsMiningFive()
    {
        ModifierCost.Of(new ModifierStep("tool.reforge", "fleet", "auspicious"), Pricing).Text.Should().Contain("Mining V");
    }

    private static readonly InvestmentPricing Pricing = new(new Dictionary<string, long>(), new Dictionary<string, string>(), []);

    // ── Detection from live periods ──

    private static string? NameAt(string zone, Dictionary<string, int> items, Dictionary<string, double>? prices = null)
        => Classifier.Classify(zone, items, 10, prices: prices)?.TaskName;

    [Test]
    public void CopperMine_Periods_AreCopperMining()
    {
        var raw = new Dictionary<string, int> { ["COBBLESTONE"] = 485, ["COPPER_INGOT"] = 900, ["RAW_COPPER"] = 896 };
        var compacted = new Dictionary<string, int> { ["COPPER_INGOT"] = 55342, ["COBBLESTONE"] = 5161, ["ENCHANTED_COPPER_INGOT"] = 158 };

        NameAt("Copper Mine", raw, Prices).Should().Be("Copper Mining");
        NameAt("Copper Mine", compacted, Prices).Should().Be("Copper Mining");
        NameAt("Golemforge", new() { ["RAW_COPPER"] = 1536, ["COBBLESTONE"] = 1173 }, Prices).Should().Be("Copper Mining");
        NameAt("Copper Mine", raw).Should().Be("Copper Mining", "without prices the copper items still decide");
    }

    [Test]
    public void GolemheartMine_Periods_AreGolemheartMining()
    {
        var chamber = new Dictionary<string, int> { ["GOLEMHEART_CHAMBER"] = 1, ["ENCHANTED_COBBLESTONE"] = 3, ["COBBLESTONE"] = 57 };
        var cobbleOnly = new Dictionary<string, int> { ["COBBLESTONE"] = 5039, ["ENCHANTED_COBBLESTONE"] = 5 };

        NameAt("Golemheart Mine", chamber, Prices).Should().Be("Golemheart Mining");
        NameAt("Golemheart Mine", cobbleOnly, Prices).Should().Be("Golemheart Mining");
        NameAt("Golemheart Mine", cobbleOnly).Should().Be("Golemheart Mining");
        NameAt("Copper Mine", cobbleOnly, Prices).Should().Be("Cobblestone Mining", "only the Golemheart Mine claims cobblestone");
    }

    [Test]
    [TestCase("Iron Mine", "RAW_IRON", "Iron Mining")]
    [TestCase("Gold Mine", "RAW_GOLD", "Gold Mining")]
    [TestCase("Copper Mine", "RAW_COPPER", "Copper Mining")]
    public void GolemforgeOre_WithoutAPrice_IsNotCobblestoneMining(string zone, string rawOre, string task)
    {
        // regression (review 2026-12-08): the raw ores had no price, so the priced cobblestone took the period
        var prices = new Dictionary<string, double> { ["COBBLESTONE"] = 1 };

        NameAt(zone, new() { [rawOre] = 900, ["COBBLESTONE"] = 400 }, prices).Should().Be(task);
        NameAt(zone, new() { ["COBBLESTONE"] = 400 }, prices).Should().Be("Cobblestone Mining");
    }

    [Test]
    public void HubSeaCreatureDrops_DoNotTakeEventFishingPeriods()
    {
        // regression (review 2026-12-08): the event tasks' evidence lacked the Hub drops, so a Leech Sucker out-valued them
        var spooky = new Dictionary<string, int> { ["RAW_FISH"] = 100, ["WEREWOLF_SKIN"] = 1, ["LEECH_SUCKER"] = 1 };
        var festival = new Dictionary<string, int> { ["RAW_FISH"] = 100, ["SHARK_FIN"] = 3, ["LEECH_SUCKER"] = 1 };
        var prices = new Dictionary<string, double>(Prices) { ["WEREWOLF_SKIN"] = 5_000, ["SHARK_FIN"] = 400, ["LEECH_SUCKER"] = 8_000_000 };

        NameAt("Fishing Outpost", spooky, prices).Should().Be("Spooky Fishing");
        NameAt("Fishing Outpost", festival, prices).Should().Be("Festival Fishing");
    }

    [Test]
    public void RedstoneCaverns_Period_IsRedstoneMining()
    {
        NameAt("Redstone Caverns", new() { ["REDSTONE"] = 984 }, Prices).Should().Be("Redstone Mining");
    }

    [Test]
    public void FishingOutpost_SeaCreaturePeriod_IsWaterFishing()
    {
        var items = new Dictionary<string, int>
        {
            ["WHALE_BAIT"] = -3, ["SOGGY_SKULL"] = 1, ["ROTTEN_FLESH"] = 7, ["RAW_FISH"] = 19, ["LOTUS"] = 5, ["CHUM"] = 4,
            ["BONE"] = 10, ["GLISTENING_SCALE"] = 2, ["BOX_OF_FISHING_BAIT_WHALE"] = -1
        };

        NameAt("Fishing Outpost", items, Prices).Should().Be("Water Fishing");
    }

    [Test]
    public void FishingOutpost_WithHuntingShards_IsWaterFishingHunting()
    {
        var items = new Dictionary<string, int>
        {
            ["SHARD_WATER_HYDRA"] = 2, ["WATER_HYDRA_HEAD"] = 1, ["HYDRA_HEART"] = 3, ["WALKER_SCUTE"] = 5, ["LEECH_SUCKER"] = 2,
            ["ENDSTONE_ROSE"] = 2, ["RAW_FISH"] = 288
        };

        NameAt("Fishing Outpost", items, Prices).Should().Be("Water Fishing (Hunting)");
    }

    [Test]
    public void FishingOutpost_SeaCreatureDropsAlone_AreWaterFishing()
    {
        NameAt("Fishing Outpost", new() { ["WALKER_SCUTE"] = 3, ["SOGGY_SKULL"] = 1 }, Prices).Should().Be("Water Fishing");
    }

    [Test]
    public void Baits_KnowTheRenamedRarityBaits_ButNotTheBoxes()
    {
        FishingEvidence.Baits.Should().Contain(["COMMON_BAIT", "UNCOMMON_BAIT", "RARE_BAIT", "MYTHIC_BAIT", "WHALE_BAIT"]);
        FishingEvidence.Baits.Should().NotContain(b => b.StartsWith("BOX_OF_FISHING_BAIT"),
            "an opened box shows up next to the baits it gave, counting it too would double the cost");
    }

    [Test]
    public void TabStats_ReadPetGrowth()
    {
        TabStatsParser.Parse([" Pet Growth: 25"], null).Stats["Pet Growth"].Should().Be(25);
    }

    // ── Data reset ──

    [Test]
    [TestCase("Iron Mining")]
    [TestCase("Redstone Mining")]
    [TestCase("Water Fishing")]
    [TestCase("Lapis Zombie (Hunting)")]
    public void ChangedTasks_DropDataFromBeforeTheUpdate(string task)
    {
        var cutoff = TaskDataResets.MiningRemasteredCutoff;

        TaskDataResets.IsBeforeReset(task, cutoff.AddMinutes(-1)).Should().BeTrue();
        TaskDataResets.IsBeforeReset(task, cutoff).Should().BeFalse();
    }

    [Test]
    [TestCase("Coal Mining")]
    [TestCase("Mithril Mining")]
    [TestCase("Copper Mining")]
    public void UnchangedOrNewTasks_KeepTheirData(string task)
    {
        TaskDataResets.IsBeforeReset(task, TaskDataResets.MiningRemasteredCutoff.AddDays(-3)).Should().BeFalse();
        TaskDataResets.NoteFor(task, TaskDataResets.MiningRemasteredCutoff).Should().BeNull();
    }

    [Test]
    public void ResetNote_ShowsUntilTheOldRowsExpired()
    {
        var cutoff = TaskDataResets.MiningRemasteredCutoff;

        TaskDataResets.NoteFor("Gold Mining", cutoff.AddDays(13)).Should().Contain("SkyBlock 0.28");
        TaskDataResets.NoteFor("Gold Mining", cutoff.AddDays(14)).Should().BeNull();
    }
}
