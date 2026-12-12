using System.Collections.Generic;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Batch 4 audit (2026-12-08): slayer quest costs belong to slayer tasks only, and the Sven rate's Wolf Tooth price risk.</summary>
public class SlayerTaskAuditTests
{
    private static Dictionary<string, int> TavernPeriod() => new()
    {
        [PseudoItems.SLAYER_QUEST_COST] = -50_000,
        ["WOLF_TOOTH"] = 40,
    };

    [Test]
    public void QuestCost_IsKeptBySlayerTasks()
        => TaskPeriodFolder.FilterOwnedItems(TavernPeriod(), new SvenSlayerTask())
            .Should().ContainKey(PseudoItems.SLAYER_QUEST_COST).WhoseValue.Should().Be(-50_000);

    // a quest started at Maddox lands in the Hub Tavern period, which a non slayer task can be classified as
    [Test]
    public void QuestCost_IsDroppedByOtherTasks()
        => TaskPeriodFolder.FilterOwnedItems(TavernPeriod(), new CoalMiningTask()).Should().NotContainKey(PseudoItems.SLAYER_QUEST_COST);

    [Test]
    public void ChestCost_IsStillKeptByEveryTask()
        => TaskPeriodFolder.FilterOwnedItems(new() { [PseudoItems.DUNGEON_CHEST_COST] = -2_000_000 }, new CoalMiningTask())
            .Should().ContainKey(PseudoItems.DUNGEON_CHEST_COST);

    [Test]
    public void QuestCost_IsACostWorthOneCoinPerUnit()
    {
        PseudoItems.IsCost(PseudoItems.SLAYER_QUEST_COST).Should().BeTrue();
        PseudoItems.TryGetCoinValue(PseudoItems.SLAYER_QUEST_COST, out var value).Should().BeTrue();
        value.Should().Be(1);
    }

    private static TaskEstimate SvenEstimate(double toothPerHour) => new()
    {
        CoinsPerHour = 18_340_000,
        Drops = [new TaskDropRate { ItemTag = "WOLF_TOOTH", RatePerHour = 5_234, PriceEach = 2_817, ContributionPerHour = toothPerHour }]
    };

    [Test]
    public void WolfToothCarryingTheRate_GetsAPriceRiskLine()
    {
        var line = SvenSlayerTask.WolfToothPriceRisk(SvenEstimate(14_750_000));

        line.Should().NotBeNull();
        line.Key.Should().Be("price_risk");
        line.Items.Should().Equal("WOLF_TOOTH");
        line.Note.Should().StartWith("Wolf Tooth is 80% of the rate.");
    }

    [Test]
    public void WolfToothBelowHalfTheRate_GetsNoLine()
        => SvenSlayerTask.WolfToothPriceRisk(SvenEstimate(8_000_000)).Should().BeNull();

    [Test]
    public void PriceRiskLine_IsPublishedWithTheSvenEstimate()
        => new SvenSlayerTask().LinesOf(SvenEstimate(14_750_000), null).Should().ContainSingle(l => l.Key == "price_risk");
}
