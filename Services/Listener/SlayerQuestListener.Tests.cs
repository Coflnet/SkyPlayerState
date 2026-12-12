using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tests;
using MessagePack;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class SlayerQuestListenerTests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
    private const string Header = "  SLAYER QUEST STARTED!";
    private const string VoidgloomObjective = "   » Slay 22,000 Combat XP worth of Endermen.";
    private static readonly string Area = $" {ScoreboardParser.AreaGlyphPrivateUse} ";
    private static readonly string[] GrindingT4 = ["Slayer Quest", "Voidgloom Seraph IV", " (120/22k) Combat XP", Area + "Void Sepulture"];
    private static readonly MayorSnapshot Aatrox = new("aatrox", [new MayorPerk("SLASHED Pricing", "")]);

    private StateObject state = null!;
    private MayorSnapshot? mayor;
    private SlayerQuestListener listener = null!;

    [SetUp]
    public void SetUp()
    {
        ScheduledChanges.SetNowForTest(ScheduledChanges.SlayerQuestCostFrom);
        state = new StateObject { PlayerId = "p1" };
        mayor = null;
        listener = new SlayerQuestListener(() => mayor);
    }

    [TearDown]
    public void TearDown() => ScheduledChanges.SetNowForTest(null);

    private int Charged => state.ItemsCollectedRecently.GetValueOrDefault(PseudoItems.SLAYER_QUEST_COST);

    private Task Chat(DateTime at, params string[] lines) => listener.Process(new MockedUpdateArgs
    {
        currentState = state,
        msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ChatBatch = [.. lines], ReceivedAt = at, PlayerId = "p1" }
    });

    private Task Sidebar(DateTime at, string[] lines) => listener.Process(new MockedUpdateArgs
    {
        currentState = state,
        msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Scoreboard, Scoreboard = lines, ReceivedAt = at, PlayerId = "p1" }
    });

    [Test]
    public async Task StartedQuest_IsChargedTheTierPrice_OnceTheSidebarShowsTheTier()
    {
        await Chat(T0, Header, VoidgloomObjective);
        Charged.Should().Be(0);

        await Sidebar(T0.AddSeconds(4), GrindingT4);

        Charged.Should().Be(-50_000);
    }

    [Test]
    public async Task UnderAatrox_HalfThePriceIsCharged()
    {
        mayor = Aatrox;
        await Chat(T0, Header, VoidgloomObjective);
        await Sidebar(T0.AddSeconds(4), GrindingT4);

        Charged.Should().Be(-25_000);
    }

    // started by Batphone among the mobs: the first kill's sidebar is uploaded at once, the chat lines after their 500 ms batch window
    [Test]
    public async Task SidebarJustBeforeTheChatLines_ChargesOnTheChatLines()
    {
        await Sidebar(T0.AddMilliseconds(-600), GrindingT4);
        await Chat(T0, VoidgloomObjective, Header);

        Charged.Should().Be(-50_000);
    }

    [Test]
    public async Task HeaderInThePreviousBatch_StillStartsTheQuest()
    {
        await Chat(T0, Header);
        await Chat(T0.AddMilliseconds(500), VoidgloomObjective);
        await Sidebar(T0.AddSeconds(2), GrindingT4);

        Charged.Should().Be(-50_000);
    }

    [Test]
    public async Task ObjectiveInTheBatchBeforeTheHeader_StillStartsTheQuest()
    {
        await Chat(T0, VoidgloomObjective);
        await Chat(T0.AddMilliseconds(500), Header);
        await Sidebar(T0.AddSeconds(2), GrindingT4);

        Charged.Should().Be(-50_000);
    }

    // started at Maddox: the sidebar of the purse drop shows no kills yet, the charge waits for the zone where mobs are killed
    [Test]
    public async Task QuestStartedInTheTavern_IsChargedOnceMobsAreKilled()
    {
        await Sidebar(T0.AddMilliseconds(-500), ["Slayer Quest", "Voidgloom Seraph IV", " (0/22k) Combat XP", Area + "Tavern"]);
        await Chat(T0, Header, VoidgloomObjective);
        await Sidebar(T0.AddSeconds(20), ["Slayer Quest", "Voidgloom Seraph IV", " (0/22k) Combat XP", Area + "Village"]);
        Charged.Should().Be(0);

        await Sidebar(T0.AddMinutes(2), GrindingT4);

        Charged.Should().Be(-50_000);
    }

    [Test]
    public async Task OlderSidebarProcessedLate_DoesNotReplaceTheNewerOne()
    {
        await Chat(T0, Header, VoidgloomObjective);
        await Sidebar(T0.AddSeconds(5), ["Purse: 1,000", Area + "Hub"]);
        await Sidebar(T0.AddSeconds(4), GrindingT4);

        Charged.Should().Be(0);
        state.ExtractedInfo.SlayerQuest!.BoardSlayer.Should().BeNull();
    }

    [Test]
    public async Task ObjectiveWithoutHeader_ChargesNothing()
    {
        await Chat(T0, VoidgloomObjective);
        await Sidebar(T0.AddSeconds(2), GrindingT4);

        Charged.Should().Be(0);
    }

    [Test]
    public async Task BeforeTheScheduledDate_NothingIsCharged()
    {
        ScheduledChanges.SetNowForTest(ScheduledChanges.SlayerQuestCostFrom.AddSeconds(-1));
        await Chat(T0, Header, VoidgloomObjective);
        await Sidebar(T0.AddSeconds(2), GrindingT4);

        Charged.Should().Be(0);
    }

    [Test]
    public async Task QuestStartedBeforeTheScheduledDate_IsNotChargedWhenProcessedLater()
    {
        var before = ScheduledChanges.SlayerQuestCostFrom.AddMinutes(-1);
        await Chat(before, Header, VoidgloomObjective);
        await Sidebar(before.AddSeconds(2), GrindingT4);

        Charged.Should().Be(0);
    }

    [Test]
    public async Task WithoutATestMayor_TheMayorComesFromTheEventClock()
    {
        listener = new SlayerQuestListener();
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.CHAT, ChatBatch = [Header, VoidgloomObjective], ReceivedAt = T0 }
        };
        args.AddService(new SkyblockEventClock());
        await listener.Process(args);
        args.msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.Scoreboard, Scoreboard = GrindingT4, ReceivedAt = T0.AddSeconds(2) };

        await listener.Process(args);

        Charged.Should().Be(-50_000);
    }

    // the sidebar uploaded with the quest's purse drop can still show the previous quest's boss phase
    [Test]
    public async Task PreviousQuestsBossPhase_IsNotTakenForTheTier()
    {
        await Chat(T0, Header, "» Slay 3,000 Combat XP worth of Wolves.");
        await Sidebar(T0.AddSeconds(1), ["Slayer Quest", "Sven Packmaster V", "Boss slain!"]);
        Charged.Should().Be(0);

        await Sidebar(T0.AddSeconds(9), ["Slayer Quest", "Sven Packmaster III", "(20/1.5k) Combat XP"]);

        Charged.Should().Be(-20_000);
    }

    [Test]
    public async Task GrindingSidebarOfTheLastQuest_IsTooOldForTheNewOne()
    {
        await Sidebar(T0.AddSeconds(-20), GrindingT4);
        await Chat(T0, Header, VoidgloomObjective);

        Charged.Should().Be(0);
    }

    [Test]
    public async Task SidebarOfAnotherSlayer_ChargesNothing()
    {
        await Chat(T0, Header, VoidgloomObjective);
        await Sidebar(T0.AddSeconds(2), ["Slayer Quest", "Sven Packmaster IV", "(1/3k) Combat XP"]);

        Charged.Should().Be(0);
    }

    [Test]
    public async Task QuestWithoutTierForTenMinutes_IsDropped()
    {
        await Chat(T0, Header, VoidgloomObjective);
        await Sidebar(T0.AddMinutes(11), GrindingT4);

        Charged.Should().Be(0);
        state.ExtractedInfo.SlayerQuest!.PendingSlayer.Should().BeNull();
    }

    [Test]
    public async Task EachQuestIsChargedOnce()
    {
        await Chat(T0, Header, VoidgloomObjective);
        await Sidebar(T0.AddSeconds(2), GrindingT4);
        await Sidebar(T0.AddSeconds(30), GrindingT4);
        await Chat(T0.AddMinutes(1), "  SLAYER QUEST COMPLETE!", Header, VoidgloomObjective);
        await Sidebar(T0.AddMinutes(1).AddSeconds(3), GrindingT4);

        Charged.Should().Be(-100_000);
    }

    [Test]
    public async Task VampireQuest_CostsNoCoins()
    {
        await Chat(T0, Header, "   » Slay 600 Combat XP worth of Vampires.");
        await Sidebar(T0.AddSeconds(2), ["Slayer Quest", "Riftstalker Bloodfiend III", "(20/600) Combat XP"]);

        Charged.Should().Be(0);
    }

    [Test]
    public async Task UnrelatedChat_LeavesNoQuestState()
    {
        await Chat(T0, "[Bazaar] Bought 1x Wolf Tooth for 2,000 coins!");
        await Sidebar(T0, ["Purse: 1,000", Area + "Hub"]);

        state.ExtractedInfo.SlayerQuest.Should().BeNull();
    }

    [Test]
    public void QuestState_SurvivesTheStateCopy()
    {
        state.ExtractedInfo.SlayerQuest = new SlayerQuestState { PendingSlayer = "wolf", PendingSince = T0, BoardTier = 4 };

        var copy = new ExtractedInfo(state.ExtractedInfo).SlayerQuest;

        copy.Should().NotBeSameAs(state.ExtractedInfo.SlayerQuest);
        copy.Should().BeEquivalentTo(state.ExtractedInfo.SlayerQuest);
    }

    [Test]
    public void QuestState_SurvivesSerialisation()
    {
        state.ExtractedInfo.SlayerQuest = new SlayerQuestState
        {
            HeaderAt = T0, ObjectiveSlayer = "zombie", ObjectiveAt = T0, PendingSlayer = "wolf", PendingSince = T0,
            BoardSlayer = "wolf", BoardTier = 5, BoardAt = T0
        };

        var roundTrip = MessagePackSerializer.Deserialize<StateObject>(MessagePackSerializer.Serialize(state));

        roundTrip.ExtractedInfo.SlayerQuest.Should().BeEquivalentTo(state.ExtractedInfo.SlayerQuest);
    }
}
