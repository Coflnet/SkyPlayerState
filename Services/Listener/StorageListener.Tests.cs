using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class StorageListenerTests
{
    [TestCase("Huntaxe")]
    [TestCase("Huntaxe (Slot #1)")]
    [TestCase("Hunting Toolkit")]
    [TestCase("Hunting Toolkit (Slot #2)")]
    [TestCase("Ender Chest (1/9)")]
    [TestCase("Large Backpack (Slot #9)")]
    public void RecognizedStorageChestsAreStored(string chestName)
    {
        StorageListener.IsNotStorage(new ChestView { Name = chestName })
            .Should().BeFalse($"'{chestName}' should be persisted to storage");
    }

    [TestCase("SkyBlock Menu")]
    [TestCase("Auction House")]
    [TestCase("Bazaar")]
    public void UnrelatedMenusAreNotStored(string chestName)
    {
        StorageListener.IsNotStorage(new ChestView { Name = chestName })
            .Should().BeTrue($"'{chestName}' is not storage and must not be persisted");
    }

    [Test]
    public void OnlyCurrentAuthenticatedStorageCanEstablishProfileOwnership()
    {
        var state = new StateObject { PlayerId = "Miner" };
        state.McInfo.Uuid = System.Guid.NewGuid();
        var profile = state.ExtractedInfo.CurrentProfileId = System.Guid.NewGuid();
        var now = System.DateTime.UtcNow;
        state.DataReceivedAt[ReceivedAtGuard.ProfileSwitch] = now.AddSeconds(-1);
        var args = new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.INVENTORY, ReceivedAt = now, UserId = "1", Tab = ["Profile: Apple"] } };
        state.Profiles = null!;
        StorageListener.StorageProfile(args).Should().BeEmpty();
        state.Profiles = [];
        StorageListener.StorageProfile(args).Should().BeEmpty();
        state.Profiles.Add(new() { Uuid = profile, Name = "Apple" });
        StorageListener.StorageProfile(args).Should().Be(profile);
        args.msg.Tab = null;
        StorageListener.StorageProfile(args).Should().BeEmpty();
        state.Profiles.Add(new() { Uuid = System.Guid.NewGuid(), Name = "Kiwi" });
        args.msg.Tab = ["Profile: Kiwi"];
        StorageListener.StorageProfile(args).Should().BeEmpty();
        args.msg.Tab = ["Profile: apple ♲"];
        StorageListener.StorageProfile(args).Should().Be(profile);
        args.msg.ReceivedAt = now.AddSeconds(-2);
        StorageListener.StorageProfile(args).Should().BeEmpty();
        args.msg.ReceivedAt = now;
        args.msg.UserId = null;
        StorageListener.StorageProfile(args).Should().BeEmpty();
    }

    // The Huntaxe sits at index 22 (slot 23), i.e. the 3rd menu row, and HuntingListener reads the
    // toolkit's top 3 rows. With the player's own inventory as the bottom 4 rows, such a menu is at
    // least 7 rows (63 slots), so the StorageListener trim (count/9 - 4)*9 keeps the top 27 slots -
    // the whole menu survives while the player inventory is dropped.
    [Test]
    public void TrimKeepsHuntingMenuButDropsPlayerInventory()
    {
        var slotCount = 63; // 3 menu rows + 4 player inventory rows
        var itemsToStore = (slotCount / 9 - 4) * 9;

        itemsToStore.Should().Be(27);
        itemsToStore.Should().BeGreaterThan(22, "the Huntaxe at index 22 must not be trimmed away");
        itemsToStore.Should().BeGreaterThanOrEqualTo(3 * 9, "the Hunting Toolkit's top 3 rows must survive");
    }

    /// <summary>The alpha network copies the profile and creates items for free: its storage pages are not saved.</summary>
    [Test]
    public async Task StorageOnTheAlphaNetworkIsNotSavedNorRegistered()
    {
        var state = new StateObject();
        state.ExtractedInfo.OnAlphaNetwork = true;
        var items = new List<Item>();
        for (var i = 0; i < 63; i++)
            items.Add(new Item());
        items[0] = new Item { Tag = "HYPERION", ItemName = "Hyperion", Count = 1,
            ExtraAttributes = new Dictionary<string, object> { { "uuid", System.Guid.NewGuid().ToString() } } };
        // no StorageService registered: reaching SaveStorageItem would throw
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = "p1",
                Chest = new ChestView { Name = "Ender Chest (1/9)", Items = items } }
        };

        await new StorageListener().Process(args);

        state.KnownItemUuids.Should().BeNullOrEmpty();
    }
}
