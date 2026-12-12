#nullable disable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tests;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Batch 4 audit, Ghosts in The Mist: kill coins (about 7M/h claimed) went to the purse untracked. Purse gains between two
/// scoreboard readings in a mob grind zone are booked as evidence now, and other coin sources mark the period.
/// </summary>
public class KillCoinTrackerTests
{
    private const string Server = "m12AB";

    [TearDown]
    public void Reset() => ScheduledChanges.SetNowForTest(null);

    [Test]
    public async Task PurseGainInTheMist_IsBookedAsPurseGain()
    {
        var state = Grinding("The Mist", purse: 1_000_000);

        await Scoreboard(state, "The Mist", "1,030,000");

        state.ItemsCollectedRecently.Should().BeEquivalentTo(new Dictionary<string, int> { [PseudoItems.PURSE_GAIN] = 30_000 });
        state.ExtractedInfo.Purse.Should().Be(1_030_000);
    }

    [Test]
    public async Task PurseJumpFasterThanAnyGrind_MarksACoinSource()
    {
        // 2M in 20 seconds is 360M/h: a sale or a withdrawal, not kills
        var state = Grinding("The Mist", purse: 1_000_000);

        await Scoreboard(state, "The Mist", "3,000,000");

        state.ItemsCollectedRecently.Should().BeEquivalentTo(new Dictionary<string, int> { [PseudoItems.COIN_SOURCE] = 1 });
    }

    [TestCase("Village", "Village", Server, Description = "no mob grind zone")]
    [TestCase("The Mist", "Royal Mines", Server, Description = "zone change between the readings")]
    [TestCase("The Mist", "The Mist", "m99ZZ", Description = "server change between the readings")]
    public async Task GainOutsideAGrindOrAcrossAChange_IsNotBooked(string previousZone, string zone, string server)
    {
        var state = Grinding(previousZone, purse: 1_000_000);

        await Scoreboard(state, zone, "1,030,000", server);

        state.ItemsCollectedRecently.Should().NotContainKey(PseudoItems.PURSE_GAIN);
    }

    [Test]
    public async Task StaleBaseline_UnknownPurse_ADecreaseOrBeforeTheStart_BookNothing()
    {
        var stale = Grinding("The Mist", purse: 1_000_000);
        stale.ExtractedInfo.CurrentLocationSeenAt = DateTime.UtcNow - KillCoinTracker.MaxReadingGap - TimeSpan.FromSeconds(1);
        await Scoreboard(stale, "The Mist", "1,030,000");
        var unknown = Grinding("The Mist", purse: 0);
        await Scoreboard(unknown, "The Mist", "1,030,000");
        var spent = Grinding("The Mist", purse: 1_000_000);
        await Scoreboard(spent, "The Mist", "990,000");
        var early = Grinding("The Mist", purse: 1_000_000);
        ScheduledChanges.SetNowForTest(ScheduledChanges.KillCoinsFrom.AddTicks(-1));
        await Scoreboard(early, "The Mist", "1,030,000");

        foreach (var state in new[] { stale, unknown, spent, early })
            state.ItemsCollectedRecently.Should().BeEmpty();
    }

    [TestCase("Bank")]
    [TestCase("Personal Bank Account")]
    [TestCase("Bazaar ➜ Mining")]
    [TestCase("Auction House")]
    [TestCase("You                  Trader")]
    [TestCase("Mine Merchant Shop")]
    public async Task CoinViewInAGrindZone_MarksACoinSource(string viewName)
    {
        var state = Grinding("The Mist", purse: 1_000_000);

        await View(state, viewName);

        state.ItemsCollectedRecently.Should().ContainKey(PseudoItems.COIN_SOURCE);
    }

    /// <summary>
    /// A withdrawal seen at the end of one stored period whose coins reach the scoreboard in the next period: the gain is a
    /// coin source too, without extending the aftermath for the grind that follows.
    /// </summary>
    [Test]
    public async Task PurseGainRightAfterACoinSource_InTheNextPeriod_IsNoKillCoins()
    {
        var state = Grinding("The Mist", purse: 1_000_000);
        await View(state, "Personal Bank Account");
        var markedAt = state.ExtractedInfo.LastCoinSourceAt;
        state.ItemsCollectedRecently.Clear(); // the period was stored

        await Scoreboard(state, "The Mist", "1,030,000");

        state.ItemsCollectedRecently.Should().BeEquivalentTo(new Dictionary<string, int> { [PseudoItems.COIN_SOURCE] = 1 });
        state.ExtractedInfo.LastCoinSourceAt.Should().Be(markedAt);
    }

    [Test]
    public async Task PurseGainAfterTheAftermath_CountsAgain()
    {
        var state = Grinding("The Mist", purse: 1_000_000);
        state.ExtractedInfo.LastCoinSourceAt = DateTime.UtcNow - KillCoinTracker.CoinSourceAftermath - TimeSpan.FromSeconds(1);

        await Scoreboard(state, "The Mist", "1,030,000");

        state.ItemsCollectedRecently.Should().BeEquivalentTo(new Dictionary<string, int> { [PseudoItems.PURSE_GAIN] = 30_000 });
    }

    [Test]
    public async Task SackView_IsNoCoinSource()
    {
        var state = Grinding("The Mist", purse: 1_000_000);

        await View(state, "Mining Sack");

        state.ItemsCollectedRecently.Should().NotContainKey(PseudoItems.COIN_SOURCE);
    }

    [Test]
    public async Task CoinChatLineInAGrindZone_MarksACoinSource()
    {
        var state = Grinding("The Mist", purse: 1_000_000);

        await Chat(state, "§6[Bazaar] §r§7Claimed §r§61,234,567 coins §r§7from selling §r§a64x §r§fSorrow§r§7!");

        state.ItemsCollectedRecently.Should().ContainKey(PseudoItems.COIN_SOURCE);
    }

    [TestCase("[Bazaar] Bought 64x Enchanted Wheat for 20,000 coins!", true)]
    [TestCase("You have withdrawn 1M coins! You now have 2M coins in your account!", true)]
    [TestCase("You collected 5,000,000 coins from selling Hyperion to [VIP] Someone in an auction!", true)]
    [TestCase("Trade completed with [MVP+] Someone!", true)]
    [TestCase("You sold Sorrow x1 for 100,000 Coins!", true)]
    [TestCase("+5 Kill Combo +10 coins per kill", false)]
    [TestCase("RARE DROP! Sorrow (+201% ✯ Magic Find)", false)]
    public void IsCoinChat(string line, bool expected) => KillCoinTracker.IsCoinChat(line).Should().Be(expected);

    [Test]
    public void Cap_GrowsWithTheReadingGap_FromAFloor()
    {
        KillCoinTracker.Cap(TimeSpan.FromSeconds(1)).Should().BeApproximately(15_000_000 / 360.0, 1);
        KillCoinTracker.Cap(TimeSpan.FromMinutes(1)).Should().BeApproximately(250_000, 1);
    }

    private static StateObject Grinding(string zone, long purse)
    {
        ScheduledChanges.SetNowForTest(ScheduledChanges.KillCoinsFrom);
        var state = new StateObject { PlayerId = "p1", McInfo = new McInfo { Uuid = Guid.NewGuid(), Name = "p1" } };
        var now = DateTime.UtcNow;
        state.ExtractedInfo.CurrentLocation = zone;
        state.ExtractedInfo.CurrentLocationSince = now.AddMinutes(-3);
        state.ExtractedInfo.CurrentLocationSeenAt = now.AddSeconds(-20);
        state.ExtractedInfo.LastLocationChange = now.AddMinutes(-1);
        state.ExtractedInfo.CurrentServer = Server;
        state.ExtractedInfo.Purse = purse;
        return state;
    }

    private static Task Scoreboard(StateObject state, string zone, string purse, string server = Server)
        => Process(state, new UpdateMessage
        {
            Kind = UpdateMessage.UpdateKind.Scoreboard, PlayerId = "p1",
            Scoreboard = ["[SKYBLOCK]", DateTime.UtcNow.ToString("MM/dd/yy") + " " + server,
                $" {ScoreboardParser.AreaGlyphPrivateUse} {zone}", $"Purse: {purse}"]
        });

    private static Task View(StateObject state, string name)
    {
        var items = new List<Item>();
        for (var i = 0; i < 54 + 36; i++)
            items.Add(new Item());
        return Process(state, new UpdateMessage
        {
            Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = "p1", ReceivedAt = DateTime.UtcNow,
            Chest = new ChestView { Name = name, Items = items }
        });
    }

    private static Task Chat(StateObject state, string line)
        => Process(state, new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, PlayerId = "p1", ReceivedAt = DateTime.UtcNow, ChatBatch = [line] });

    private static async Task Process(StateObject state, UpdateMessage msg)
    {
        var args = new MockedUpdateArgs { currentState = state, msg = msg };
        args.AddService<Microsoft.Extensions.Logging.ILogger<CollectionListener>>(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CollectionListener>.Instance);
        if (msg.Kind == UpdateMessage.UpdateKind.INVENTORY)
            await new RecentViewsUpdate().Process(args);
        await new CollectionListener().Process(args);
    }
}
