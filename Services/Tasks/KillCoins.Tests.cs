using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Batch 4 audit, Ghosts in The Mist: kill coins are counted for mob grind periods without another coin source. The periods
/// are shaped like production ones ("Profit summary for ... at The Mist: 1x SORROW, 1x GHOST_BOOTS, 116x MITHRIL_POWDER",
/// 2026-12-08) plus the purse gain the listener books now.
/// </summary>
public class KillCoinsTests
{
    private static Dictionary<string, int> MistPeriod(params (string Tag, int Count)[] extra)
    {
        var items = new Dictionary<string, int> { ["SORROW"] = 1, ["GHOST_BOOTS"] = 1, ["MITHRIL_POWDER"] = 116, [PseudoItems.PURSE_GAIN] = 600_000 };
        foreach (var (tag, count) in extra)
            items[tag] = count;
        return items;
    }

    [Test]
    public void GhostPeriod_PurseGainBecomesKillCoins()
    {
        var owned = TaskPeriodFolder.FilterOwnedItems(MistPeriod(), new GhostMistTask());

        owned.Should().Contain(PseudoItems.KILL_COINS, 600_000).And.NotContainKey(PseudoItems.PURSE_GAIN);
        owned["SORROW"].Should().Be(1);
    }

    [TestCase(PseudoItems.COIN_SOURCE, 1)]
    [TestCase(PseudoItems.BAZAAR_PURCHASE, 250_000)]
    [TestCase(PseudoItems.AUCTION_PURCHASE, 3_000_000)]
    public void PeriodWithAnotherCoinSource_CountsNoKillCoins(string tag, int count)
    {
        var owned = TaskPeriodFolder.FilterOwnedItems(MistPeriod((tag, count)), new GhostMistTask());

        owned.Keys.Should().NotContain([PseudoItems.KILL_COINS, PseudoItems.PURSE_GAIN, PseudoItems.COIN_SOURCE]);
        owned["SORROW"].Should().Be(1);
    }

    [Test]
    public void OtherTask_DropsTheEvidence()
    {
        var items = new Dictionary<string, int> { ["MITHRIL_ORE"] = 900, [PseudoItems.PURSE_GAIN] = 50_000, [PseudoItems.COIN_SOURCE] = 1 };

        var owned = TaskPeriodFolder.FilterOwnedItems(items, new MithrilMiningTask());

        owned.Should().BeEquivalentTo(new Dictionary<string, int> { ["MITHRIL_ORE"] = 900 });
    }

    [Test]
    public void KillCoins_AreWorthOneCoin_AndPurseEvidenceNothing()
    {
        CoinValueRegistry.TryGetNonMarketValue(PseudoItems.KILL_COINS, out var killCoin).Should().BeTrue();
        killCoin.Should().Be(1);
        CoinValueRegistry.TryGetNonMarketValue(PseudoItems.PURSE_GAIN, out var purse).Should().BeTrue();
        purse.Should().Be(0);
        PseudoItems.IsPseudo(PseudoItems.KILL_COINS).Should().BeFalse("kill coins are a real gain and show as a drop");
        TaskEstimator.UnitValue(PseudoItems.KILL_COINS, new()).Should().Be(1);
    }

    [Test]
    public void PurseGainAlone_IsNoActivity_ForTheClassifier()
    {
        var classifier = new TaskClassifier(new TaskRegistry());

        classifier.Classify("The Mist", new() { [PseudoItems.PURSE_GAIN] = 900_000 }, 10).Should().BeNull();
        classifier.Classify("The Mist", MistPeriod(), 10)!.TaskName.Should().Be("Ghost (The Mist)",
            "the purse gain does not change what the drops say");
    }

    [Test]
    public void PurseGain_KeepsNoSessionGoing()
    {
        var info = new Models.ExtractedInfo();
        var at = new System.DateTime(2026, 12, 9, 12, 0, 0, System.DateTimeKind.Utc);
        var fragment = new Services.TrackedProfitService.Period
        {
            PlayerUuid = "00000000000000000000000000000001", Location = "The Mist", Server = "m12AB", StartTime = at, EndTime = at.AddMinutes(5),
            // an arrow quiver going down while purse gains came in: nothing was collected
            ItemsCollected = new() { [PseudoItems.PURSE_GAIN] = 120_000, ["ARROW"] = -40 }
        };

        new TaskSessionService(new TaskClassifier(new TaskRegistry())).Accumulate(info, fragment.PlayerUuid, fragment, null!, null!, fragment.EndTime)
            .Should().BeNull();
        info.CurrentSession.Should().BeNull();
    }

    [Test]
    public void DropLoneEvidence_KeepsItWhenThePeriodHasItems()
    {
        var lone = new Dictionary<string, int> { [PseudoItems.PURSE_GAIN] = 5_000, [PseudoItems.COIN_SOURCE] = 1 };
        var withLoot = MistPeriod();

        KillCoins.DropLoneEvidence(lone);
        KillCoins.DropLoneEvidence(withLoot);

        lone.Should().BeEmpty();
        withLoot.Should().ContainKey(PseudoItems.PURSE_GAIN);
    }

    [TestCase("The Mist", true)]
    [TestCase("Dragon's Nest", true)]
    [TestCase("Howling Cave", true)]
    [TestCase("Restless Cave", true)]
    [TestCase("Ruins", false, Description = "no KillCoins task covers it since Sven dropped Ruins (Diana burrow coins)")]
    [TestCase("Graveyard", true)]
    [TestCase("Smoldering Tomb", true)]
    [TestCase("Dwarven Mines", false, Description = "an island key of Ghost Hunting, mostly mining")]
    [TestCase("Crimson Isle", false, Description = "an island key of the Blaze slayer")]
    [TestCase("Dragontail", false, Description = "a town with shops and a bank")]
    [TestCase("Village", false)]
    [TestCase("The Garden", false)]
    [TestCase(null, false)]
    public void IsGrindZone(string? zone, bool expected) => KillCoins.IsGrindZone(zone).Should().Be(expected);

    [Test]
    public void TheChosenTasks_AreRegisteredMethodTasks()
    {
        var registered = new TaskRegistry().MethodTasks.Select(t => t.GetType()).ToHashSet();

        KillCoins.Tasks.Select(t => t.GetType()).Should().OnlyContain(t => registered.Contains(t));
        KillCoins.CountsFor(new GardenVisitorsTask()).Should().BeFalse();
        KillCoins.CountsFor(new SvenSlayerTask()).Should().BeTrue();
    }
}
