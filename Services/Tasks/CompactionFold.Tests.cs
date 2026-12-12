using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Auto compaction (Compactor/Super Compactor) checked end to end at the fold: the inventory changes of one period net out
/// on their own (raw +N then -N with +1 compacted), but a period end between the pickup and the compaction left the raw
/// items as a gain of the first period and dropped the -N of the second, so the raw items counted twice (once raw,
/// once inside the compacted item). Items that go to the sacks are booked from the "[Sacks]" lines and never compacted,
/// manual supercrafting from the sacks is a craft (CollectionListener, commit 764e40c).
/// </summary>
public class CompactionFoldTests
{
    private static readonly Dictionary<string, double> Prices = new() { ["COAL"] = 6, ["ENCHANTED_COAL"] = 6 * 160, ["ENCHANTED_COAL_BLOCK"] = 6 * 160 * 160 };

    private static double FoldedValue(Dictionary<string, int> period)
        => TaskEstimator.LiveValue(TaskPeriodFolder.FilterOwnedItems(period, new CoalMiningTask())
            .ToDictionary(e => e.Key, e => (double)e.Value), Prices);

    [Test]
    public void CompactionAcrossAPeriodEnd_CountsTheRawItemsOnce()
    {
        // 160 coal mined: 100 lie in the inventory at the period end, 60 more are picked up after it and the compactor
        // turns all 160 into 1 Enchanted Coal, so the second period's inventory shows -100 coal and +1 Enchanted Coal
        var first = new Dictionary<string, int> { ["COAL"] = 100 };
        var second = new Dictionary<string, int> { ["COAL"] = -100, ["ENCHANTED_COAL"] = 1 };

        var total = FoldedValue(first) + FoldedValue(second);

        total.Should().Be(160 * 6, "160 coal mined are worth 160 coal, not 160 plus the 100 already booked raw (was 1,560)");
    }

    [Test]
    public void CompactionInsideOnePeriod_NetsOutAlready()
    {
        // the period's counts are the signed inventory diffs: +100 coal seen, then -100 coal +1 Enchanted Coal (60 more
        // were compacted before an upload showed them)
        var period = new Dictionary<string, int>();
        ItemCountMath.Add(period, "COAL", 100);
        ItemCountMath.Add(period, "COAL", -100);
        ItemCountMath.Add(period, "ENCHANTED_COAL", 1);

        FoldedValue(period).Should().Be(160 * 6);
    }

    [Test]
    public void BlockCompaction_KeepsTheEnchantedInputAsALoss()
    {
        var owned = TaskPeriodFolder.FilterOwnedItems(new Dictionary<string, int> { ["ENCHANTED_COAL"] = -150, ["ENCHANTED_COAL_BLOCK"] = 1 }, new CoalMiningTask());

        owned.Should().Contain("ENCHANTED_COAL", -150);
    }

    [Test]
    public void NegativeCountWithoutACompactedGain_IsStillDropped()
    {
        var owned = TaskPeriodFolder.FilterOwnedItems(new Dictionary<string, int> { ["COAL"] = -100, ["ENCHANTED_IRON"] = 3 }, new CoalMiningTask());

        owned.Should().NotContainKey("COAL", "only the input of a compacted form gained in the same period is a conversion");
    }

    [Test]
    public void CompactionChains_GoForwardOnly()
    {
        EnchantedForms.IsCompactedInto("COAL", "ENCHANTED_COAL_BLOCK").Should().BeTrue();
        EnchantedForms.IsCompactedInto("ENCHANTED_COAL", "COAL").Should().BeFalse();
        EnchantedForms.IsCompactedInto("COAL", "ENCHANTED_IRON").Should().BeFalse();
    }
}
