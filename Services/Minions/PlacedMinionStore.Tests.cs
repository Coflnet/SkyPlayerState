#nullable disable
using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class PlacedMinionStoreTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private static PlacedMinion Minion(MinionPosition position = null, string fuel = "COAL", string[] upgrades = null,
        string shipping = null, DateTime? seen = null, string tag = "COAL_GENERATOR_5") => new()
    {
        GeneratorTag = tag, Type = PlacedMinionParser.TypeOf(tag), Tier = 5, Fuel = fuel, Upgrades = upgrades ?? [],
        Shipping = shipping, Position = position, SeenAt = seen ?? T0
    };

    [Test]
    public void Key_IsThePositionWhenKnown()
        => PlacedMinionKeys.For(Minion(new MinionPosition(10, 70, -4))).Should().Be("10,70,-4");

    [Test]
    public void Key_WithoutPositionIsGeneratorUpgradesAndShipping_NotFuel()
    {
        var a = PlacedMinionKeys.For(Minion(null, "COAL", ["B", "A"], "HOPPER"));
        var b = PlacedMinionKeys.For(Minion(null, null, ["A", "B"], "HOPPER"));

        a.Should().Be(b).And.Be("sig:COAL_GENERATOR_5|A,B|HOPPER");
    }

    [Test]
    public void SignatureRange_CoversExactlyTheSignaturesOfOneGenerator()
    {
        var start = PlacedMinionKeys.SignatureOf("COAL_GENERATOR_5");
        var end = PlacedMinionKeys.SignatureRangeEnd("COAL_GENERATOR_5");

        string.CompareOrdinal(PlacedMinionKeys.Signature(Minion()), start).Should().BeGreaterThan(0);
        string.CompareOrdinal(PlacedMinionKeys.Signature(Minion()), end).Should().BeLessThan(0);
        string.CompareOrdinal(PlacedMinionKeys.Signature(Minion(tag: "COAL_GENERATOR_50")), start).Should().BeLessThan(0);
        string.CompareOrdinal(PlacedMinionKeys.Signature(Minion(tag: "COAL_GENERATOR_6")), end).Should().BeGreaterThan(0);
        string.CompareOrdinal("1,2,3", start).Should().BeLessThan(0);
    }

    [Test]
    public void PositionOf_ReadsPositionKeysOnly()
    {
        PlacedMinionKeys.PositionOf("1,-2,3").Should().Be(new MinionPosition(1, -2, 3));
        PlacedMinionKeys.PositionOf("sig:COAL_GENERATOR_5|A|").Should().BeNull();
    }

    [Test]
    public async Task IdenticalUnlocatedMinions_CollapseIntoOneRow()
    {
        var store = new InMemoryPlacedMinionStore();
        await store.Record(Profile, Minion());
        await store.Record(Profile, Minion(fuel: null));

        (await store.Get(Profile)).Should().HaveCount(1);
    }

    [Test]
    public async Task PositionedObservation_RemovesEverySignatureRowOfTheGenerator()
    {
        var store = new InMemoryPlacedMinionStore();
        await store.Record(Profile, Minion());
        await store.Record(Profile, Minion(upgrades: ["COMPACTOR"]));
        await store.Record(Profile, Minion(tag: "COAL_GENERATOR_6"));

        await store.Record(Profile, Minion(new MinionPosition(1, 2, 3), seen: T0.AddSeconds(1)));

        store.Keys(Profile).Should().Equal("1,2,3", "sig:COAL_GENERATOR_6||");
    }

    [Test]
    public async Task UnlocatedObservation_KeepsPositionedRows()
    {
        var store = new InMemoryPlacedMinionStore();
        await store.Record(Profile, Minion(new MinionPosition(1, 2, 3)));
        await store.Record(Profile, Minion(seen: T0.AddSeconds(1)));

        store.Keys(Profile).Should().HaveCount(2);
    }

    [Test]
    public async Task ResourcesGenerated_SurvivesTheInMemoryStore()
    {
        var store = new InMemoryPlacedMinionStore();
        await store.Record(Profile, Minion(new MinionPosition(1, 2, 3)) with { ResourcesGenerated = 16_379 });

        (await store.Get(Profile)).Single().ResourcesGenerated.Should().Be(16_379);
    }

    [Test]
    public async Task OlderView_DoesNotOverwriteANewerRow()
    {
        var store = new InMemoryPlacedMinionStore();
        await store.Record(Profile, Minion(fuel: "NEW", seen: T0.AddSeconds(1)));
        await store.Record(Profile, Minion(fuel: "OLD", seen: T0));

        (await store.Get(Profile)).Single().Fuel.Should().Be("NEW");
    }

    [Test]
    public async Task OlderUnlocatedView_DoesNotBringBackADeletedSignature()
    {
        var store = new InMemoryPlacedMinionStore();
        await store.Record(Profile, Minion(new MinionPosition(1, 2, 3), seen: T0.AddSeconds(1)));
        await store.Record(Profile, Minion(seen: T0));

        store.Keys(Profile).Should().Equal("1,2,3");
    }

    [Test]
    public async Task DeleteProfiles_RemovesOnlyThoseProfiles()
    {
        var store = new InMemoryPlacedMinionStore();
        var other = Guid.NewGuid();
        await store.Record(Profile, Minion());
        await store.Record(other, Minion());

        await store.DeleteProfiles([Profile]);

        (await store.Get(Profile)).Should().BeEmpty();
        (await store.Get(other)).Should().HaveCount(1);
    }

    [Test]
    public void CassandraRowMapping_RoundTripsEveryField()
    {
        var minion = new PlacedMinion
        {
            GeneratorTag = "LILY_PAD_GENERATOR_7", Type = "LILY_PAD", Tier = 7, SecondsBetweenActions = 18.9, MaxStorage = 576,
            Fuel = "ENCHANTED_LAVA_BUCKET", Shipping = "ENCHANTED_HOPPER", Upgrades = ["A", "B"],
            Storage = [new MinionStack("WATER_LILY", 64)], UnlockedSlots = 9, Position = new MinionPosition(4, 70, -8), SeenAt = T0
        };
        var key = PlacedMinionKeys.For(minion);

        var back = CassandraPlacedMinionStore.ToMinion(CassandraPlacedMinionStore.ToRow(Profile, key, minion));

        back.Should().BeEquivalentTo(minion);
        back.Type.Should().Be("LILY_PAD");
    }
}
