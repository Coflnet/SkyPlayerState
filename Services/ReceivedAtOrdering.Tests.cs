using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services.Gear;
using Coflnet.Sky.PlayerState.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// SkyApi can defer an inventory update, so an older one reaches the listeners after a newer one. Every last-write-wins
/// listener must keep the newer data (see <see cref="ReceivedAtGuard"/>); in-order updates still apply.
/// </summary>
public class ReceivedAtOrderingTests
{
    private static readonly DateTime Newer = new(2026, 12, 5, 12, 0, 6, DateTimeKind.Utc);
    private static readonly DateTime Older = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    private static MockedUpdateArgs Update(StateObject state, string chestName, List<Item> items, DateTime at) => new()
    {
        currentState = state,
        msg = new UpdateMessage
        {
            Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = "p1", ReceivedAt = at, UserId = "u1",
            Chest = new ChestView { Name = chestName, Items = items }
        }
    };

    private static Item Named(string tag, string name = "") => new() { Tag = tag, ItemName = name == "" ? tag : name, Count = 1 };

    private static List<Item> Slots(int count, params (int slot, Item item)[] set)
    {
        var items = Enumerable.Range(0, count).Select(_ => GearTestItems.Empty()).ToList();
        foreach (var (slot, item) in set)
            items[slot] = item;
        return items;
    }

    [Test]
    public void Guard_OlderIsRejectedEqualAndNewerApply()
    {
        var state = new StateObject();

        ReceivedAtGuard.TryClaim(state, "k", Newer).Should().BeTrue();
        ReceivedAtGuard.TryClaim(state, "k", Older).Should().BeFalse();
        ReceivedAtGuard.TryClaim(state, "k", Newer).Should().BeTrue();
        ReceivedAtGuard.TryClaim(state, "k", Newer.AddSeconds(1)).Should().BeTrue();
        state.DataReceivedAt["k"].Should().Be(Newer.AddSeconds(1));
    }

    [Test]
    public void Guard_DefaultReceivedAtIsUnknownAndAlwaysApplies()
    {
        var state = new StateObject();
        ReceivedAtGuard.TryClaim(state, "k", Newer);

        ReceivedAtGuard.TryClaim(state, "k", default).Should().BeTrue();
        state.DataReceivedAt["k"].Should().Be(Newer, "an unknown time must not move the stored one");
    }

    [Test]
    public void Guard_StateFromOlderBlobWithoutTheMapStillWorks()
    {
        var state = new StateObject { DataReceivedAt = null! };

        ReceivedAtGuard.TryClaim(state, "k", Newer).Should().BeTrue();
        ReceivedAtGuard.TryClaim(state, "k", Older).Should().BeFalse();
    }

    [Test]
    public void Guard_KeepsAtMostMaxTrackedKeys()
    {
        var state = new StateObject();
        for (var i = 0; i < ReceivedAtGuard.MaxTrackedKeys + 10; i++)
            ReceivedAtGuard.TryClaim(state, "k" + i, Older.AddSeconds(i));

        state.DataReceivedAt.Should().HaveCount(ReceivedAtGuard.MaxTrackedKeys);
        state.DataReceivedAt.Should().ContainKey("k" + (ReceivedAtGuard.MaxTrackedKeys + 9));
    }

    [Test]
    public void StateCopyKeepsTheReceivedTimes()
    {
        var state = new StateObject();
        ReceivedAtGuard.TryClaim(state, "k", Newer);

        new StateObject(state).DataReceivedAt["k"].Should().Be(Newer);
    }

    [Test]
    public async Task InventoryChange_OlderUploadKeepsTheNewerInventory()
    {
        var state = new StateObject();
        var listener = new InventoryChangeUpdate();
        await listener.Process(Update(state, "Inventory", Slots(46, (10, Named("NEWER"))), Newer));

        await listener.Process(Update(state, "Inventory", Slots(46, (10, Named("OLDER"))), Older));

        state.Inventory.Select(i => i.Tag).Should().Contain("NEWER").And.NotContain("OLDER");
    }

    [Test]
    public async Task InventoryChange_InOrderUploadsApply()
    {
        var state = new StateObject();
        var listener = new InventoryChangeUpdate();
        await listener.Process(Update(state, "Inventory", Slots(46, (10, Named("OLDER"))), Older));

        await listener.Process(Update(state, "Inventory", Slots(46, (10, Named("NEWER"))), Newer));

        state.Inventory.Select(i => i.Tag).Should().Contain("NEWER").And.NotContain("OLDER");
    }

    [Test]
    public async Task RecentViews_OlderViewIsNotQueuedAndFlagged_SoNoTradeOrDiffUsesIt()
    {
        var state = new StateObject();
        var newer = Update(state, "You                  Bob", Slots(54, (10, Named("NEWER_TRADE"))), Newer);
        var older = Update(state, "You                  Bob", Slots(54, (10, Named("OLDER_TRADE"))), Older);
        await new RecentViewsUpdate().Process(newer);

        await new RecentViewsUpdate().Process(older);

        older.OutOfOrderView.Should().BeTrue();
        newer.OutOfOrderView.Should().BeFalse();
        state.RecentViews.Should().ContainSingle().Which.Items[10].Tag.Should().Be("NEWER_TRADE");
    }

    [Test]
    public async Task RecentViews_InOrderViewsAreQueued()
    {
        var state = new StateObject();
        var first = Update(state, "A", new(), Older);
        var second = Update(state, "B", new(), Newer);

        await new RecentViewsUpdate().Process(first);
        await new RecentViewsUpdate().Process(second);

        state.RecentViews.Select(v => v.Name).Should().Equal("A", "B");
        second.OutOfOrderView.Should().BeFalse();
    }

    [Test]
    public async Task ItemDiff_OutOfOrderViewBooksNothing_InOrderViewBooksTheGain()
    {
        var state = new StateObject();
        async Task View(string tag, int count, DateTime at)
        {
            var args = Update(state, "", new() { new Item { Tag = tag, ItemName = tag, Count = count } }, at);
            args.AddService<Microsoft.Extensions.Logging.ILogger<CollectionListener>>(NullLogger<CollectionListener>.Instance);
            await new RecentViewsUpdate().Process(args);
            await new CollectionListener().Process(args);
        }
        await View("COAL", 5, Newer);
        await View("COAL", 1, Older); // older view with fewer items: would look like a loss against the newer one
        state.ItemsCollectedRecently.Should().BeEmpty();

        await View("COAL", 9, Newer.AddSeconds(5));

        state.ItemsCollectedRecently.GetValueOrDefault("COAL").Should().Be(4);
    }

    private static Item Pet(string name, bool active) => new()
    {
        ItemName = "§6[Lvl 50] " + name, Tag = "PET_" + name.ToUpper(),
        ExtraAttributes = new() { ["petInfo"] = Newtonsoft.Json.Linq.JObject.FromObject(new { type = name.ToUpper(), tier = "LEGENDARY", active }) }
    };

    [Test]
    public async Task ActivePet_OlderPetsMenuKeepsTheNewerPets()
    {
        var state = new StateObject();
        var listener = new ActivePetListener();
        await listener.Process(Update(state, "Pets", new() { Pet("Wolf", true) }, Newer));

        await listener.Process(Update(state, "Pets", new() { Pet("Cat", true) }, Older));

        state.ExtractedInfo.Pets!.Single().Type.Should().Be("WOLF");
        state.ExtractedInfo.ActivePet!.Name.Should().Contain("Wolf");
    }

    [Test]
    public async Task ActivePet_InOrderPetsMenuApplies()
    {
        var state = new StateObject();
        var listener = new ActivePetListener();
        await listener.Process(Update(state, "Pets", new() { Pet("Cat", true) }, Older));

        await listener.Process(Update(state, "Pets", new() { Pet("Wolf", true) }, Newer));

        state.ExtractedInfo.Pets!.Single().Type.Should().Be("WOLF");
    }

    [Test]
    public async Task ProfileSwitch_InvalidatesPetReadingsAndRejectsLateUploadsFromThePreviousProfile()
    {
        var state = new StateObject();
        state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        var menu = new ActivePetListener();
        Task ReadTab(string pet, DateTime at) => new TabStatsListener().Process(new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, ReceivedAt = at, Tab = [$" [Lvl 50] {pet}"] }
        });

        await menu.Process(Update(state, "Pets", [Pet("Wolf", true)], Older));
        await ReadTab("Wolf", Older);
        state.ExtractedInfo.LivePet!.Tier.Should().Be("LEGENDARY");
        state.ExtractedInfo.MiningGear = new();
        state.ExtractedInfo.GatheringArmorSets = new();
        state.ExtractedInfo.GatheringGear = new();

        await new ProfileSwitchListener().Process(new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage
            {
                Kind = UpdateMessage.UpdateKind.CHAT,
                ReceivedAt = Newer,
                ChatBatch = ["You are playing on profile: Pear", $"Profile ID: {Guid.NewGuid()}"]
            }
        });
        await menu.Process(Update(state, "Pets", [Pet("Cat", true)], Newer.AddSeconds(-1)));
        await ReadTab("Cat", Newer.AddSeconds(-1));

        ReceivedAtGuard.CurrentProfileReadingAt(state, ReceivedAtGuard.ProfilePets).Should().BeNull();
        ReceivedAtGuard.CurrentProfileReadingAt(state, ReceivedAtGuard.LivePet).Should().BeNull();
        await new GearSnapshotListener().Process(Update(state, "Pets", [Pet("Wolf", true)], Newer.AddSeconds(-1)));
        state.ExtractedInfo.Pets.Should().BeNull();
        state.ExtractedInfo.LivePet.Should().BeNull();
        state.ExtractedInfo.CurrentGear.Should().BeNull();
        state.ExtractedInfo.MiningGear.Should().BeNull();
        state.ExtractedInfo.GatheringArmorSets.Should().BeNull();
        state.ExtractedInfo.GatheringGear.Should().BeNull();

        await ReadTab("Wolf", Newer.AddSeconds(1));
        state.ExtractedInfo.CurrentGear!.Pet!.Tier.Should().BeNull();
        state.ExtractedInfo.LivePet!.Tier.Should().BeNull("the tab cannot take its rarity from the previous profile's menu");
        await menu.Process(Update(state, "Pets", [Pet("Cat", true)], Newer.AddSeconds(2)));
        await ReadTab("Cat", Newer.AddSeconds(3));

        ReceivedAtGuard.CurrentProfileReadingAt(state, ReceivedAtGuard.ProfilePets).Should().Be(Newer.AddSeconds(2));
        ReceivedAtGuard.CurrentProfileReadingAt(state, ReceivedAtGuard.LivePet).Should().Be(Newer.AddSeconds(3));
        state.ExtractedInfo.LivePet!.Type.Should().Be("CAT");
        state.ExtractedInfo.LivePet.Tier.Should().Be("LEGENDARY");
    }

    private static List<Item> WornMenu(string helmet)
        => GearTestItems.ChestView(new Dictionary<int, Item> { [11] = GearTestItems.Armor(helmet, "HELMET") });

    [Test]
    public async Task GearSnapshot_OlderWornMenuKeepsTheNewerGear()
    {
        var state = new StateObject();
        var listener = new GearSnapshotListener();
        await listener.Process(Update(state, "Stats & Equipment", WornMenu("NEW_HELMET"), Newer));

        await listener.Process(Update(state, "Stats & Equipment", WornMenu("OLD_HELMET"), Older));

        var gear = state.ExtractedInfo.CurrentGear!;
        gear.Slots[GearSnapshot.Helmet].Tag.Should().Be("NEW_HELMET");
        gear.ArmorAt.Should().Be(Newer);
    }

    [Test]
    public async Task GearSnapshot_InOrderWornMenuApplies()
    {
        var state = new StateObject();
        var listener = new GearSnapshotListener();
        await listener.Process(Update(state, "Stats & Equipment", WornMenu("OLD_HELMET"), Older));

        await listener.Process(Update(state, "Stats & Equipment", WornMenu("NEW_HELMET"), Newer));

        state.ExtractedInfo.CurrentGear!.Slots[GearSnapshot.Helmet].Tag.Should().Be("NEW_HELMET");
    }

    [Test]
    public async Task GearSnapshot_OlderInventoryKeepsTheNewerBait()
    {
        var state = new StateObject();
        var listener = new GearSnapshotListener();
        var bait = new Item { Tag = "CARROT_BAIT", ItemName = "Carrot Bait", Count = 1, Description = "\n§f§lCOMMON BAIT" };
        await listener.Process(Update(state, "Crafting", GearTestItems.BareInventory(), Newer));
        var withBait = GearTestItems.BareInventory();
        withBait[20] = bait;

        await listener.Process(Update(state, "Crafting", withBait, Older));

        state.ExtractedInfo.CurrentGear!.Bait.Should().BeEmpty();
        state.ExtractedInfo.CurrentGear.BaitAt.Should().Be(Newer);
    }

    private static Item ForgeBar(string tag) => new() { Tag = tag, ItemName = tag, Description = "§7Time Remaining: §a55m 6s" };

    [Test]
    public async Task Forge_OlderMenuKeepsTheNewerSlots()
    {
        var state = new StateObject();
        var listener = new ForgeListener();
        await listener.Process(Update(state, "The Forge", Slots(54, (0, ForgeBar("NEWER_BAR"))), Newer));

        await listener.Process(Update(state, "The Forge", Slots(54, (0, ForgeBar("OLDER_BAR"))), Older));

        state.ExtractedInfo.ForgeItems!.Select(f => f!.Tag).Should().Equal("NEWER_BAR");
    }

    [Test]
    public async Task Forge_InOrderMenuApplies()
    {
        var state = new StateObject();
        var listener = new ForgeListener();
        await listener.Process(Update(state, "The Forge", Slots(54, (0, ForgeBar("OLDER_BAR"))), Older));

        await listener.Process(Update(state, "The Forge", Slots(54, (0, ForgeBar("NEWER_BAR"))), Newer));

        state.ExtractedInfo.ForgeItems!.Select(f => f!.Tag).Should().Equal("NEWER_BAR");
    }

    [Test]
    public async Task Kat_OlderEmptyViewDoesNotReplaceTheNewerStatus()
    {
        var state = new StateObject();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = true, ItemName = "Wolf" };
        ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.KatStatus, Newer);
        var emptyKat = Update(state, "Pet Sitter", Slots(54, (13, new Item { ItemName = "Nothing" })), Older);
        emptyKat.AddService<Microsoft.Extensions.Logging.ILogger<KatInventoryListener>>(NullLogger<KatInventoryListener>.Instance);

        await new KatInventoryListener().Process(emptyKat);

        state.ExtractedInfo.KatStatus!.IsKatActive.Should().BeTrue();
    }

    [Test]
    public async Task Kat_InOrderEmptyViewClearsTheStatus()
    {
        var state = new StateObject();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = true, ItemName = "Wolf" };
        var emptyKat = Update(state, "Pet Sitter", Slots(54, (13, new Item { ItemName = "Nothing" })), Newer);
        emptyKat.AddService<Microsoft.Extensions.Logging.ILogger<KatInventoryListener>>(NullLogger<KatInventoryListener>.Instance);

        await new KatInventoryListener().Process(emptyKat);

        state.ExtractedInfo.KatStatus!.IsKatActive.Should().BeFalse();
    }

    private static List<Item> AttributeMenu(string roman)
        => Slots(54, (0, new Item { ItemName = "§aFire Shard " + roman, Description = "Enabled: yes" }));

    [Test]
    public async Task Attributes_OlderMenuKeepsTheNewerLevel()
    {
        var state = new StateObject();
        var listener = new AttributeMenuListener();
        await listener.Process(Update(state, "Attribute Menu", AttributeMenu("V"), Newer));

        await listener.Process(Update(state, "Attribute Menu", AttributeMenu("III"), Older));

        state.ExtractedInfo.AttributeLevel!["Fire Shard"].Should().Be(5);
    }

    [Test]
    public async Task Attributes_InOrderMenuApplies()
    {
        var state = new StateObject();
        var listener = new AttributeMenuListener();
        await listener.Process(Update(state, "Attribute Menu", AttributeMenu("III"), Older));

        await listener.Process(Update(state, "Attribute Menu", AttributeMenu("V"), Newer));

        state.ExtractedInfo.AttributeLevel!["Fire Shard"].Should().Be(5);
    }

    [Test]
    public async Task BoosterCookie_OlderMenuKeepsTheNewerExpiry()
    {
        var state = new StateObject();
        var listener = new BoosterCookieExtractor();
        List<Item> Menu(string duration) => Slots(54, (0, new Item { ItemName = "§6Booster Cookie", Description = "§7Duration: §a" + duration }));
        await listener.Process(Update(state, "SkyBlock Menu", Menu("1d 0h 0m 0s"), Newer));
        var stored = state.ExtractedInfo.BoosterCookieExpires;
        stored.Should().NotBe(default);

        await listener.Process(Update(state, "SkyBlock Menu", Menu("5d 0h 0m 0s"), Older));

        state.ExtractedInfo.BoosterCookieExpires.Should().Be(stored);
    }

    [Test]
    public async Task Hunting_OlderMenusKeepTheNewerItems()
    {
        var state = new StateObject();
        var listener = new HuntingListener();
        await listener.Process(Update(state, "Huntaxe", Slots(54, (22, Named("NEW_WEAPON"))), Newer));
        await listener.Process(Update(state, "Hunting Toolkit", Slots(54, (0, Named("NEW_TOOL"))), Newer));

        await listener.Process(Update(state, "Huntaxe", Slots(54, (22, Named("OLD_WEAPON"))), Older));
        await listener.Process(Update(state, "Hunting Toolkit", Slots(54, (0, Named("OLD_TOOL"))), Older));

        state.ExtractedInfo.WeaponInHuntaxe!.Tag.Should().Be("NEW_WEAPON");
        state.ExtractedInfo.HuntingToolkitItems.Select(i => i.Tag).Should().Equal("NEW_TOOL");
    }

    [Test]
    public async Task Hunting_InOrderMenusApply()
    {
        var state = new StateObject();
        var listener = new HuntingListener();
        await listener.Process(Update(state, "Huntaxe", Slots(54, (22, Named("OLD_WEAPON"))), Older));

        await listener.Process(Update(state, "Huntaxe", Slots(54, (22, Named("NEW_WEAPON"))), Newer));

        state.ExtractedInfo.WeaponInHuntaxe!.Tag.Should().Be("NEW_WEAPON");
    }

    [Test]
    public async Task Election_OlderMenuKeepsTheNewerVote()
    {
        var state = new StateObject();
        state.ExtractedInfo.PlayerElectionVote = new PlayerElectionVote { VotedFor = "Newer" };
        ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.ElectionVote, Newer);
        var args = Update(state, "Player Election", Slots(54), Older);
        args.msg.UserId = null;

        await new PlayerElectionListener().Process(args);

        state.ExtractedInfo.PlayerElectionVote!.VotedFor.Should().Be("Newer");
    }

    [Test]
    public async Task PowderReading_OlderReadingKeepsTheBaseline_SoTheNextOneBooksNoPhantomGain()
    {
        var state = new StateObject();
        void Track(int mithril, DateTime at)
            => PowderTracker.Track(Update(state, "Heart of the Mountain", new(), at),
                new Dictionary<string, int> { [PowderTab.MithrilTag] = mithril }, "Banana", NullLogger.Instance);
        Track(1000, Older.AddSeconds(-30));
        Track(1500, Newer);

        Track(1000, Older); // deferred, older than the 1500 reading
        Track(1500, Newer.AddSeconds(10));

        state.ExtractedInfo.PowderSeenAt.Should().Be(Newer.AddSeconds(10));
        state.ItemsCollectedRecently.GetValueOrDefault(PowderTab.MithrilTag).Should().Be(500, "only the 1000 to 1500 gain, no second one");
    }

    [Test]
    public void PlayerStats_OlderReadingDoesNotMovePlayerStatsAtBack()
    {
        var info = new ExtractedInfo();
        PlayerStatsListener.Merge(info, new() { ["Strength"] = 100 }, Newer);

        PlayerStatsListener.Merge(info, new() { ["Strength"] = 90 }, Older);

        info.PlayerStatsAt.Should().Be(Newer);
        info.PlayerStats!["Strength"].Should().Be(100);
    }

    [Test]
    public async Task Storage_OlderViewOfTheSameChestIsNotSaved_InOrderViewIs()
    {
        var state = new StateObject();
        var items = Slots(63, (0, Named("STUFF")));
        // no StorageService registered: reaching the save throws
        await Update(state, "Ender Chest (1/9)", items, Newer).Invoking(a => new StorageListener().Process(a)).Should().ThrowAsync<Exception>().WithMessage("*StorageService*");

        await new StorageListener().Process(Update(state, "Ender Chest (1/9)", items, Older));
        var inOrder = () => new StorageListener().Process(Update(state, "Ender Chest (1/9)", items, Newer.AddSeconds(1)));

        await inOrder.Should().ThrowAsync<Exception>("the save is reached for an in-order view").WithMessage("*StorageService*");
    }

    [Test]
    public async Task AccessoryBag_OlderPageIsNotSaved_InOrderPageIs()
    {
        var state = new StateObject();
        state.McInfo.Uuid = Guid.NewGuid();
        var items = Slots(90, (0, Named("TALISMAN")));
        await ((Func<Task>)(() => new AccessoryBagListener().Process(Update(state, "Accessory Bag (1/2)", items, Newer)))).Should().ThrowAsync<Exception>().WithMessage("*AccessoryBagService*");

        await new AccessoryBagListener().Process(Update(state, "Accessory Bag (1/2)", items, Older));
        var inOrder = () => new AccessoryBagListener().Process(Update(state, "Accessory Bag (1/2)", items, Newer.AddSeconds(1)));

        await inOrder.Should().ThrowAsync<Exception>("the save is reached for an in-order page").WithMessage("*AccessoryBagService*");
    }

    [Test]
    public async Task Skills_OlderMenuIsNotSaved_InOrderMenuIs()
    {
        var state = new StateObject();
        var items = Slots(54, (19, new Item { ItemName = "§aFarming V" }));
        await ((Func<Task>)(() => new SkillListener().Process(Update(state, "Your Skills", items, Newer)))).Should().ThrowAsync<Exception>().WithMessage("*SkillService*");

        (state.DataReceivedAt?.ContainsKey(ReceivedAtGuard.Skills) == true).Should().BeFalse("the failed write must be retriable");
        ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.Skills, Newer); // simulate a successful retry
        await new SkillListener().Process(Update(state, "Your Skills", items, Older));
        var inOrder = () => new SkillListener().Process(Update(state, "Your Skills", items, Newer.AddSeconds(1)));

        await inOrder.Should().ThrowAsync<Exception>("the save is reached for an in-order menu").WithMessage("*SkillService*");
    }

    [Test]
    public async Task TradeInfo_OutOfOrderViewIsNotComparedToThePreviousTradeWindow()
    {
        var state = new StateObject();
        const string title = "You                  Bob";
        var first = Named("SWORD");
        var changed = Named("SWORD");
        changed.Description = "Sharpness V";
        state.RecentViews.Enqueue(Update(state, title, Slots(54, (5, first)), DateTime.UtcNow).msg.Chest);
        var args = new TradeArgs
        {
            currentState = state,
            msg = Update(state, title, Slots(54, (5, changed)), DateTime.UtcNow).msg,
            OutOfOrderView = true
        };
        var listener = new TradeInfoListener();
        await listener.Process(args);
        args.Messages.Should().BeEmpty();

        args.OutOfOrderView = false;
        state.RecentViews.Enqueue(args.msg.Chest);
        await listener.Process(args);
        args.Messages.Should().ContainSingle().Which.Should().Contain("Sharpness V");

        state.RecentViews.Enqueue(args.msg.Chest);
        await listener.Process(args);
        args.Messages.Should().HaveCount(1, "an unchanged offer should not repeat");

        args.msg = Update(state, "You                  Alice", Slots(54, (5, changed)), DateTime.UtcNow).msg;
        state.RecentViews.Enqueue(args.msg.Chest);
        await listener.Process(args);
        args.Messages.Should().HaveCount(2, "another player can offer the same item");
    }

    [Test]
    public async Task TradeInfo_CoinsKeepSubscriptionSourceWithoutAnItemLink()
    {
        var coins = new Item { ItemName = "§61,000 coins", Count = 1 };
        var state = new StateObject();
        var args = new TradeArgs
        {
            currentState = state,
            msg = Update(state, "You                  Bob", Slots(54, (5, coins)), DateTime.UtcNow).msg
        };
        await new TradeInfoListener().Process(args);
        args.Messages.Should().ContainSingle().Which.Should().Be(coins.ItemName);
        args.Link.Should().BeNull();
    }

    private class TradeArgs : UpdateArgs
    {
        public List<string> Messages { get; } = new();
        public string? Link;
        public override void SendMessage(string text, string? clickAction, string? source, object? data)
        {
            source.Should().Be("open on website");
            Link = clickAction;
            Messages.Add(Newtonsoft.Json.Linq.JObject.FromObject(data!)["hover"]!.ToString());
        }
    }

    [Test]
    public void Guard_StampFromAFastClockIsClampedSoRealUpdatesStillApply()
    {
        var state = new StateObject();
        ReceivedAtGuard.TryClaim(state, "k", DateTime.UtcNow.AddHours(1)).Should().BeTrue();

        state.DataReceivedAt["k"].Should().BeBefore(DateTime.UtcNow.AddSeconds(10));
        ReceivedAtGuard.TryClaim(state, "k", DateTime.UtcNow.AddSeconds(6)).Should().BeTrue();
    }

    [Test]
    public void StateObject_DataReceivedAtIsNotSerializedToRest()
    {
        var state = new StateObject();
        ReceivedAtGuard.TryClaim(state, "k", Newer);

        var json = System.Text.Json.JsonSerializer.Serialize(state, new System.Text.Json.JsonSerializerOptions { IncludeFields = true });

        json.Should().NotContain("DataReceivedAt");
    }

    private static MockedUpdateArgs Chat(StateObject state, string line, DateTime at) => new()
    {
        currentState = state,
        msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = at, ChatBatch = new() { line } }
    };

    [Test]
    public async Task Kat_OlderMenuViewDoesNotUndoANewerChatWrite()
    {
        var state = new StateObject();
        await new KatChatListener().Process(Chat(state, "[NPC] Kat: I'm currently taking care of your Wolf!", Newer));
        state.ExtractedInfo.KatStatus!.IsKatActive.Should().BeTrue();
        var emptyKat = Update(state, "Pet Sitter", Slots(54, (13, new Item { ItemName = "Nothing" })), Older);
        emptyKat.AddService<Microsoft.Extensions.Logging.ILogger<KatInventoryListener>>(NullLogger<KatInventoryListener>.Instance);

        await new KatInventoryListener().Process(emptyKat);

        state.ExtractedInfo.KatStatus!.IsKatActive.Should().BeTrue();
    }

    [Test]
    public async Task Kat_OlderChatDoesNotUndoANewerMenuView()
    {
        var state = new StateObject();
        var emptyKat = Update(state, "Pet Sitter", Slots(54, (13, new Item { ItemName = "Nothing" })), Newer);
        emptyKat.AddService<Microsoft.Extensions.Logging.ILogger<KatInventoryListener>>(NullLogger<KatInventoryListener>.Instance);
        await new KatInventoryListener().Process(emptyKat);

        await new KatChatListener().Process(Chat(state, "[NPC] Kat: I'm currently taking care of your Wolf!", Older));

        state.ExtractedInfo.KatStatus!.IsKatActive.Should().BeFalse();
    }

    [Test]
    public async Task Kat_InOrderChatApplies()
    {
        var state = new StateObject();
        await new KatChatListener().Process(Chat(state, "[NPC] Kat: I'm currently taking care of your Wolf!", Older));

        await new KatChatListener().Process(Chat(state, "[NPC] Kat: If you have any other pets you'd like to upgrade", Newer));

        state.ExtractedInfo.KatStatus!.IsKatActive.Should().BeFalse();
    }

    private static MockedUpdateArgs TabUpdate(StateObject state, string footer, DateTime at) => new()
    {
        currentState = state,
        msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, ReceivedAt = at, Tab = new[] { TabListUpdate.FooterPrefix + footer } }
    };

    [Test]
    public async Task BoosterCookie_OlderMenuDoesNotUndoANewerTabFooter_AndOlderFooterDoesNotUndoANewerMenu()
    {
        var footer = "Cookie Buff\n§r§7Remaining: §a2d 0h 0m 0s";
        var state = new StateObject();
        await new TabListUpdate().Process(TabUpdate(state, footer, Newer));
        var stored = state.ExtractedInfo.BoosterCookieExpires;
        stored.Should().NotBe(default);
        var menu = Update(state, "SkyBlock Menu", Slots(54, (0, new Item { ItemName = "§6Booster Cookie", Description = "§7Duration: §a9d 0h 0m 0s" })), Older);

        await new BoosterCookieExtractor().Process(menu);

        state.ExtractedInfo.BoosterCookieExpires.Should().Be(stored);
        var other = new StateObject();
        await new BoosterCookieExtractor().Process(Update(other, "SkyBlock Menu", Slots(54, (0, new Item { ItemName = "§6Booster Cookie", Description = "§7Duration: §a9d 0h 0m 0s" })), Newer));
        var menuValue = other.ExtractedInfo.BoosterCookieExpires;

        await new TabListUpdate().Process(TabUpdate(other, footer, Older));

        other.ExtractedInfo.BoosterCookieExpires.Should().Be(menuValue);
    }

    [Test]
    public async Task Forge_ExpiryCountsFromTheRequestStartNotFromProcessing()
    {
        var state = new StateObject();
        var started = DateTime.UtcNow.AddSeconds(-6);

        await new ForgeListener().Process(Update(state, "The Forge", Slots(54, (0, ForgeBar("BAR"))), started));

        state.ExtractedInfo.ForgeItems![0]!.ForgeEnd.Should().BeCloseTo(started.AddMinutes(55).AddSeconds(6), TimeSpan.FromMilliseconds(5));
    }

    [Test]
    public async Task Forge_FutureReceivedAtFallsBackToNow()
    {
        var state = new StateObject();

        await new ForgeListener().Process(Update(state, "The Forge", Slots(54, (0, ForgeBar("BAR"))), DateTime.UtcNow.AddHours(1)));

        state.ExtractedInfo.ForgeItems![0]!.ForgeEnd.Should().BeCloseTo(DateTime.UtcNow.AddMinutes(55).AddSeconds(6), TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task BoosterCookie_ExpiryCountsFromTheRequestStart()
    {
        var state = new StateObject();
        var started = DateTime.UtcNow.AddSeconds(-6);
        var menu = Slots(54, (0, new Item { ItemName = "§6Booster Cookie", Description = "§7Duration: §a1d 0h 0m 0s" }));

        await new BoosterCookieExtractor().Process(Update(state, "SkyBlock Menu", menu, started));

        state.ExtractedInfo.BoosterCookieExpires.Should().BeCloseTo(started.AddDays(1), TimeSpan.FromMilliseconds(5));
    }
}
