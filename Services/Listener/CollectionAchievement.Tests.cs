using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class CollectionAchievementTests
{
    private static MockedUpdateArgs ArgsFor(StateObject state)
    {
        var args = new MockedUpdateArgs { currentState = state };
        args.AddService<IAchievementService>(new AchievementService());
        args.AddService<Microsoft.Extensions.Logging.ILogger<CollectionListener>>(NullLogger<CollectionListener>.Instance);
        return args;
    }

    [Test]
    public void MoreThanTwentyThousandOfAKind_UnlocksFarmer()
    {
        var args = ArgsFor(new StateObject());

        CollectionListener.UnlockCollectionAchievements(args, new Dictionary<string, int> { ["WHEAT"] = 20_001 });

        Assert.That(args.currentState.UnlockedAchievements, Does.Contain(Achievement.Farmer));
        Assert.That(args.currentState.UnlockedAchievements, Does.Not.Contain(Achievement.Collector));
    }

    [Test]
    public void ExactlyTwentyThousand_DoesNotUnlockFarmer()
    {
        var args = ArgsFor(new StateObject());

        CollectionListener.UnlockCollectionAchievements(args, new Dictionary<string, int> { ["WHEAT"] = 20_000 });

        Assert.That(args.currentState.UnlockedAchievements, Is.Empty);
    }

    /// <summary>Coin counts are no farmed items: a 600k purse gain in The Mist or a 686k bazaar purchase unlocked Farmer.</summary>
    [TestCase(Tasks.PseudoItems.PURSE_GAIN)]
    [TestCase(Tasks.PseudoItems.BAZAAR_PURCHASE)]
    public void CoinCounts_DoNotUnlockFarmer(string tag)
    {
        var args = ArgsFor(new StateObject());

        CollectionListener.UnlockCollectionAchievements(args, new Dictionary<string, int> { [tag] = 600_000, ["SORROW"] = 1 });

        Assert.That(args.currentState.UnlockedAchievements, Is.Empty);
    }

    [Test]
    public void ManySmallCounts_DoNotSumTowardsFarmerThreshold()
    {
        var args = ArgsFor(new StateObject());

        CollectionListener.UnlockCollectionAchievements(args, new Dictionary<string, int>
        {
            ["WHEAT"] = 10_000,
            ["CARROT"] = 10_000,
            ["POTATO"] = 10_000
        });

        Assert.That(args.currentState.UnlockedAchievements, Is.Empty);
    }

    [Test]
    public void FiftyDifferentItemKinds_UnlocksCollector()
    {
        var args = ArgsFor(new StateObject());
        var itemsCollected = Enumerable.Range(0, 50).ToDictionary(i => $"ITEM_{i}", i => 1);

        CollectionListener.UnlockCollectionAchievements(args, itemsCollected);

        Assert.That(args.currentState.UnlockedAchievements, Does.Contain(Achievement.Collector));
        Assert.That(args.currentState.UnlockedAchievements, Does.Not.Contain(Achievement.Farmer));
    }

    [Test]
    public void FortyNineDifferentItemKinds_DoesNotUnlockCollector()
    {
        var args = ArgsFor(new StateObject());
        var itemsCollected = Enumerable.Range(0, 49).ToDictionary(i => $"ITEM_{i}", i => 1);

        CollectionListener.UnlockCollectionAchievements(args, itemsCollected);

        Assert.That(args.currentState.UnlockedAchievements, Is.Empty);
    }

    [Test]
    public void PurchasesCurrencyAndSpentItemsDoNotCountAsCollections()
    {
        var args = ArgsFor(new StateObject());
        var items = Enumerable.Range(0, 49).ToDictionary(i => $"ITEM_{i}", i => 1);
        items[Tasks.PseudoItems.COPPER] = 30_000;
        items[Tasks.PseudoItems.BAZAAR_PURCHASE] = 100_000;
        items["WHEAT"] = -1;
        CollectionListener.UnlockCollectionAchievements(args, items);
        Assert.That(args.currentState.UnlockedAchievements, Is.Empty);
    }

    [TestCase(999_999_999L, 0)]
    [TestCase(1_000_000_000L, 1)]
    [TestCase(9_999_999_999L, 1)]
    [TestCase(10_000_000_000L, 2)]
    [TestCase(49_999_999_999L, 2)]
    [TestCase(50_000_000_000L, 3)]
    public async System.Threading.Tasks.Task DeepPocketsKeepsAllEarnedTiers(long purse, int tiers)
    {
        var args = ArgsFor(new StateObject());
        args.msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Scoreboard,
            Scoreboard = [CollectionListener.AlphaFooter, "Purse: 50,000,000,000"] };
        var listener = new CollectionListener();
        await listener.Process(args);
        Assert.That(args.currentState.UnlockedAchievements, Is.Empty);
        args.msg.Scoreboard = [CollectionListener.MainFooter, $"Purse: {purse}"];
        await listener.Process(args);
        args.msg.Scoreboard = ["Purse: 0"];
        await listener.Process(args);
        var all = new[] { Achievement.DeepPockets, Achievement.DeepPocketsTenBillion, Achievement.DeepPocketsFiftyBillion };
        Assert.That(args.currentState.UnlockedAchievements, Is.EquivalentTo(all.Take(tiers)));
    }

    [Test]
    public void BothThresholdsMet_UnlocksBothAchievements()
    {
        var args = ArgsFor(new StateObject());
        var itemsCollected = Enumerable.Range(0, 50).ToDictionary(i => $"ITEM_{i}", i => 1);
        itemsCollected["WHEAT"] = 25_000;

        CollectionListener.UnlockCollectionAchievements(args, itemsCollected);

        Assert.That(args.currentState.UnlockedAchievements, Does.Contain(Achievement.Collector));
        Assert.That(args.currentState.UnlockedAchievements, Does.Contain(Achievement.Farmer));
    }
}
