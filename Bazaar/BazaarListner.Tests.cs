using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Bazaar;

public class BazaarListnerTests
{
    [Test]
    public async Task Parse()
    {
        UpdateArgs args = GetArgs();
        var listener = new BazaarListener();
        await listener.Process(args);
        Assert.That(2, Is.EqualTo(args.currentState.BazaarOffers.Count));
        Assert.That(2640, Is.EqualTo(args.currentState.BazaarOffers[0].Amount));
        Assert.That(1820.9, Is.EqualTo(args.currentState.BazaarOffers[0].PricePerUnit));
        Assert.That(2, Is.EqualTo(args.currentState.BazaarOffers[0].Customers.Count));
        Assert.That(1501, Is.EqualTo(args.currentState.BazaarOffers[0].Customers[0].Amount));
        Assert.That("§b[MVP§2+§b] Terminator602", Is.EqualTo(args.currentState.BazaarOffers[0].Customers[0].PlayerName));
        Assert.That(139, Is.EqualTo(args.currentState.BazaarOffers[0].Customers[1].Amount));
        Assert.That("§a[VIP§6+§a] Luka_Daddy", Is.EqualTo(args.currentState.BazaarOffers[0].Customers[1].PlayerName));
        Assert.That(400, Is.EqualTo(args.currentState.BazaarOffers[1].Amount));
        Assert.That(25130.6, Is.EqualTo(args.currentState.BazaarOffers[1].PricePerUnit));
    }

    [Test]
    public async Task UpdateNotOverride()
    {
        UpdateArgs args = GetArgs();
        var time = new DateTime(2021, 1, 1) + TimeSpan.FromSeconds(Random.Shared.Next(1, 100000));
        var offer = new Offer()
        {
            Amount = 2640,
            ItemName = "Enchanted Rotten Flesh",
            PricePerUnit = 1820.9,
            IsSell = true,
            Created = time,
            Customers = new()
            {
                new()
                {
                    Amount = 1501,
                    PlayerName = "§b[MVP§2+§b] Terminator602",
                    TimeStamp = time
                },
            }
        };
        var offers = new List<Offer>()
        {
            offer,
            offer
        };
        args.currentState.BazaarOffers = offers;
        var listener = new BazaarListener();
        await listener.Process(args);
        var stored = args.currentState.BazaarOffers.First();
        Assert.That(BazaarListener.OrderKey(stored), Is.EqualTo(BazaarListener.OrderKey(offer)));
        Assert.That(stored.Created, Is.EqualTo(offer.Created));
        Assert.That(stored.Customers, Has.Count.EqualTo(2));
        Assert.That(stored.Customers[0].TimeStamp, Is.EqualTo(time), 
            "Customer timestamp should not be updated as previous time is more exact");
    }

    [Test]
    public async Task IgnoresNullHistoricalOffers()
    {
        var args = GetArgs();
        args.currentState.BazaarOffers.Add(null!);

        await new BazaarListener().Process(args);

        Assert.That(args.currentState.BazaarOffers, Has.Count.EqualTo(2));
    }

    [TestCase(1024, "1k/1k 100%!", 512, 1024, 512)]
    [TestCase(2000, "2k/2k 100%!", 1616, 2000, 384)]
    [TestCase(160, "91/160 (56.9%)", 91, 91, 0)]
    [TestCase(160, "", 0, 0, 0)]
    public async Task ExpiredLorePreservesFillAndClaimCounts(int amount, string fill, int claimable, int filled, int claimed)
    {
        var args = GetArgs();
        args.msg.ReceivedAt = DateTime.UtcNow;
        args.msg.Chest.Items = new() { new() {
            ItemName = "§a§lBUY §aAgatha's Coupon", Tag = "AGATHA_COUPON",
            Description = $"§7Order amount: §a{amount}§7x\nFilled: {fill}\nExpired!\n§7Price per unit: §69,673.0 coins\nYou have {claimable} items to claim!"
        } };
        await new BazaarListener().Process(args);
        var order = args.currentState.BazaarOffers.Single();
        var created = order.Created;
        args.msg.ReceivedAt = args.msg.ReceivedAt.AddSeconds(1);
        await new BazaarListener().Process(args);
        order = args.currentState.BazaarOffers.Single();
        Assert.That(order.IsExpired, Is.True);
        Assert.That(order.Created, Is.EqualTo(created));
        Assert.That(order.FilledAmount, Is.EqualTo(filled));
        Assert.That(order.ClaimedAmount, Is.EqualTo(claimed));
    }

    [Test]
    public async Task SwitchingProfilesPreservesOrderIdentityAndClaimsWithoutClosingOrders()
    {
        var args = GetArgs();
        var listener = new BazaarListener();
        var state = args.currentState;
        var original = state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        var start = DateTime.UtcNow.AddMinutes(-5);
        async Task Switch(Guid id, int minutes) => await new ProfileSwitchListener().Process(new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = start.AddMinutes(minutes),
                ChatBatch = ["Profile ID: " + id] }
        });
        args.msg.ReceivedAt = start;
        await listener.Process(args);
        var first = state.BazaarOffers[0];
        first.ClaimedAmount = 10;
        first.PendingObservedClaims = 3;
        await Switch(Guid.NewGuid(), 1);
        await listener.Process(args);
        Assert.That(state.BazaarOffers, Is.Empty, "ignore delayed uploads");
        args.msg.ReceivedAt = start.AddMinutes(2);
        await listener.Process(args);
        Assert.That(state.BazaarOffers[0].Created, Is.Not.EqualTo(first.Created));
        Assert.That(state.ClosedBazaarOffers, Is.Empty);
        await Switch(original, 3);
        args.msg.ReceivedAt = start.AddMinutes(4);
        await listener.Process(args);
        var restored = state.BazaarOffers[0];
        Assert.That(restored.Created, Is.EqualTo(first.Created));
        Assert.That(restored.ClaimedAmount, Is.EqualTo(10));
        Assert.That(restored.PendingObservedClaims, Is.EqualTo(3));
        Assert.That(restored.Customers[0].TimeStamp, Is.EqualTo(first.Customers[0].TimeStamp));
        Assert.That(state.ClosedBazaarOffers, Is.Empty);
    }

    [Test]
    public async Task ForeignMenuBeforeJoinCannotCloseOrReuseExistingOrders()
    {
        var args = GetArgs();
        var state = args.currentState;
        var listener = new BazaarListener();
        var now = DateTime.UtcNow;
        var apple = state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        state.ExtractedInfo.CurrentProfileName = "Apple";
        args.msg.ReceivedAt = now.AddSeconds(-5);
        await listener.Process(args);
        var first = state.BazaarOffers.First();
        first.ClaimedAmount = 10;
        args.msg.ReceivedAt = now.AddSeconds(-2);
        args.msg.Tab = ["Profile: Kiwi"];
        args.msg.Chest.Items.Clear();
        await listener.Process(args);
        Assert.That(state.ClosedBazaarOffers, Is.Empty);
        Assert.That(state.BazaarOffers.First(), Is.SameAs(first));
        await new ProfileSwitchListener().Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = now.AddSeconds(-3),
                ChatBatch = ["You are playing on profile: Kiwi", "Profile ID: " + Guid.NewGuid()] } });
        Assert.That(state.InactiveBazaarOrders[apple].Open.First().ClaimedAmount, Is.EqualTo(10));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ConfirmedOrdersStayWithTheirProfileEvenWhenTheJoinArrivesLate(bool newerInventory)
    {
        var args = GetArgs();
        var state = args.currentState;
        var apple = state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        state.ExtractedInfo.CurrentProfileName = "Apple";
        args.msg.Tab = ["Profile: Apple"];
        args.msg.ReceivedAt = DateTime.UtcNow.AddSeconds(-2);
        if (newerInventory)
            ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.Inventory, args.msg.ReceivedAt.AddSeconds(1));
        await new InventoryChangeUpdate().Process(args);
        var listener = new BazaarListener();
        await listener.Process(args);
        var original = state.BazaarOffers.ToList();
        Assert.That(original, Is.Not.Empty);
        await new ProfileSwitchListener().Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = args.msg.ReceivedAt.AddSeconds(-1),
                ChatBatch = ["You are playing on profile: Kiwi", "Profile ID: " + Guid.NewGuid()] } });
        Assert.That(state.DataReceivedAt.ContainsKey(ReceivedAtGuard.Inventory), Is.EqualTo(newerInventory));
        args.msg.Tab = ["Profile: Kiwi"];
        args.msg.ReceivedAt = DateTime.UtcNow;
        args.msg.Chest.Items.Clear();
        await listener.Process(args);
        Assert.That(state.InactiveBazaarOrders[apple].Open, Is.EqualTo(original));
        Assert.That(state.ClosedBazaarOffers, Is.Empty);
    }

    [Test]
    public async Task MenuOvertakingItsJoinDoesNotParkDuplicateIdentities()
    {
        var args = GetArgs();
        var state = args.currentState;
        state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        var listener = new BazaarListener();
        var now = DateTime.UtcNow;
        args.msg.ReceivedAt = now.AddSeconds(-2);
        await listener.Process(args);
        var created = state.BazaarOffers.Select(o => o.Created).ToArray();
        Assert.That(created, Is.Not.Empty);
        await new ProfileSwitchListener().Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = now.AddSeconds(-3),
                ChatBatch = ["Profile ID: " + Guid.NewGuid()] } });
        args.msg.ReceivedAt = now;
        await listener.Process(args);
        Assert.That(BazaarListener.AccountOrders(state).Select(o => o.Created), Is.EquivalentTo(created));
    }

    [Test]
    public async Task UnresolvedProfileDoesNotDuplicateParkedOrders()
    {
        var args = GetArgs();
        var state = args.currentState;
        var id = Guid.NewGuid();
        var listener = new BazaarListener();
        state.ExtractedInfo.CurrentProfileId = id;
        state.ExtractedInfo.CurrentProfileName = "Apple";
        args.msg.ReceivedAt = DateTime.UtcNow.AddMinutes(-1);
        await listener.Process(args);
        var original = state.BazaarOffers.ToList();
        var profile = new ProfileSwitchListener();
        await profile.Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Tab, ReceivedAt = DateTime.UtcNow.AddSeconds(-20), Tab = ["Profile: Kiwi"] } });
        Assert.That(state.ExtractedInfo.CurrentProfileId, Is.EqualTo(Guid.Empty));

        args.msg.ReceivedAt = DateTime.UtcNow;
        await listener.Process(args);
        Assert.That(state.BazaarOffers, Is.Empty);
        Assert.That(BazaarListener.AccountOrders(state), Is.EquivalentTo(original));

        var placed = new Offer { ItemName = "Coal", Created = DateTime.UtcNow };
        state.BazaarOffers.Add(placed);
        await profile.Process(new MockedUpdateArgs { currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ReceivedAt = DateTime.UtcNow,
                ChatBatch = ["You are playing on profile: Kiwi", "Profile ID: " + id] } });
        Assert.That(state.BazaarOffers, Is.EquivalentTo(original.Append(placed)));
    }

    [Test]
    public async Task MissingBuyOrderCostsStayOnTheProfileAndTimeOfTheMenu()
    {
        var args = GetArgs();
        var state = args.currentState;
        state.McInfo.Uuid = Guid.NewGuid();
        state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        state.BazaarOffers = [new Offer { ItemName = "Coal", Amount = 64, PricePerUnit = 5 }];
        args.msg.ReceivedAt = DateTime.UtcNow.AddSeconds(-10);
        args.msg.Chest.Items.Clear();
        await new BazaarListener().Process(args);

        Assert.That(BazaarListener.TryGetVanishingOrder(state, "Coal", 64, default, out var price), Is.True);
        Assert.That(price, Is.EqualTo(3200));
        Assert.That(BazaarListener.TryGetVanishingOrder(state, "Coal", 64, args.msg.ReceivedAt.AddSeconds(5), out _), Is.False);
        state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        Assert.That(BazaarListener.TryGetVanishingOrder(state, "Coal", 64, default, out _), Is.False);
    }

    [Test]
    public async Task MenuOlderThanClaimCannotRestoreRemovedOrder()
    {
        var args = GetArgs();
        args.msg.ReceivedAt = DateTime.UtcNow.AddSeconds(-1);
        args.currentState.BazaarUpdatedAt = DateTime.UtcNow;
        await new BazaarListener().Process(args);
        Assert.That(args.currentState.BazaarOffers, Is.Empty);
    }

    [TestCase("§e14 orders", 14)]
    [TestCase("§e14 §7+ §e7 orders", 21)]
    [TestCase("§e14 §7+ §e14 orders", 28)]
    public async Task CommunityShopReadsAccountLimit(string limitLore, int expected)
    {
        var args = ShopArgs("§dBazaar Flipper II", $"Account Upgrade\n\nManage more orders at the same time\nand reduce the Bazaar tax.\n\n§7Your Limit: {limitLore}\n§7Your Tax Rate: §61.125%\n\n§7Each tier: §e+7 orders §7& §6-0.125% tax\n\n§7Cost: §a100 Gems\nDuration: 10d\n\nAnother upgrade is underway!", 41);
        var offers = args.currentState.BazaarOffers;

        await new BazaarListener().Process(args);

        Assert.That(args.currentState.ExtractedInfo.ObservedBazaarOrderLimit, Is.EqualTo(expected));
        Assert.That(args.currentState.ExtractedInfo.BazaarOrderLimitPending, Is.Null);
        Assert.That(args.currentState.BazaarOffers, Is.SameAs(offers));
        Assert.That(args.currentState.BazaarObservedAt, Is.EqualTo(default(DateTime)));
    }

    [TestCase("I", 14, 21)]
    [TestCase("II", 21, 28)]
    public async Task CommunityShopReadsPendingAccountUpgrade(string tier, int current, int pending)
    {
        var args = ShopArgs("Account & Profile Upgrades", $"Upgrade your current profile and your\nSkyBlock account with permanent\nupgrades.\n\n§7Profile: §8Nothing going on!\n§7Account: §dBazaar Flipper {tier} §7(§e28 Minutes§7)\n\nClick to view!", 2);
        var listener = new BazaarListener();
        await listener.Process(args);

        args.currentState.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        args.msg.ReceivedAt = args.msg.ReceivedAt.AddSeconds(1);
        args.msg.Chest.Items[2].Description = "§7Profile: §8Nothing going on!";
        await listener.Process(args);

        var info = new ExtractedInfo(args.currentState.ExtractedInfo);
        Assert.That(info.ObservedBazaarOrderLimit, Is.EqualTo(current));
        Assert.That(info.BazaarOrderLimitPending, Is.EqualTo(pending));

        args.msg.ReceivedAt = args.msg.ReceivedAt.AddSeconds(1);
        args.msg.Chest.Items[2].Description = "§7Account: §8Nothing going on!";
        await listener.Process(args);
        Assert.That(args.currentState.ExtractedInfo.BazaarOrderLimitPending, Is.Null);
        Assert.That(args.currentState.ExtractedInfo.ObservedBazaarOrderLimit, Is.Null);

        args.msg.ReceivedAt = args.msg.ReceivedAt.AddSeconds(1);
        args.msg.Chest.Items[41] = new Item { ItemName = "Bazaar Flipper II", Description = $"Your Limit: 14 + {pending - 14} orders" };
        await listener.Process(args);
        Assert.That(args.currentState.ExtractedInfo.ObservedBazaarOrderLimit, Is.EqualTo(pending));
    }

    [TestCase("stale")]
    [TestCase("pre-login")]
    [TestCase("alpha")]
    [TestCase("unauthenticated")]
    [TestCase("anonymous")]
    [TestCase("disabled")]
    public async Task CommunityShopSkipsIneligibleObservations(string condition)
    {
        var args = ShopArgs("Bazaar Flipper I", "§7Your Limit: §e14 orders", 41);
        switch (condition)
        {
            case "stale":
                ReceivedAtGuard.TryClaim(args.currentState, ReceivedAtGuard.BazaarOrderLimit, args.msg.ReceivedAt.AddSeconds(1));
                break;
            case "pre-login":
                args.currentState.AuthenticatedSince = args.msg.ReceivedAt.AddSeconds(1);
                break;
            case "alpha":
                args.currentState.ExtractedInfo.OnAlphaNetwork = true;
                break;
            case "unauthenticated":
                args.msg.UserId = null;
                break;
            case "anonymous":
                args.msg.PlayerId = StateObject.AnonymousId;
                break;
            case "disabled":
                args.currentState.Settings.DisableBazaarTracking = true;
                break;
        }

        await new BazaarListener().Process(args);

        Assert.That(args.currentState.ExtractedInfo.ObservedBazaarOrderLimit, Is.Null);
    }

    private static UpdateArgs ShopArgs(string name, string lore, int slot)
    {
        var args = GetArgs();
        args.msg.Kind = UpdateMessage.UpdateKind.INVENTORY;
        args.msg.PlayerId = "player";
        args.msg.UserId = "user";
        args.msg.ReceivedAt = DateTime.UtcNow.AddMinutes(-1);
        args.msg.Chest.Name = "Community Shop";
        args.msg.Chest.Items = Enumerable.Range(0, 90).Select(_ => new Item()).ToList();
        args.msg.Chest.Items[slot] = new Item { ItemName = name, Description = lore };
        return args;
    }

    private static UpdateArgs GetArgs()
    {
        var args = new MockedUpdateArgs()
        {
            currentState = new(),
            msg = new UpdateMessage()
            {
                Chest = new ChestView()
                {
                    Name = "Your Bazaar Orders",
                    Items = new List<Item>(){
                        new Item(){
                            ItemName = "§6§lSELL §aEnchanted Rotten Flesh",
                            Description = """
§Worth 519k coins

§7Offer amount: §a2,640§7x
§7Filled: §6640§7/640 §a§l100%!

§8Expired!

§7Price per unit: §61,820.9 coins

§7Customers:
§8- §a1,501§7x §b[MVP§2+§b] Terminator602§f §819d ago
§8- §a139§7x §a[VIP§6+§a] Luka_Daddy§f §819d ago

§eYou have §6519,466 coins §eto claim!

§eClick to claim!
""",
Tag = "ROTTEN_FLESH"

                        },
                        new Item(){
                            ItemName="§a§lBUY §aWorm Membrane",
                            Description="§8Worth 10M coins\n\n§7Order amount: §a400§7x\n\n§7Price per unit: §625,130.6 coins\n\n§eClick to view options!"
                        }
                    }
                }
            }
        };
        args.AddService<ILogger<BazaarListener>>(NullLogger<BazaarListener>.Instance);
        return args;
    }
}
