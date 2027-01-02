using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class TaskItemNamesTests
{
    [TestCase(null, null)]
    [TestCase("", "")]
    [TestCase("ENCHANTED_COBBLESTONE", "Enchanted Cobblestone")]
    [TestCase("COBBLESTONE", "Cobblestone")]
    [TestCase("ROUGH_AMBER_GEM", "Rough Amber Gemstone")]
    [TestCase("FINE_RUBY_GEM", "Fine Ruby Gemstone")]
    [TestCase("ESSENCE_WITHER", "Wither Essence")]
    [TestCase("ESSENCE_UNDEAD", "Undead Essence")]
    [TestCase("INK_SACK", "Ink Sac")]
    [TestCase("SHARD_TORTOISE", "Tortoise Shard")]
    [TestCase("SHARD_KOMODO_DRAGON", "Komodo Dragon Shard")]
    [TestCase("SHARD_SOMETHING_UNMAPPED", "Something Unmapped Shard")]
    [TestCase("SHATTERED_PENDANT", "Shattered Locket")]
    [TestCase("LOG:2", "Birch Log")]
    [TestCase("ENCHANTMENT_SHARPNESS_7", "Sharpness 7")]
    [TestCase("ENCHANTMENT_ULTIMATE_LEGION_1", "Legion 1")]
    [TestCase("ENCHANTMENT_STRONG_MANA_1", "Strong Vitality 1")]
    [TestCase("ENCHANTMENT_MANA_VAMPIRE_4", "Vampiric Vitality 4")]
    [TestCase("ENCHANTMENT_FEROCIOUS_MANA_1", "Vivacious Vitality 1")]
    [TestCase("ENCHANTMENT_HARDENED_MANA_1", "Hardened Vitality 1")]
    [TestCase("ENCHANTMENT_MANA_STEAL_1", "Mana Steal 1")]
    [TestCase("ENCHANTMENT_ULTIMATE_WISE_5", "Ultimate Wise 5")]
    public void Readable_TurnsATagIntoAName(string tag, string expected)
        => TaskItemNames.Readable(tag).Should().Be(expected);

    [Test]
    public void ReadableList_JoinsInGivenOrder()
        => TaskItemNames.ReadableList(["ENCHANTED_COAL", "ESSENCE_WITHER"]).Should().Be("Enchanted Coal, Wither Essence");

    [Test]
    public void CollectingLine_ShowsReadableNames()
    {
        var text = string.Join(" ", new CobblestoneMiningTask().StepsForTest.Select(s => s.Text));
        text.Should().Contain("start collecting: ").And.NotContain("COBBLESTONE");
    }

    [Test]
    public void NoPublicTaskStep_ShowsARawItemTag()
    {
        var rawTag = new Regex(@"\b[A-Z][A-Z0-9]*(_[A-Z0-9]+)+\b");
        var leaks = new TaskRegistry().PublicTasks
            .SelectMany(t => t.StepsForTest.Select(s => (task: t.Name, text: s.Text ?? "")))
            .Where(x => rawTag.IsMatch(x.text))
            .Select(x => $"{x.task}: {rawTag.Match(x.text).Value}")
            .Distinct();
        leaks.Should().BeEmpty(string.Join(", ", leaks));
    }

    /// <summary>Regression: "Get STARTER_LAVA_ROD first". The readable label must also be the required item's name,
    /// because SkyModCommands' FindNamedRequiredItem matches the step text by name or tag to add the buy click.</summary>
    [Test]
    public void GetFirstStep_UsesTheReadableName_ThatTheModMatchesOn()
    {
        var item = new RequiredItem { ItemTag = "STARTER_LAVA_ROD" };
        MethodTask.RequiredItemLabel(item).Should().Be("Starter Lava Rod");
        var task = new TaskRegistry().PublicTasks.OfType<MethodTask>()
            .First(t => t.RequiredItemsForTest.Any(r => r.ItemTag == "STARTER_LAVA_ROD"));
        task.StepsForTest.Select(s => s.Text).Should().Contain(t => t.StartsWith("Get Starter Lava Rod first"));
    }
}
