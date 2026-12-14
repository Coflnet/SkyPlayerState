using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using AwesomeAssertions;
using Cassandra;
using Cassandra.Data.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Recommendations;
using Coflnet.Sky.PlayerState.Tasks.Gear;
using Coflnet.Sky.PlayerState.Tests;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class AccessoryBagListenerTests
{
    [TestCase("Accessory Bag (2/3)", 2, 3)]
    [TestCase("Accessory Bag (1/2)", 1, 2)]
    [TestCase("Accessory Bag", 1, 1)]
    public void ParsesPageNames(string name, int page, int count)
    {
        AccessoryBagListener.ParsePageName(name).Should().Be((page, count));
    }

    [TestCase("Accessory Bag Thaumaturgy")]
    [TestCase("Ender Chest (1/9)")]
    [TestCase("")]
    [TestCase(null)]
    public void RejectsOtherNames(string name)
    {
        AccessoryBagListener.ParsePageName(name).Should().BeNull();
    }

    // PlayerState MenuSample (1/#) and (2/#) Accessory Bag, 2026-12-14. Only the footer is needed.
    [TestCase(45, "Previous Page")]
    [TestCase(48, "Go Back")]
    [TestCase(49, "Close")]
    [TestCase(53, "Next Page")]
    [TestCase(53, "Page 3")]
    public void CapturedBagFooter_RecognizesLoadedPages(int slot, string name)
    {
        var items = BuildPage(54);
        items[slot] = new Item { ItemName = "§a" + name };
        var page = AccessoryBagListener.ParsePageName("(2/6) Accessory Bag");

        page.Should().Be((2, 6));
        AccessoryBagListener.ShouldStore(page, items, ProfileA).Should().BeTrue();
    }

    [TestCase(0)]
    [TestCase(54)]
    [TestCase(89)]
    public void MissingFooter_CannotProveAbsence(int slot)
    {
        var items = BuildPage(54);
        items[slot] = new Item { ItemName = "Close" };
        items[46] = new Item { ItemName = " " };

        AccessoryBagListener.ShouldStore((1, 2), items, ProfileA).Should().BeFalse();
    }

    [Test]
    public void ParsesPowerBehindOtherStatLines()
    {
        AccessoryBagListener.ParsePower("§7Strength: §c+5\n§7Accessory Power: §6+12\n\nlore").Should().Be(12);
        AccessoryBagListener.ParsePower("no power here").Should().Be(0);
        AccessoryBagListener.ParsePower(null).Should().Be(0);
    }

    [Test]
    public void ExtractsAccessoriesAndSkipsNavigationAndPlayerInventory()
    {
        var items = BuildPage(45);
        items[0] = Accessory("WEDDING_RING_7", "§5Itchy Exquisite Ring of Love", 4, "itchy", "§7Accessory Power: §6+12");
        items[3] = Accessory("MAGNETIC_TALISMAN", "Magnetic Talisman", 2, "unpleasant", "§7Accessory Power: §6+5");
        items[36] = new Item { Tag = "NEXT_PAGE_ARROW", ItemName = "Next Page", Description = "Page 2" }; // navigation row
        items[45 + 2] = Accessory("HYPERION", "Hyperion", 5, null, "§7Accessory Power: §6+99"); // player inventory

        var result = AccessoryBagListener.ExtractAccessories(items, 2);

        result.Select(a => a.Tag).Should().Equal("WEDDING_RING_7", "MAGNETIC_TALISMAN");
        result[0].Should().BeEquivalentTo(new BagAccessory
        {
            Tag = "WEDDING_RING_7", ItemName = "Itchy Exquisite Ring of Love", Tier = 4, Modifier = "itchy",
            AccessoryPower = 12, Page = 2, Slot = 0
        });
        result[1].Slot.Should().Be(3);
    }

    /// <summary>Items in the trailing 36 player inventory slots (even with a tag) must never be stored</summary>
    [Test]
    public void PlayerInventoryPartIsExcluded()
    {
        var items = BuildPage(54);
        for (var i = 54; i < items.Count; i++)
            items[i] = Accessory("INV_" + i, "inv", 1, null, "§7Accessory Power: §6+1");

        AccessoryBagListener.ExtractAccessories(items, 1).Should().BeEmpty();
    }

    [Test]
    public void ReadsRecombobulationAndEnrichment()
    {
        var items = BuildPage(45);
        var item = Accessory("X", "X", 5, "fierce", "§7Accessory Power: §6+16");
        item.ExtraAttributes["rarity_upgrades"] = 1;
        item.ExtraAttributes["talisman_enrichment"] = "critical_damage";
        items[1] = item;

        var result = AccessoryBagListener.ExtractAccessories(items, 1).Single();

        result.Recombobulated.Should().BeTrue();
        result.Enrichment.Should().Be("critical_damage");
        result.Tier.Should().Be(5);
    }

    [Test]
    public void AssembleIgnoresPagesBeyondNewestPageCount()
    {
        var now = System.DateTime.UtcNow;
        var rows = new List<AccessoryBagService.BagPageRow>
        {
            Row(1, 2, now, "A"), Row(2, 2, now, "B"), Row(3, 3, now.AddDays(-1), "STALE")
        };

        var bag = AccessoryBagService.Assemble(rows);

        bag.PageCount.Should().Be(2);
        bag.SeenPages.Should().Equal(1, 2);
        bag.Accessories.Select(a => a.Tag).Should().Equal("A", "B");
    }

    [TestCase(4, 4)]
    [TestCase("4", 4)]
    [TestCase("LEGENDARY", 4)]
    [TestCase("legendary", 4)]
    [TestCase("MYTHIC", 5)]
    [TestCase("nonsense", 0)]
    [TestCase(null, 0)]
    public void ReadsTierAsIndexOrName(object tier, int expected)
    {
        var attributes = new Dictionary<string, object>();
        if (tier != null)
            attributes["tier"] = tier;
        AccessoryBagListener.ReadTier(attributes).Should().Be(expected);
    }

    [Test]
    public void DoesNotStoreForUnknownPlayerOrNonBagPage()
    {
        var page = ((int page, int pageCount)?)(1, 1);
        var items = BuildPage(45);
        items[40].ItemName = "Close";
        AccessoryBagListener.ShouldStore(page, items, System.Guid.Empty).Should().BeFalse();
        AccessoryBagListener.ShouldStore(page, items, null).Should().BeFalse();
        AccessoryBagListener.ShouldStore(null, items, System.Guid.NewGuid()).Should().BeFalse();
        AccessoryBagListener.ShouldStore(page, items, System.Guid.NewGuid()).Should().BeTrue();
    }

    [Test]
    public void AssembleOfNothingIsEmptyBag()
    {
        var bag = AccessoryBagService.Assemble(new());
        bag.Accessories.Should().BeEmpty();
        bag.PageCount.Should().Be(0);
    }

    private static readonly System.Guid ProfileA = System.Guid.NewGuid();
    private static readonly System.Guid ProfileB = System.Guid.NewGuid();
    private static readonly System.DateTime Now = new(2026, 11, 4, 12, 0, 0, System.DateTimeKind.Utc);

    private static AccessoryBagService.BagPageRow ProfileRow(System.Guid profile, int page, System.DateTime at)
    {
        var row = Row(page, 1, at, "T");
        row.ProfileId = profile;
        return row;
    }

    [Test]
    public void SelectProfileUsesRequestedProfile()
    {
        var rows = new List<AccessoryBagService.BagPageRow> { ProfileRow(ProfileA, 1, Now), ProfileRow(ProfileB, 1, Now.AddHours(1)) };
        AccessoryBagService.SelectProfile(rows, ProfileA).Should().OnlyContain(r => r.ProfileId == ProfileA);
    }

    [Test]
    public void SelectProfileFallsBackToUnknownProfileGroup()
    {
        var rows = new List<AccessoryBagService.BagPageRow> { ProfileRow(ProfileB, 1, Now.AddHours(1)), ProfileRow(System.Guid.Empty, 1, Now) };
        AccessoryBagService.SelectProfile(rows, ProfileA).Should().OnlyContain(r => r.ProfileId == System.Guid.Empty);
    }

    [Test]
    public void SelectProfileIsEmptyWithoutMatchOrUnknownGroup()
    {
        var rows = new List<AccessoryBagService.BagPageRow> { ProfileRow(ProfileB, 1, Now) };
        AccessoryBagService.SelectProfile(rows, ProfileA).Should().BeEmpty();
    }

    [Test]
    public void SelectProfileWithoutRequestUsesNewestOpenedBag()
    {
        var rows = new List<AccessoryBagService.BagPageRow>
        {
            ProfileRow(ProfileA, 1, Now), ProfileRow(ProfileA, 2, Now.AddMinutes(5)),
            ProfileRow(ProfileB, 1, Now.AddMinutes(2))
        };
        AccessoryBagService.SelectProfile(rows, null).Should().OnlyContain(r => r.ProfileId == ProfileA);
        AccessoryBagService.SelectProfile(new(), null).Should().BeEmpty();
    }

    [Test]
    public void AssembleReportsProfileId()
    {
        AccessoryBagService.Assemble(new() { ProfileRow(ProfileA, 1, Now) }).ProfileId.Should().Be(ProfileA);
    }

    [Test]
    public async Task DelayedBagWrite_DoesNotCacheASupersededPage()
    {
        using var cluster = Cluster.Builder().AddContactPoint("127.0.0.1").Build();
        var newer = Now.AddTicks(1234);
        var state = new StateObject { McInfo = new McInfo { Uuid = Guid.NewGuid() } };
        state.ExtractedInfo.CurrentProfileId = ProfileA;
        state.Inventory = InventoryLayout.PlayerInventory(BuildPage(45));
        state.DataReceivedAt[ReceivedAtGuard.Inventory] = newer;
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage
            {
                Kind = UpdateMessage.UpdateKind.INVENTORY,
                ReceivedAt = newer.AddMilliseconds(-200),
                Chest = new ChestView { Name = "Accessory Bag", Items = BuildPage(45) }
            }
        };
        args.msg.Chest.Items[40].ItemName = "Close";
        object[] written = [];
        args.AddService(RecordBagWrites(cluster, values => written = values));
        var listener = new AccessoryBagListener();
        await listener.Process(args);
        ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.AccessoryBagPrefix + 1, newer).Should().BeTrue();

        var reads = 0;
        var upgrades = new CropAccessoryUpgrades((_, _) =>
        {
            reads++;
            return Task.FromResult(AccessoryBagService.Assemble([StoredPage(written, ProfileA, 1, 1)]));
        });
        var ctx = new RecommendationContext("player", state, newer, new(), [], null!);
        var relic = new GearItem { ItemTag = "HELIANTHUS_RELIC", Slot = "accessory" };
        var setup = new GearSetup { Items = [relic] };
        var pricing = new InvestmentPricing(null, null, []);
        List<GearItem> beforeSave = [relic];
        List<GearItem> afterSave = [relic];

        var before = await upgrades.Apply(ctx, "Wheat Fortune", setup, beforeSave, pricing, default);
        args.msg.ReceivedAt = newer;
        args.msg.Chest.Items[0] = new Item { Tag = relic.ItemTag };
        await listener.Process(args);
        var after = await upgrades.Apply(ctx, "Wheat Fortune", setup, afterSave, pricing, default);

        reads.Should().Be(2);
        before.Uncertain.Should().BeTrue();
        beforeSave.Should().BeEmpty();
        after.Uncertain.Should().BeFalse();
        afterSave.Should().BeEmpty();
    }

    internal static AccessoryBagService.BagPageRow StoredPage(object[] written, Guid profile, int page, int count)
    {
        // Simulate Cassandra's timestamp precision on the actual values bound by SavePage.
        var stored = new DateTimeOffset(written.OfType<DateTime>().Single()).ToUnixTimeMilliseconds();
        var row = ProfileRow(profile, page, DateTimeOffset.FromUnixTimeMilliseconds(stored).UtcDateTime);
        row.PageCount = count;
        row.Accessories = written.OfType<string>().Single(s => s.StartsWith('['));
        row.InventoryFingerprint = written.OfType<string>().Single(s => !s.StartsWith('['));
        return row;
    }

    internal static AccessoryBagService RecordBagWrites(ICluster cluster, Action<object[]> onWrite)
    {
        var session = new Mock<ISession>();
        session.SetupGet(s => s.Cluster).Returns(cluster);
        var prepared = new Mock<PreparedStatement>();
        prepared.Setup(p => p.Bind(It.IsAny<object[]>())).Callback(onWrite)
            .Returns(new Mock<BoundStatement>().Object);
        session.Setup(s => s.PrepareAsync(It.IsAny<string>())).ReturnsAsync(prepared.Object);
        session.Setup(s => s.ExecuteAsync(It.IsAny<IStatement>(), It.IsAny<string>())).ReturnsAsync(new RowSet());
        // The driver needs a live cluster to create the schema. Exercise the real insert against the mock.
        var service = (AccessoryBagService)RuntimeHelpers.GetUninitializedObject(typeof(AccessoryBagService));
        typeof(AccessoryBagService).GetField("table", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(service, new Table<AccessoryBagService.BagPageRow>(session.Object));
        return service;
    }

    private static AccessoryBagService.BagPageRow Row(int page, int count, System.DateTime at, string tag) => new()
    {
        Page = page, PageCount = count, UpdatedAt = at,
        Accessories = Newtonsoft.Json.JsonConvert.SerializeObject(new List<BagAccessory> { new() { Tag = tag } })
    };

    /// <summary>chest slots followed by 36 inventory slots, all empty</summary>
    private static List<Item> BuildPage(int chestSlots)
        => Enumerable.Range(0, chestSlots + 36).Select(_ => new Item()).ToList();

    private static Item Accessory(string tag, string name, int tier, string modifier, string lore)
    {
        var attributes = new Dictionary<string, object> { ["tier"] = tier };
        if (modifier != null)
            attributes["modifier"] = modifier;
        return new Item { Tag = tag, ItemName = name, Description = lore, ExtraAttributes = attributes };
    }
}
