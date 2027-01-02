using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class GardenTaskTests
{
    /// <summary>
    /// Regression: GardenTask listed "Plot 1".."Plot 25", but SkyblockZones.Canonical collapses every plot
    /// ("Plot - 8", "Plot - Left Farm 2", ...) to the single "Plot" zone, so a period on a plot never matched.
    /// </summary>
    [TestCase("Plot - 8")]
    [TestCase("Plot - Left Farm 2")]
    [TestCase("Plot - CARROTS")]
    [TestCase("The Garden")]
    [TestCase("The Garden  x3")]
    public void CoversLocation_MatchesGardenZonesThatOccur(string zone)
    {
        new GardenTask().CoversLocation(zone).Should().BeTrue();
    }

    [TestCase("Hub")]
    [TestCase("Plot 1")]
    [TestCase("Smoldering Tomb")]
    public void CoversLocation_IgnoresOtherZones(string zone)
    {
        new GardenTask().CoversLocation(zone).Should().BeFalse();
    }

    /// <summary>Crop table of https://hypixelskyblock.minecraft.wiki/w/The_Garden.</summary>
    [TestCase("Wheat", 1)]
    [TestCase("Carrot", 2)]
    [TestCase("Potato", 3)]
    [TestCase("Pumpkin", 4)]
    [TestCase("Sugar Cane", 5)]
    [TestCase("Melon", 6)]
    [TestCase("Cactus", 7)]
    [TestCase("Cocoa Beans", 8)]
    [TestCase("Mushroom", 9)]
    [TestCase("Nether Wart", 10)]
    [TestCase("Sunflower", 11)]
    [TestCase("Moonflower", 11)]
    [TestCase("Wild Rose", 12)]
    public void CropTask_RequiresTheGardenLevelThatUnlocksTheCrop(string crop, int level)
        => new TaskRegistry().GetByName($"{crop} Farming")!.AllRequirements
            .Should().ContainSingle(r => r.Kind == RequirementKinds.GardenLevel && r.Hard).Which.Target.Should().Be(level);
}
