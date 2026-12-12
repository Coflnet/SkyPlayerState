#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class PlacedMinionParserTests
{
    private static readonly DateTime Seen = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>The three real samples of the production MenuSample store (Mock/placedMinions.json), as a 90 slot view.</summary>
    public static List<Item> Sample(int index)
    {
        var sample = JArray.Parse(File.ReadAllText("Mock/placedMinions.json"))[index];
        var items = Enumerable.Repeat<Item>(null, sample["totalSlots"].Value<int>()).ToList();
        foreach (var entry in sample["items"])
            items[entry["slot"].Value<int>()] = new Item
            {
                Tag = entry["tag"].Type == JTokenType.Null ? null : entry["tag"].Value<string>(),
                ItemName = entry["name"].Value<string>(),
                Description = entry["description"].Value<string>()
            };
        return items;
    }

    [Test]
    public void LilyPadSample_ReadsEverything()
    {
        var minion = PlacedMinionParser.Parse(Sample(0), null, Seen);

        minion.GeneratorTag.Should().Be("LILY_PAD_GENERATOR_7");
        minion.Type.Should().Be("LILY_PAD");
        minion.Tier.Should().Be(7);
        minion.SecondsBetweenActions.Should().Be(18.9);
        minion.MaxStorage.Should().Be(576, "Max Storage of the minion item");
        minion.Fuel.Should().Be("ENCHANTED_LAVA_BUCKET");
        minion.Shipping.Should().BeNull("the slot shows the Automated Shipping placeholder");
        minion.Upgrades.Should().Equal("SUPER_COMPACTOR_3000", "MINION_EXPANDER");
        minion.Storage.Select(s => s.Tag).Should().Contain(["ENCHANTED_WATER_LILY", "WATER_LILY"]);
        minion.Position.Should().BeNull();
        minion.SeenAt.Should().Be(Seen);
    }

    [Test]
    public void EmptyMinionSample_HasNoFuelShippingUpgradesOrStorage()
    {
        var minion = PlacedMinionParser.Parse(Sample(1), new MinionPosition(1, 2, 3), Seen);

        minion.GeneratorTag.Should().Be("REDSTONE_GENERATOR_6");
        minion.Fuel.Should().BeNull();
        minion.Shipping.Should().BeNull();
        minion.Upgrades.Should().BeEmpty();
        minion.Storage.Should().BeEmpty();
        minion.Position.Should().Be(new MinionPosition(1, 2, 3));
    }

    [Test]
    public void FullSample_ReadsShippingUpgradesAndStorage()
    {
        var minion = PlacedMinionParser.Parse(Sample(2), null, Seen);

        minion.Tier.Should().Be(9);
        minion.Shipping.Should().Be("ENCHANTED_HOPPER");
        minion.Upgrades.Should().Equal("DIAMOND_SPREADING", "SUPER_COMPACTOR_3000");
        minion.Storage.Select(s => s.Tag).Should().Contain(["ENCHANTED_REDSTONE", "REDSTONE", "DIAMOND"]);
    }

    [TestCase(0, 9)]
    [TestCase(1, 9)]
    [TestCase(2, 12)]
    public void LockedCellsAreNotUnlockedSlots(int sample, int unlocked)
        => PlacedMinionParser.Parse(Sample(sample), null, Seen).UnlockedSlots.Should().Be(unlocked);

    [Test]
    public void ArrowLoreOnTheMinionItem_TakesTheCurrentValue()
    {
        var items = Sample(0);
        items[4].Description = "§7Time Between Actions: §a18.9s\n§7Max Storage: §8576 ➜ §e768";

        PlacedMinionParser.Parse(items, null, Seen).MaxStorage.Should().Be(576);
    }

    [Test]
    public void TypeOf_StripsTheTier()
    {
        PlacedMinionParser.TypeOf("LILY_PAD_GENERATOR_7").Should().Be("LILY_PAD");
        PlacedMinionParser.TypeOf("HYPERION").Should().Be("HYPERION");
    }

    [Test]
    public void FilledCellsCarryTheStackCount()
    {
        var items = Sample(1);
        items[21] = new Item { Tag = "REDSTONE", ItemName = "Redstone Dust", Count = 64 };

        PlacedMinionParser.Parse(items, null, Seen).Storage.Should().Equal(new MinionStack("REDSTONE", 64));
    }

    [TestCase(0, 16379L)]
    [TestCase(1, 16398L)]
    [TestCase(2, 46872L)]
    public void ResourcesGenerated_IsReadFromTheMinionItem(int sample, long expected)
        => PlacedMinionParser.Parse(Sample(sample), null, Seen).ResourcesGenerated.Should().Be(expected);

    [Test]
    public void ResourcesGenerated_IsNullWhenTheLoreHasNone()
    {
        var items = Sample(0);
        items[4].Description = "Time Between Actions: §a18.9s\n§7Max Storage: §e576";

        PlacedMinionParser.Parse(items, null, Seen).ResourcesGenerated.Should().BeNull();
    }

    [Test]
    public void StackWithoutCount_CountsAsFull()
    {
        var items = Sample(1);
        items[21] = new Item { Tag = "REDSTONE", ItemName = "Redstone Dust" };

        PlacedMinionParser.Parse(items, null, Seen).Storage.Should().Equal(new MinionStack("REDSTONE", 64));
    }

    [Test]
    public void MenuWithAGeneratorItemButNoMinionButtons_IsNotAMinion()
    {
        var items = Sample(0);
        items[48] = new Item { ItemName = "Craft Item" };
        items[53] = new Item { ItemName = "Close" };

        PlacedMinionParser.Parse(items, null, Seen).Should().BeNull();
    }

    [TestCase("Collect All", null)]
    [TestCase(null, "Pickup Minion")]
    public void EitherButtonRecognisesTheMenu(string collect, string pickup)
    {
        var items = Sample(0);
        items[48] = collect == null ? null : new Item { ItemName = "§a" + collect };
        items[53] = pickup == null ? null : new Item { ItemName = pickup };

        PlacedMinionParser.Parse(items, null, Seen).Should().NotBeNull();
    }

    [Test]
    public void OtherTagInSlotFour_AndShortViews_AreRejected()
    {
        var items = Sample(0);
        items[4] = new Item { Tag = "HYPERION", ItemName = "Hyperion" };

        PlacedMinionParser.Parse(items, null, Seen).Should().BeNull();
        PlacedMinionParser.Parse(Sample(0).Take(54).ToList(), null, Seen).Should().BeNull("only the 90 slot view is a minion menu");
        PlacedMinionParser.Parse(null, null, Seen).Should().BeNull();
    }

}
