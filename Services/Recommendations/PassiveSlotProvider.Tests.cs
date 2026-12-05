using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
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
        // ComposterTask does `?? new()` and would price a composter without upgrades; nothing writes the state yet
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

        var composter = Of(await Evaluate(new ExtractedInfo { Composter = new Composter() }, tasks), PassiveSlotProvider.Composter);

        composter.Type.Should().Be(RecommendationTypes.Slot);
        composter.Value.CoinsPerHour.Should().Be(50_000);
        composter.Summary.Should().Be("Fill it", "colour codes are stripped");
        composter.DataState.Should().Be(DataStates.Undated);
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
        var composter = WithSteps(InZone(new ExtractedInfo { Composter = new Composter() }, "\uE067 The Garden  x3"), PassiveSlotProvider.Composter);

        composter.Steps[0].Status.Should().Be(GuideStepStatus.Done);
        FirstNotDone(composter).Text.Should().Be("Open the Composter");
        FirstNotDone(composter).OnClick.Should().BeNull();
    }

    [Test]
    public void Composter_LocationStaleOrUnknown_TravelIsTodoWithTheWarp()
    {
        var stale = WithSteps(InZone(new ExtractedInfo { Composter = new Composter() }, "The Garden", secondsAgo: 400), PassiveSlotProvider.Composter);
        var unknown = WithSteps(new ExtractedInfo { Composter = new Composter() }, PassiveSlotProvider.Composter);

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

        var composter = WithSteps(InZone(new ExtractedInfo { Composter = new Composter() }, "The Garden"), PassiveSlotProvider.Composter, tasks);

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
            InZone(new ExtractedInfo { Composter = new Composter(), ForgeItems = [new ForgeItem()], KatStatus = new KatStatus { IsKatActive = false } }, "The Garden"),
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
}
