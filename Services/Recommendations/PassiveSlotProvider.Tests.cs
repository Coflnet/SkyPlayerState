using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tests;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class PassiveSlotProviderTests
{
    private static readonly PassiveSlotProvider Provider = new();

    private static async Task<List<Recommendation>> Evaluate(ExtractedInfo info, FakeTaskSource tasks = null, RecommendationPreferences prefs = null)
    {
        var state = State();
        state.ExtractedInfo = info;
        return (await Provider.Evaluate(Context(state, tasks ?? new FakeTaskSource(), prefs), default)).ToList();
    }

    private static Recommendation Of(IEnumerable<Recommendation> items, string kind) => items.Single(i => i.Kind == kind);

    [Test]
    public async Task UnknownState_EmitsAScanPerKind()
    {
        var items = await Evaluate(new ExtractedInfo { KatStatus = null, ForgeItems = [], Composter = null });

        items.Should().HaveCount(3).And.OnlyContain(i => i.Type == RecommendationTypes.Scan && i.DataState == DataStates.Missing);
        items.Select(i => i.Id).Should().BeEquivalentTo("kat:scan", "forge:scan", "composter:scan");
    }

    [Test]
    public async Task Composter_Null_IsAScan_EvenWhenTheTaskWouldPriceIt()
    {
        // ComposterTask does `?? new()` and would price a composter without upgrades
        var tasks = new FakeTaskSource();
        tasks.Results["Composter"] = new TaskResult { Name = "Composter", ProfitPerHour = 50_000 };

        var composter = Of(await Evaluate(new ExtractedInfo { Composter = null }, tasks), PassiveSlotProvider.Composter);

        composter.Type.Should().Be(RecommendationTypes.Scan);
        composter.Value.Should().BeNull();
        composter.OnClick.Should().Be("/warp garden");
    }

    [Test]
    public async Task Composter_Known_IsASlotWithTheTaskValue()
    {
        var tasks = new FakeTaskSource();
        tasks.Results["Composter"] = new TaskResult { Name = "Composter", ProfitPerHour = 50_000, Message = "§eFill it" };

        var composter = Of(await Evaluate(new ExtractedInfo { Composter = EmptyComposter() }, tasks), PassiveSlotProvider.Composter);

        composter.Type.Should().Be(RecommendationTypes.Slot);
        composter.Value.CoinsPerHour.Should().Be(50_000);
        composter.Id.Should().Be("composter:fill");
        composter.DataState.Should().Be(DataStates.Fresh);
    }

    [Test]
    public async Task Kat_Busy_IsNotDue_UntilKatEnd()
    {
        var end = Now.AddHours(3);
        var kat = Of(await Evaluate(new ExtractedInfo { KatStatus = new KatStatus { IsKatActive = true, KatEnd = end, ItemName = "Bee" } }), PassiveSlotProvider.Kat);

        kat.Id.Should().Be("kat:busy");
        kat.DueAt.Should().Be(end);
        kat.IsDue(Now).Should().BeFalse();
        kat.Title.Should().Contain("Bee");
    }

    [Test]
    public async Task Kat_Finished_IsADueCollect()
    {
        var kat = Of(await Evaluate(new ExtractedInfo { KatStatus = new KatStatus { IsKatActive = true, KatEnd = Now.AddMinutes(-5), ItemName = "Bee" } }),
            PassiveSlotProvider.Kat);

        kat.Id.Should().Be("kat:collect");
        kat.Type.Should().Be(RecommendationTypes.Collect);
        kat.IsDue(Now).Should().BeTrue();
    }

    [Test]
    public async Task Kat_ActiveWithoutEndTime_AsksForAScan()
    {
        var kat = Of(await Evaluate(new ExtractedInfo { KatStatus = new KatStatus { IsKatActive = true, ItemName = "Bee" } }), PassiveSlotProvider.Kat);

        kat.Type.Should().Be(RecommendationTypes.Scan);
    }

    [Test]
    public async Task Kat_Idle_IsAStartSlotValuedByTheKatTask()
    {
        var tasks = new FakeTaskSource();
        tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 120_000, OnClick = "/viewauction abc", Message = "Upgrade Bee" };

        var kat = Of(await Evaluate(new ExtractedInfo { KatStatus = new KatStatus { IsKatActive = false } }, tasks), PassiveSlotProvider.Kat);

        kat.Id.Should().Be("kat:start");
        kat.Value.CoinsPerHour.Should().Be(120_000);
        kat.Value.RateBasis.Should().Be("wall_hour");
        kat.OnClick.Should().Be("/warp hub", "the first step not done is the travel, the location is unknown");
        kat.TaskName.Should().Be("Kat");
    }

    [Test]
    public async Task Kat_Idle_InFocusScope_HasNoValue_AndBuildsNoTaskParams()
    {
        var state = State();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = false };

        var items = await Provider.Evaluate(Context(state, tasks: null), default);

        var kat = Of(items, PassiveSlotProvider.Kat);
        kat.Id.Should().Be("kat:start");
        kat.Value.Should().BeNull("unknown is null, never 0");
    }

    [Test]
    public async Task ForgeCollect_HasTheSameFocusHash_MinutesApart()
    {
        var info = new ExtractedInfo
        {
            ForgeItems =
            [
                new ForgeItem { Tag = "REFINED_MITHRIL", ForgeEnd = Now.AddMinutes(-1) },
                new ForgeItem { Tag = "FUEL_TANK", ForgeEnd = Now.AddHours(1) },
            ]
        };
        string HashAt(DateTime at)
        {
            var state = State();
            state.ExtractedInfo = info;
            var items = Provider.Evaluate(Context(state, new FakeTaskSource(), null, at), default).GetAwaiter().GetResult();
            var collect = items.Single(i => i.Id == "forge:collect");
            return RecommendationFocusService.FocusHash(new FocusSnapshot { Focus = collect, Status = FocusStatuses.Ok });
        }

        HashAt(Now.AddMinutes(10)).Should().Be(HashAt(Now), "the summary carries no countdown");
    }

    [Test]
    public async Task Forge_AllBusy_IsNotDue_UntilTheFirstSlotEnds()
    {
        var info = new ExtractedInfo
        {
            ForgeItems =
            [
                new ForgeItem { Tag = "REFINED_MITHRIL", ForgeEnd = Now.AddHours(2) },
                new ForgeItem { Tag = "FUEL_TANK", ForgeEnd = Now.AddHours(1) },
            ]
        };

        var forge = (await Evaluate(info)).Where(i => i.Kind == PassiveSlotProvider.Forge).ToList();

        forge.Should().ContainSingle();
        forge[0].Id.Should().Be("forge:busy");
        forge[0].DueAt.Should().Be(Now.AddHours(1));
    }

    [Test]
    public async Task Forge_FinishedAndFreeSlots_AreCollectAndFill_WithSlotProgress()
    {
        var tasks = new FakeTaskSource();
        tasks.Results["Forge"] = new TaskResult { Name = "Forge", ProfitPerHour = 80_000 };
        var info = new ExtractedInfo
        {
            ForgeItems =
            [
                new ForgeItem { Tag = "REFINED_MITHRIL", ForgeEnd = Now.AddMinutes(-1) },
                new ForgeItem { Tag = "FUEL_TANK", ForgeEnd = Now.AddHours(1) },
                new ForgeItem { Tag = null },
            ]
        };

        var forge = (await Evaluate(info, tasks)).Where(i => i.Kind == PassiveSlotProvider.Forge).ToList();

        forge.Select(i => i.Id).Should().BeEquivalentTo("forge:collect", "forge:fill");
        var fill = forge.Single(i => i.Id == "forge:fill");
        fill.Value.CoinsPerHour.Should().Be(80_000);
        fill.Steps.Last().Done.Should().Be(2);
        fill.Steps.Last().Total.Should().Be(3);
        fill.Steps.Last().Status.Should().Be(GuideStepStatus.Doing);
        forge.Single(i => i.Id == "forge:collect").Steps.Last().Total.Should().Be(1);
    }

    [Test]
    public async Task HiddenKind_DoesNotAskForItsTaskValue()
    {
        var tasks = new FakeTaskSource();
        var prefs = new RecommendationPreferences
        {
            Entries = [new RecommendationPreference { Kind = PassiveSlotProvider.Kat, ItemId = "", Disabled = true }]
        };

        var items = await Evaluate(new ExtractedInfo { KatStatus = new KatStatus { IsKatActive = false } }, tasks, prefs);

        items.Should().NotContain(i => i.Kind == PassiveSlotProvider.Kat);
        tasks.Results.Should().BeEmpty();
        tasks.ExecuteCalls.Should().Be(0, "a disabled kind must not start the task parameter build");
    }

    [Test]
    public void PassiveValue_ZeroRate_IsUnknown()
    {
        PassiveSlotProvider.PassiveValue(new TaskResult { ProfitPerHour = 0 }).Should().BeNull();
        PassiveSlotProvider.PassiveValue(null).Should().BeNull();
    }

    [Test]
    public void KindDefaults_MatchTheSpecifiedRanges()
    {
        var ranges = Provider.Kinds.ToDictionary(k => k.Kind, k => (k.DefaultActiveMinutesMin, k.DefaultActiveMinutesMax));

        ranges[PassiveSlotProvider.Kat].Should().Be((1, 3));
        ranges[PassiveSlotProvider.Forge].Should().Be((1, 2));
        ranges[PassiveSlotProvider.Composter].Should().Be((1, 2));
    }

    private static ExtractedInfo InZone(ExtractedInfo info, string zone, int secondsAgo = 10)
    {
        info.CurrentLocation = zone;
        info.CurrentLocationSeenAt = Now.AddSeconds(-secondsAgo);
        return info;
    }

    private static Recommendation WithSteps(ExtractedInfo info, string kind, FakeTaskSource tasks = null)
        => Of(Evaluate(info, tasks).GetAwaiter().GetResult(), kind);

    private static GuideStep FirstNotDone(Recommendation item) => item.Steps.First(s => s.Status != GuideStepStatus.Done);

    [Test]
    public void Composter_InTheGarden_TravelIsDone_AndTheFirstTodoIsOpeningIt()
    {
        var composter = WithSteps(InZone(new ExtractedInfo { Composter = EmptyComposter() }, "\uE067 The Garden  x3"), PassiveSlotProvider.Composter);

        composter.Steps[0].Status.Should().Be(GuideStepStatus.Done);
        FirstNotDone(composter).Text.Should().Be("Open the Composter");
        FirstNotDone(composter).OnClick.Should().BeNull();
    }

    [Test]
    public void Composter_LocationStaleOrUnknown_TravelIsTodoWithTheWarp()
    {
        var stale = WithSteps(InZone(new ExtractedInfo { Composter = EmptyComposter() }, "The Garden", secondsAgo: 400), PassiveSlotProvider.Composter);
        var unknown = WithSteps(new ExtractedInfo { Composter = EmptyComposter() }, PassiveSlotProvider.Composter);

        foreach (var composter in new[] { stale, unknown })
        {
            composter.Steps[0].Text.Should().Be("Warp to the Garden");
            composter.Steps[0].Status.Should().Be(GuideStepStatus.Todo);
            composter.Steps[0].OnClick.Should().Be("/warp garden");
            composter.OnClick.Should().Be("/warp garden");
        }
    }

    [Test]
    public void Composter_WithBazaarTask_StepsAreWarpOpenThenFillWithEachItem()
    {
        var tasks = new FakeTaskSource();
        tasks.Results["Composter"] = new TaskResult
        {
            Name = "Composter", ProfitPerHour = 50_000, OnClick = "/bz Wheat",
            Breakdown = new MethodBreakdown
            {
                Steps =
                [
                    new TaskStep { Text = "Type /warp garden", OnClick = "/warp garden" },
                    new TaskStep { Text = "Buy Wheat", OnClick = "/bz Wheat" },
                    new TaskStep { Text = "Buy Fuel", OnClick = "/bz Volta" },
                ]
            }
        };

        var composter = WithSteps(InZone(new ExtractedInfo { Composter = EmptyComposter() }, "The Garden"), PassiveSlotProvider.Composter, tasks);

        composter.Steps.Select(s => (s.Text, s.OnClick, s.Status)).Should().Equal(
            ("Warp to the Garden", "/warp garden", GuideStepStatus.Done),
            ("Open the Composter", null, GuideStepStatus.Todo),
            ("Fill it with Wheat", "/bz Wheat", GuideStepStatus.Todo),
            ("Fill it with Volta", "/bz Volta", GuideStepStatus.Todo));
        composter.OnClick.Should().Be("/bz Wheat", "the first step not done has no command, so the task click stays");
    }

    [Test]
    public void ForgeFill_Sequence_IsWarpOpenThenStartCrafts_WithCounters()
    {
        var info = InZone(new ExtractedInfo { ForgeItems = [new ForgeItem { Tag = "A", ForgeEnd = Now.AddHours(1) }, new ForgeItem()] }, "Forge Basin");

        var fill = WithSteps(info, PassiveSlotProvider.Forge);

        fill.Steps.Select(s => s.Text).Should().Equal("Warp to the Forge", "Open the Forge", "Start a craft in every free slot");
        fill.Steps[0].Status.Should().Be(GuideStepStatus.Done);
        (fill.Steps[2].Done, fill.Steps[2].Total).Should().Be((1, 2));
        FirstNotDone(fill).OnClick.Should().BeNull();
    }

    [Test]
    public void ForgeFill_OnlyInTheMinesFarFromTheForge_StillNeedsTheWarp()
    {
        var info = InZone(new ExtractedInfo { ForgeItems = [new ForgeItem()] }, "Glacite Tunnels");

        var fill = WithSteps(info, PassiveSlotProvider.Forge);

        fill.Steps[0].Status.Should().Be(GuideStepStatus.Todo);
        fill.OnClick.Should().Be("/warp forge");
    }

    [Test]
    public void ForgeCollect_Sequence_IsWarpOpenThenClaim()
    {
        var info = new ExtractedInfo { ForgeItems = [new ForgeItem { Tag = "A", ForgeEnd = Now.AddMinutes(-1) }] };

        var items = Evaluate(info).GetAwaiter().GetResult();

        var collect = items.Single(i => i.Id == "forge:collect");
        collect.Steps.Select(s => s.Text).Should().Equal("Warp to the Forge", "Open the Forge", "Claim the finished items");
        collect.Steps[2].Total.Should().Be(1);
        collect.OnClick.Should().Be("/warp forge");
    }

    [Test]
    public void Kat_BuyStep_UsesTheTasksBuyCommand_OverTheOriginAuction()
    {
        var tasks = new FakeTaskSource();
        tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 1, OnClick = "/viewauction abc", BuyCommand = "/cofl op buy PET_BEE COMMON" };
        var start = WithSteps(InZone(new ExtractedInfo { KatStatus = new KatStatus { IsKatActive = false } }, "Pet Care"), PassiveSlotProvider.Kat, tasks);

        start.Steps.Single(s => s.Text == "Buy the pet for the upgrade").OnClick.Should().Be("/cofl op buy PET_BEE COMMON");
        start.OnClick.Should().Be("/cofl op buy PET_BEE COMMON");
    }

    [TestCase("PET_BEE", "COMMON", "/cofl op buy PET_BEE COMMON")]
    [TestCase("PET_BEE", "", null)]
    [TestCase(null, "COMMON", null)]
    [TestCase("PET BEE\n/op", "COMMON", null)]
    public void KatTask_BuyPetCommand_IsASingleSafeLine(string tag, string rarity, string expected)
        => KatTask.BuyPetCommand(tag, rarity).Should().Be(expected);

    [Test]
    public void KatTask_BuyPetCommand_StaysWithinTheClickLimit()
        => KatTask.BuyPetCommand(new string('A', 300), "COMMON").Should().BeNull();

    [Test]
    public void Kat_Sequences_TravelFirstThenInPlaceActions()
    {
        var tasks = new FakeTaskSource();
        tasks.Results["Kat"] = new TaskResult { Name = "Kat", ProfitPerHour = 1, OnClick = "/viewauction abc" };
        var start = WithSteps(InZone(new ExtractedInfo { KatStatus = new KatStatus { IsKatActive = false } }, "Pet Care"), PassiveSlotProvider.Kat, tasks);
        var collect = WithSteps(new ExtractedInfo { KatStatus = new KatStatus { IsKatActive = true, KatEnd = Now.AddMinutes(-5), ItemName = "Bee" } }, PassiveSlotProvider.Kat);
        var scan = WithSteps(new ExtractedInfo(), PassiveSlotProvider.Kat);

        start.Steps.Select(s => (s.Text, s.OnClick, s.Status)).Should().Equal(
            ("Warp to the Hub", "/warp hub", GuideStepStatus.Done),
            ("Buy the pet for the upgrade", "/viewauction abc", GuideStepStatus.Todo),
            ("Give it to Kat at Pet Care", null, GuideStepStatus.Todo));
        start.OnClick.Should().Be("/viewauction abc");
        collect.Steps.Select(s => s.Text).Should().Equal("Warp to the Hub", "Talk to Kat at Pet Care", "Pick up the upgraded pet");
        scan.Steps.Select(s => s.Text).Should().Equal("Warp to the Hub", "Talk to Kat at Pet Care");
    }

    [Test]
    public async Task EveryRecommendation_FirstTodoStep_HasACommandOrIsAnInPlaceAction()
    {
        var infos = new[]
        {
            new ExtractedInfo(),
            InZone(new ExtractedInfo { Composter = EmptyComposter(), ForgeItems = [new ForgeItem()], KatStatus = new KatStatus { IsKatActive = false } }, "The Garden"),
            InZone(new ExtractedInfo { ForgeItems = [new ForgeItem { Tag = "A", ForgeEnd = Now.AddMinutes(-1) }] }, "The Forge"),
        };
        var inPlace = new[] { "Open the Composter", "Open the Forge", "Talk to Kat at Pet Care", "Give it to Kat at Pet Care", "Wait for" };

        foreach (var info in infos)
            foreach (var item in await Evaluate(info))
            {
                var first = FirstNotDone(item);
                (first.OnClick != null || inPlace.Any(p => first.Text.StartsWith(p))).Should().BeTrue($"{item.Id}: {first.Text}");
            }
    }

    // ── menus prove the place (regression: "Collect 2 finished forge item(s)" kept showing "Now: Warp to the Forge"
    //    while the player stood in the Forge with "The Forge" menu open) ──

    private static readonly DateTime MenuOpenedAt = Now.AddSeconds(-20);

    /// <summary>Runs the real pipeline listeners of a chest upload: the recent views and, for the Forge, the forge listener.</summary>
    private static async Task OpenMenu(StateObject state, string title, List<Item> items, DateTime at, params UpdateListener[] listeners)
    {
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage
            {
                Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = Player, UserId = "u1", ReceivedAt = at,
                Chest = new ChestView { Name = title, Items = items, OpenedAt = at }
            }
        };
        await new RecentViewsUpdate().Process(args);
        foreach (var listener in listeners)
            await listener.Process(args);
    }

    /// <summary>"The Forge" with two finished items in the first slots and three free ones, as the forge listener reads it.</summary>
    private static List<Item> ForgeMenu()
    {
        var items = Enumerable.Range(0, 54).Select(_ => new Item { ItemName = "", Description = "" }).ToList();
        items[11] = new Item { Tag = "REFINED_MITHRIL", ItemName = "Refined Mithril", Description = "§7Completed!\n\n§eClick to claim!" };
        items[12] = new Item { Tag = "FUEL_TANK", ItemName = "Fuel Tank", Description = "§7Completed!\n\n§eClick to claim!" };
        foreach (var slot in new[] { 13, 14, 15 })
            items[slot] = new Item { ItemName = "Empty Slot", Description = "§7Click to select an item to forge!" };
        return items;
    }

    /// <summary>The state of the bug report: the location reading is older than the freshness window, then the Forge menu was opened.</summary>
    private static async Task<StateObject> StateAfterOpeningTheForge(DateTime openedAt)
    {
        var state = State();
        state.AuthenticatedSince = Now.AddHours(-1);
        InZone(state.ExtractedInfo, "Dwarven Village", secondsAgo: 600);
        await OpenMenu(state, "The Forge", ForgeMenu(), openedAt, new ForgeListener());
        return state;
    }

    private static async Task<Recommendation> ForgeItem(StateObject state, string id)
        => (await Provider.Evaluate(Context(state, new FakeTaskSource()), default)).Single(i => i.Id == id);

    [Test]
    public async Task ForgeCollect_AfterOpeningTheForgeMenu_TravelAndOpenAreDone_NowIsClaim()
    {
        var state = await StateAfterOpeningTheForge(MenuOpenedAt);

        var collect = await ForgeItem(state, "forge:collect");

        collect.Title.Should().Be("Collect 2 finished forge item(s)");
        collect.Steps.Select(s => (s.Text, s.Status)).Should().Equal(
            ("Warp to the Forge", GuideStepStatus.Done),
            ("Open the Forge", GuideStepStatus.Done),
            ("Claim the finished items", GuideStepStatus.Todo));
        FirstNotDone(collect).Total.Should().Be(2);
        collect.OnClick.Should().Be("/warp forge", "the claim step has no command, so the slot keeps its own click");
    }

    [Test]
    public async Task ForgeFill_AfterOpeningTheForgeMenu_NowIsStartingCrafts()
    {
        var fill = await ForgeItem(await StateAfterOpeningTheForge(MenuOpenedAt), "forge:fill");

        fill.Steps.Take(2).Should().OnlyContain(s => s.Status == GuideStepStatus.Done);
        FirstNotDone(fill).Text.Should().Be("Start a craft in every free slot");
    }

    [Test]
    public async Task ForgeMenu_OnlyInTheRecentClaim_StillCounts_AfterOtherMenusPushedTheViewOut()
    {
        var state = await StateAfterOpeningTheForge(MenuOpenedAt);
        for (var i = 0; i < RecentViewsUpdate.MaxRecentViews; i++)
            await OpenMenu(state, "Claim Item", [], MenuOpenedAt.AddSeconds(i + 1));

        var collect = await ForgeItem(state, "forge:collect");

        state.RecentViews.Should().NotContain(v => v.Name == "The Forge");
        collect.Steps[1].Status.Should().Be(GuideStepStatus.Done, "the forge listener's claim time remembers the menu");
    }

    [Test]
    public async Task ForgeMenu_OlderThanTheWindow_OrBeforeTheFirstLogin_DoesNotCount()
    {
        var old = await StateAfterOpeningTheForge(Now - TravelStep.FreshnessWindow - TimeSpan.FromSeconds(1));
        var anonymous = await StateAfterOpeningTheForge(MenuOpenedAt);
        anonymous.AuthenticatedSince = Now.AddSeconds(-5);

        foreach (var state in new[] { old, anonymous })
        {
            var collect = await ForgeItem(state, "forge:collect");
            collect.Steps.Take(2).Should().OnlyContain(s => s.Status == GuideStepStatus.Todo);
        }
    }

    [Test]
    public async Task KatCollect_AfterTalkingToKat_TravelAndTalkAreDone()
    {
        var state = State();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = true, KatEnd = Now.AddMinutes(-5), ItemName = "Bee" };
        await OpenMenu(state, "Pet Sitter", Enumerable.Range(0, 54).Select(_ => new Item()).ToList(), MenuOpenedAt);

        var kat = (await Provider.Evaluate(Context(state), default)).Single(i => i.Id == "kat:collect");

        kat.Steps.Select(s => (s.Text, s.Status)).Should().Equal(
            ("Warp to the Hub", GuideStepStatus.Done),
            ("Talk to Kat at Pet Care", GuideStepStatus.Done),
            ("Pick up the upgraded pet", GuideStepStatus.Todo));
    }

    [Test]
    public async Task KatChat_ClaimsTheSameKey_SoTalkingWithoutTheMenuCounts()
    {
        var state = State();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = true, KatEnd = Now.AddMinutes(-5), ItemName = "Bee" };
        ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.KatStatus, MenuOpenedAt);

        var kat = (await Provider.Evaluate(Context(state), default)).Single(i => i.Id == "kat:collect");

        kat.Steps[1].Status.Should().Be(GuideStepStatus.Done);
    }

    [Test]
    public async Task Composter_AfterOpeningItsMenu_TravelAndOpenAreDone()
    {
        var state = State();
        state.ExtractedInfo.Composter = EmptyComposter();
        await OpenMenu(state, "Composter", Enumerable.Range(0, 54).Select(_ => new Item()).ToList(), MenuOpenedAt);

        var composter = (await Provider.Evaluate(Context(state), default)).Single(i => i.Kind == PassiveSlotProvider.Composter);

        composter.Steps.Take(2).Select(s => (s.Text, s.Status)).Should().Equal(
            ("Warp to the Garden", GuideStepStatus.Done),
            ("Open the Composter", GuideStepStatus.Done));
    }

    [Test]
    public async Task AnotherIslandsMenu_ProvesNothing()
    {
        var state = State();
        state.ExtractedInfo.Composter = EmptyComposter();
        await OpenMenu(state, "The Forge", ForgeMenu(), MenuOpenedAt, new ForgeListener());

        var composter = (await Provider.Evaluate(Context(state), default)).Single(i => i.Kind == PassiveSlotProvider.Composter);

        composter.Steps.Take(2).Should().OnlyContain(s => s.Status == GuideStepStatus.Todo);
    }
}
