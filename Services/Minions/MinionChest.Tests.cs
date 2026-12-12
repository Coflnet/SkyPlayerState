#nullable disable
using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class MinionChestTests
{
    private static readonly DateTime Seen = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private static ChestView FixtureChest()
    {
        var json = JObject.Parse(File.ReadAllText("Mock/fullMinionChest.json"))["Chest"];
        var items = json["Items"].Select(t => t.Type == JTokenType.Null ? null : new Item
        {
            ItemName = (string)t["ItemName"], Tag = (string)t["Tag"], Description = (string)t["Description"], Count = (int?)t["Count"]
        }).ToList();
        var p = json["Position"];
        return new ChestView { Name = (string)json["Name"], Items = items, Position = new Coflnet.Sky.Core.BlockPos { X = (double)p["X"], Y = (double)p["Y"], Z = (double)p["Z"] } };
    }

    private static PlacedMinion ParsedChest(ChestView view = null)
    {
        view ??= FixtureChest();
        return MinionChest.Parse(view, PlacedMinionListener.PositionOf(view), Seen);
    }

    private static PlacedMinion DarkOak(DateTime? seen = null, int x = 11)
    {
        var json = JObject.Parse(File.ReadAllText("Mock/fullDarkOakMinion.json"))["Chest"];
        var items = json["Items"].Select(t => t.Type == JTokenType.Null ? null : new Item
        {
            ItemName = (string)t["ItemName"], Tag = (string)t["Tag"], Description = (string)t["Description"], Count = (int?)t["Count"]
        }).ToList();
        items.AddRange(Enumerable.Repeat<Item>(null, 36));
        return PlacedMinionParser.Parse(items, new MinionPosition(x, 100, 8), seen ?? Seen);
    }

    private static PlacedMinion ChestAt(int x, int z, int y = 100) => ParsedChest() with { Position = new MinionPosition(x, y, z) };

    [Test]
    public void RealFullChest_IsParsed()
    {
        var chest = ParsedChest();

        chest.GeneratorTag.Should().Be("MINION_CHEST");
        chest.Position.Should().Be(new MinionPosition(10, 100, 8));
        chest.UnlockedSlots.Should().Be(15);
        chest.Storage.Should().HaveCount(15);
        chest.Storage.Sum(s => s.Count).Should().Be(14 * 64 + 40);
    }

    [Test]
    public void ChestWithEmptySlots_CountsThemAsCapacity()
    {
        var view = FixtureChest();
        view.Items[20] = null;
        view.Items[21] = null;

        var chest = ParsedChest(view);

        chest.UnlockedSlots.Should().Be(15);
        chest.Storage.Should().HaveCount(13);
    }

    [Test]
    public void ChestWithoutFiller_UsesTheFilledSlotsOnly()
    {
        var view = FixtureChest();
        for (var i = 0; i < 27; i++)
            if (view.Items[i] != null && view.Items[i].Tag == null)
                view.Items[i] = null;
        view.Items[2] = null;

        ParsedChest(view).UnlockedSlots.Should().Be(14);
    }

    [Test]
    public void WithoutPosition_OtherNames_AndOddSizes_AreNoChest()
    {
        var view = FixtureChest();
        MinionChest.Parse(view, null, Seen).Should().BeNull();
        MinionChest.Parse(new ChestView { Name = "Large Chest", Items = view.Items }, new MinionPosition(1, 1, 1), Seen).Should().BeNull();
        MinionChest.Parse(new ChestView { Name = "Minion Chest", Items = view.Items.Take(40).ToList() }, new MinionPosition(1, 1, 1), Seen).Should().BeNull();
    }

    [Test]
    public void ChestRow_HasItsOwnKey_AndPositionRoundTrips()
    {
        var chest = ParsedChest();

        PlacedMinionKeys.For(chest).Should().Be("chest:10,100,8");
        PlacedMinionKeys.PositionOf("chest:10,100,8").Should().Be(new MinionPosition(10, 100, 8));
        PlacedMinionKeys.For(DarkOak()).Should().Be("11,100,8");
    }

    [Test]
    public async System.Threading.Tasks.Task Listener_StoresTheChestRowAndMarksMinionsSeen()
    {
        var profile = Guid.NewGuid();
        var store = new InMemoryPlacedMinionStore();
        var state = new StateObject { PlayerId = "Ekwav", McInfo = new McInfo { Uuid = Guid.NewGuid(), Name = "Ekwav" }, ExtractedInfo = new ExtractedInfo { CurrentProfileId = profile } };
        var args = new Tests.MockedUpdateArgs { currentState = state, msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.INVENTORY, UserId = "x", ReceivedAt = Seen, Chest = FixtureChest() } };
        args.AddService<IPlacedMinionStore>(store);

        await new PlacedMinionListener().Process(args);

        store.Keys(profile).Should().Equal("chest:10,100,8");
        state.ExtractedInfo.MinionsSeenAt[profile].Should().Be(Seen);
    }

    [Test]
    public void ChestNextToAMinion_IsAttachedToIt()
    {
        var result = MinionChests.Attach([DarkOak(), ParsedChest()]);

        result.Minions.Should().ContainSingle().Which.Chest.Should().NotBeNull();
        result.LooseChests.Should().Be(0);
    }

    [TestCase(10, 8)]
    [TestCase(12, 8)]
    [TestCase(11, 9)]
    [TestCase(11, 7)]
    public void ChestOnEachHorizontalSide_IsAttached(int x, int z)
        => MinionChests.Attach([DarkOak(), ChestAt(x, z)]).Minions.Single().Chest.Should().NotBeNull();

    [Test]
    public void ChestOnAnotherHeightOrFarAway_IsLoose()
    {
        MinionChests.Attach([DarkOak(), ChestAt(10, 8, y: 101)]).LooseChests.Should().Be(1);
        MinionChests.Attach([DarkOak(), ChestAt(15, 8)]).LooseChests.Should().Be(1);
        MinionChests.Attach([DarkOak(), ChestAt(10, 9)]).LooseChests.Should().Be(1); // diagonal
    }

    [Test]
    public void ChestBetweenTwoMinions_BelongsToNone_AndMinionWithTwoChestsKeepsNone()
    {
        var between = MinionChests.Attach([DarkOak(x: 9), DarkOak(x: 11), ParsedChest()]);
        var two = MinionChests.Attach([DarkOak(), ChestAt(10, 8), ChestAt(12, 8)]);

        between.Minions.Should().OnlyContain(m => m.Chest == null);
        between.LooseChests.Should().Be(1);
        two.Minions.Single().Chest.Should().BeNull();
        two.LooseChests.Should().Be(2);
    }

    [Test]
    public void FullMinionWithAFullChest_IsNotFullYet_UntilTheChestFills()
    {
        var minion = DarkOak();
        var withoutChest = MinionFillModel.Create(minion);
        var chest = ParsedChest() with { Storage = ParsedChest().Storage.Take(10).ToList() }; // 5 free slots
        var withChest = MinionFillModel.Create(MinionChests.Attach([minion, chest]).Minions.Single());

        MinionFillModel.FullAt(withoutChest).Should().Be(minion.SeenAt);
        withChest.CapacitySlots.Should().Be(withoutChest.CapacitySlots + 15);
        var expected = (withChest.CapacitySlots - withChest.OccupiedSlots) / withChest.SlotsPerSecond;
        (MinionFillModel.FullAt(withChest) - minion.SeenAt).TotalSeconds.Should().BeApproximately(expected, 1);
        expected.Should().BeGreaterThan(0);
    }

    [Test]
    public void FullMinionWithFullChest_IsFullNow()
    {
        var minion = DarkOak();
        var chest = ParsedChest() with { Storage = Enumerable.Repeat(new MinionStack("ENCHANTED_DARK_OAK_LOG", 64), 15).ToList() };
        var fill = MinionFillModel.Create(MinionChests.Attach([minion, chest]).Minions.Single());

        MinionFillModel.FullAt(fill).Should().Be(minion.SeenAt);
    }

    [Test]
    public void ClaimText_NamesTheChest_AndTheStacksIncludeItsContent()
    {
        var minion = MinionChests.Attach([DarkOak(), ParsedChest()]).Minions.Single();

        MinionLabel.Of(minion).Should().Be("Dark Oak XI (11, 100, 8) + Minion Chest");
        minion.AllStorage.Count().Should().Be(minion.Storage.Count + 15);
    }

    [Test]
    public void RowFilter_DropsChestRowsFromTheMinionList_AndExpiresThemIndependently()
    {
        var chest = ParsedChest() with { SeenAt = Seen.AddDays(-10) };

        var usable = MinionRowFilter.Usable([DarkOak(), chest], Seen, _ => false);

        usable.Rows.Should().ContainSingle().Which.Chest.Should().BeNull();
        usable.TooOld.Should().Be(0);
    }
}
