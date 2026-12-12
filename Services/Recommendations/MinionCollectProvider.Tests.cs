#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using PetLevelingFlip = Coflnet.Sky.Api.Client.Model.PetLevelingFlip;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class MinionCollectProviderTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private CountingMinionStore store;
    private ManualTimeProvider clock;
    private StubDerpy derpy;
    private FakeMinionExperience experience;
    private FakePetSource pets;
    private MinionCollectProvider provider;
    private DateTime seenAt;

    [SetUp]
    public void Setup()
    {
        store = new();
        clock = new(Now);
        derpy = new();
        experience = new();
        pets = new();
        provider = new MinionCollectProvider(new PlacedMinionCache(store, clock), derpy, experience, pets);
        seenAt = Now - TimeSpan.FromMinutes(1);
    }

    /// <summary>A redstone minion filling <paramref name="perHour"/> slots an hour, 10 unlocked slots, holding <paramref name="held"/> full stacks.</summary>
    private PlacedMinion Minion(int x, int held, double perHour = 1, string shipping = null, DateTime? seen = null, int? y = 70) => new()
    {
        GeneratorTag = "REDSTONE_GENERATOR_9", Type = "REDSTONE", Tier = 9, SecondsBetweenActions = 4.5 * 3600 / (128 * perHour),
        UnlockedSlots = 10, Position = new MinionPosition(x, y!.Value, 0), SeenAt = seen ?? seenAt, Shipping = shipping,
        Storage = Enumerable.Range(0, held).Select(_ => new MinionStack("REDSTONE", 64)).ToList()
    };

    private void Rows(params PlacedMinion[] minions) => store.Rows[Profile] = minions.ToList();

    private static DerpyOutlook Outlook(DerpyStatus status, double hoursToStart)
    {
        var start = Now.AddHours(hoursToStart);
        return new DerpyOutlook(status, 536, start, start.AddHours(124));
    }

    private RecommendationContext Ctx(RecommendationPreferences prefs = null, Action<ExtractedInfo> setup = null, DateTime? stamp = null)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.MinionsSeenAt[Profile] = stamp ?? seenAt;
        setup?.Invoke(state.ExtractedInfo);
        return Context(state, null, prefs);
    }

    private async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx = null)
        => await provider.Evaluate(ctx ?? Ctx(), default);

    private static RecommendationPreferences Prefs(params RecommendationPreference[] entries) => new() { Entries = entries.ToList() };

    private static RecommendationPreference Marker(DateTime until) => new() { Kind = "minion_collect", ItemId = MinionCollectProvider.UntilDerpyId, SnoozedUntil = until };

    // reads and gating

    [Test]
    public async Task HiddenKind_ReadsNothing()
    {
        Rows(Minion(1, 10));
        var disabled = Prefs(new RecommendationPreference { Kind = "minion_collect", ItemId = "", Disabled = true });
        var snoozed = Prefs(new RecommendationPreference { Kind = "minion_collect", ItemId = "", SnoozedUntil = Now.AddHours(1) });

        (await Evaluate(Ctx(disabled))).Should().BeEmpty();
        (await Evaluate(Ctx(snoozed))).Should().BeEmpty();

        store.Reads.Should().Be(0);
    }

    [Test]
    public async Task HiddenKind_ThroughTheEngine_ReadsNothing()
    {
        Rows(Minion(1, 10));
        var (engine, contexts, _, _) = Engine(provider);
        contexts.States[Player].ExtractedInfo.CurrentProfileId = Profile;
        contexts.States[Player].ExtractedInfo.MinionsSeenAt[Profile] = seenAt;
        await engine.SetPreference(Player, Uuid, "minion_collect", "", true, null);

        await engine.GetPlan(Player, default);

        store.Reads.Should().Be(0);
    }

    [Test]
    public async Task DegradedContext_ReadsNothing()
    {
        Rows(Minion(1, 10));
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.MinionsSeenAt[Profile] = seenAt;
        var ctx = new RecommendationContext(Player, state, Now, new RecommendationPreferences(), new Dictionary<string, long>(), null) { PreferencesDegraded = true };

        (await Evaluate(ctx)).Should().BeEmpty();

        store.Reads.Should().Be(0);
    }

    [Test]
    public async Task NoMinionsSeen_EmitsNothing_AndReadsNothing()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;

        (await Evaluate(Context(state))).Should().BeEmpty();

        store.Reads.Should().Be(0);
    }

    [Test]
    public async Task StaleStamp_AsksToOpenTheMinionsAgain_WithoutARead()
    {
        Rows(Minion(1, 10));

        var items = await Evaluate(Ctx(stamp: Now - TimeSpan.FromDays(9)));

        var scan = items.Single();
        scan.Id.Should().Be("minion_collect:refresh");
        scan.Type.Should().Be(RecommendationTypes.Scan);
        scan.Summary.Should().Be("Open your minions again, last seen 9 d ago");
        store.Reads.Should().Be(0);
    }

    private void OpenPass(ExtractedInfo info, int opened, DateTime previousSeen)
    {
        info.MinionCounts[Profile] = new MinionCountReading { Placed = 10, Max = 31, SeenAt = Now };
        info.MinionsSeenAt[Profile] = previousSeen;
        for (var i = 0; i < opened; i++)
            MinionScans.Opened(info, Minion(i, 1, seen: Now));
        info.MinionsSeenAt[Profile] = Now;
    }

    [Test]
    public async Task RefreshPassInProgress_ShowsTheCountOnTheScanStep()
    {
        Rows(Minion(1, 10));

        var scan = (await Evaluate(Ctx(setup: i => OpenPass(i, 4, Now - TimeSpan.FromDays(9))))).Single();

        scan.Id.Should().Be("minion_collect:refresh");
        scan.Type.Should().Be(RecommendationTypes.Scan);
        (scan.Steps.Single().Done, scan.Steps.Single().Total).Should().Be((4, 10));
        scan.Summary.Should().NotContain("4").And.NotContain("9 d");
        store.Reads.Should().BeLessThanOrEqualTo(1, "only the highlight list reads, through the cache");
    }

    [Test]
    public async Task FirstScanPassInProgress_SuppressesCollectAdvice()
    {
        Rows(Minion(1, 10));

        (await Evaluate(Ctx(setup: i => OpenPass(i, 4, Now - CassandraPlacedMinionStore.Ttl - TimeSpan.FromDays(1))))).Should().BeEmpty();
    }

    [Test]
    public async Task StampBeyondTheRowTtl_LeavesTheScanToMinionScan()
        => (await Evaluate(Ctx(stamp: Now - CassandraPlacedMinionStore.Ttl - TimeSpan.FromDays(1)))).Should().BeEmpty();

    [Test]
    public async Task ManyEvaluations_ReadOnce()
    {
        Rows(Minion(1, 10));

        for (var i = 0; i < 20; i++)
            await Evaluate();

        store.Reads.Should().Be(1);
    }

    [Test]
    public async Task StoreFailure_Surfaces_AndIsNotRetriedWithinAMinute()
    {
        store.Failure = new InvalidOperationException("scylla down");

        var first = async () => await Evaluate();
        await first.Should().ThrowAsync<InvalidOperationException>();
        await first.Should().ThrowAsync<InvalidOperationException>();

        store.Reads.Should().Be(1);
    }

    [Test]
    public async Task FocusScope_WithoutTasks_Works()
    {
        Rows(Minion(1, 10));

        (await Evaluate(Ctx().WithoutTasks())).Should().ContainSingle();
    }

    // row filtering

    [Test]
    public async Task RowsOlderThanTheRowMaxAge_AreNotActedOn_ButCounted()
    {
        Rows(Minion(1, 10, seen: Now - MinionRowFilter.RowMaxAge - TimeSpan.FromHours(1)), Minion(2, 10));

        var item = (await Evaluate()).Single();

        item.Steps.Count(s => s.Text.Contains("collect all")).Should().Be(1);
        item.Steps.Single(s => s.Text.Contains("collect all")).Text.Should().Contain("(2, 70, 0)");
        item.Summary.Should().Contain("1 not seen for over 7 days");
    }

    [Test]
    public async Task UnlocatedRow_IsDropped_WhenANewerRowOfTheSameTypeExists()
    {
        var unlocated = Minion(0, 10, seen: seenAt - TimeSpan.FromMinutes(30)) with { Position = null };
        Rows(unlocated, Minion(5, 10));

        var item = (await Evaluate()).Single();

        item.Title.Should().Be("Collect 1 full minion");
    }

    [Test]
    public async Task ForgottenPosition_IsExcluded()
    {
        Rows(Minion(1, 10), Minion(2, 10));
        var forget = new RecommendationPreference { Kind = "minion_collect", ItemId = "minion_collect:pos:1,70,0", Disabled = true };

        var item = (await Evaluate(Ctx(Prefs(forget)))).Single();

        item.Title.Should().Be("Collect 1 full minion");
        item.Steps.Should().NotContain(s => s.Text.Contains("(1, 70, 0)"));
    }

    // mode A

    [Test]
    public async Task FullMinions_AreCollectedNow()
    {
        Rows(Minion(1, 10), Minion(2, 10), Minion(3, 0, perHour: 0.01));

        var item = (await Evaluate()).Single();

        item.Id.Should().Be("minion_collect:collect");
        item.Kind.Should().Be("minion_collect");
        item.Type.Should().Be(RecommendationTypes.Collect);
        item.Title.Should().Be("Collect 2 full minions");
        item.DueAt.Should().Be(Now);
        item.OnClick.Should().Be("/is");
        item.Steps[0].Text.Should().Be("Warp to your Island");
        item.Steps.Skip(1).Select(s => s.Text).Should().Equal("Redstone IX (1, 70, 0): collect all", "Redstone IX (2, 70, 0): collect all");
        item.Actions.Should().BeNull("no Derpy term is known");
        item.DataSeenAt.Should().Be(seenAt);
    }

    [Test]
    public async Task FillingMinion_IsDueALeadBeforeItIsFull()
    {
        Rows(Minion(1, 2));   // 8 slots to go at 1 slot an hour

        var item = (await Evaluate()).Single();

        item.DueAt.Should().BeCloseTo(seenAt.AddHours(8) - MinionMechanics.ReminderLead, TimeSpan.FromSeconds(1));
        item.Title.Should().Be("Collect 1 minion (full soon)");
    }

    [Test]
    public async Task HopperMinions_AreNotUrgent()
    {
        Rows(Minion(1, 10, shipping: "ENCHANTED_HOPPER"));

        (await Evaluate()).Should().BeEmpty();
    }

    [Test]
    public async Task StoredValue_IsTheItemsAtThePrices()
    {
        Rows(Minion(1, 10));
        var ctx = Ctx();
        ctx.Prices["REDSTONE"] = 10;

        (await Evaluate(ctx)).Single().Value.OneOffProfit.Should().Be(10 * 640);
    }

    [Test]
    public async Task ScheduledDerpy_OffersUntilDerpy_WhenItSavesASlot()
    {
        derpy.Outlook = Outlook(DerpyStatus.Scheduled, 3);
        Rows(Minion(1, 5));   // 5 slots held, nothing overflows before the term: all 5 can wait

        var item = (await Evaluate()).Single();

        item.Id.Should().Be("minion_collect:collect");
        var action = item.Actions.Single();
        action.Id.Should().Be("until_derpy");
        action.Label.Should().Be("Until Derpy");
        action.Hover.Should().Contain("+50% skill exp").And.Contain("Derpy takes office");
    }

    [Test]
    public async Task ScheduledDerpy_OffersNothing_WhenNothingWouldBeSaved()
    {
        derpy.Outlook = Outlook(DerpyStatus.Scheduled, 10);
        Rows(Minion(1, 10));   // full: the whole storage overflows

        (await Evaluate()).Single().Actions.Should().BeNull();
    }

    // mode B

    [Test]
    public async Task Marker_PlansOnlyTheOverflowBeforeDerpy()
    {
        derpy.Outlook = Outlook(DerpyStatus.Scheduled, 4);
        Rows(Minion(1, 9), Minion(2, 0, perHour: 0.5));   // the first overflows by a little over 3 slots, the second never
        var ctx = Ctx(Prefs(Marker(derpy.Outlook.TermStart)));

        var item = (await Evaluate(ctx)).Single();

        item.Id.Should().Be("minion_collect:derpy_claim");
        item.Title.Should().Be("Make room before Derpy: 1 minion");
        item.Steps[1].Text.Should().Be("Redstone IX (1, 70, 0): take 4 stacks of Redstone");
        item.Actions.Single().Id.Should().Be("resume_collect");
        item.DueAt.Should().BeAfter(Now.AddMinutes(-1));
    }

    [Test]
    public async Task Marker_WithNothingToClaim_EmitsNothing()
    {
        derpy.Outlook = Outlook(DerpyStatus.Scheduled, 4);
        Rows(Minion(1, 2));

        (await Evaluate(Ctx(Prefs(Marker(derpy.Outlook.TermStart))))).Should().BeEmpty();
    }

    [Test]
    public async Task TrailingDerpy_SaysItIsBehind()
    {
        derpy.Outlook = Outlook(DerpyStatus.Trailing, 4);
        Rows(Minion(1, 9));

        (await Evaluate(Ctx(Prefs(Marker(derpy.Outlook.TermStart))))).Single().Summary.Should().Contain("Derpy is behind in the vote");
    }

    [Test]
    public async Task MarkerOfAnotherTerm_IsIgnored_AndModeAApplies()
    {
        derpy.Outlook = Outlook(DerpyStatus.Scheduled, 4);
        Rows(Minion(1, 10));

        var item = (await Evaluate(Ctx(Prefs(Marker(derpy.Outlook.TermStart.AddHours(5)))))).Single();

        item.Id.Should().Be("minion_collect:collect");
    }

    [Test]
    public async Task Marker_WithUnknownOutlook_IsIgnored()
    {
        Rows(Minion(1, 10));

        (await Evaluate(Ctx(Prefs(Marker(Now.AddHours(4)))))).Single().Id.Should().Be("minion_collect:collect");
    }

    [Test]
    public async Task ExpiredMarker_IsIgnored()
    {
        derpy.Outlook = Outlook(DerpyStatus.Scheduled, 4);
        Rows(Minion(1, 10));

        (await Evaluate(Ctx(Prefs(Marker(Now.AddMinutes(-1)))))).Single().Id.Should().Be("minion_collect:collect");
    }

    // mode C

    [Test]
    public async Task DerpyInOffice_CollectsEverything_WithThePetFirst()
    {
        derpy.Outlook = Outlook(DerpyStatus.InOffice, -25);
        Rows(Minion(1, 5, seen: derpy.Outlook.TermStart.AddHours(-3)), Minion(2, 3, seen: derpy.Outlook.TermStart.AddHours(-3)));
        experience.Items["REDSTONE"] = new ItemExperience("mining", 0.2);
        pets.Flips["MINING"] = new PetLevelingFlip { ExpType = "MINING", Tag = "PET_ROCK", BuyPrice = 1_200_000 };
        var ctx = Ctx(setup: i => i.Pets = [new ExtractedInfo.PetState { Tag = "PET_ROCK" }]);

        var item = (await Evaluate(ctx)).Single();

        item.Id.Should().Be("minion_collect:derpy_term");
        item.Title.Should().Be("Derpy is mayor: collect all minions");
        item.Summary.Should().Contain("+50% skill exp").And.Contain("term ends in 4d 3h");
        item.Steps[0].Text.Should().StartWith("Hold your Rock: it levels most from Mining exp");
        item.Steps[1].Text.Should().Be("Warp to your Island");
        item.Steps.Skip(2).Should().HaveCount(2).And.OnlyContain(s => s.Text.EndsWith("collect all"));
    }

    [Test]
    public async Task Pet_NotOwned_NamesThePrice_AndWithoutAFlipOnlyTheSkill()
    {
        derpy.Outlook = Outlook(DerpyStatus.InOffice, -25);
        Rows(Minion(1, 5, seen: derpy.Outlook.TermStart.AddHours(-3)));
        experience.Items["REDSTONE"] = new ItemExperience("mining", 0.2);
        pets.Flips["MINING"] = new PetLevelingFlip { ExpType = "MINING", Tag = "PET_ROCK", BuyPrice = 1_200_000 };

        (await Evaluate()).Single().Steps[0].Text.Should().StartWith("Rock levels most from Mining exp (buy ~1.2M)");

        pets.Flips.Clear();
        (await Evaluate()).Single().Steps[0].Text.Should().Be("Hold a Mining pet");
    }

    [Test]
    public async Task Pet_WithoutItemExperience_UsesTheMinionSkill_AndSlayerCountsAsCombat()
    {
        derpy.Outlook = Outlook(DerpyStatus.InOffice, -25);
        Rows(Minion(1, 5, seen: derpy.Outlook.TermStart.AddHours(-3)) with { GeneratorTag = "REVENANT_GENERATOR_9", Type = "REVENANT" });

        (await Evaluate()).Single().Steps[0].Text.Should().Be("Hold a Combat pet");
    }

    [Test]
    public async Task Pet_HeldAlready_IsDone()
    {
        derpy.Outlook = Outlook(DerpyStatus.InOffice, -25);
        Rows(Minion(1, 5, seen: derpy.Outlook.TermStart.AddHours(-3)));
        experience.Items["REDSTONE"] = new ItemExperience("mining", 0.2);
        pets.Flips["MINING"] = new PetLevelingFlip { ExpType = "MINING", Tag = "PET_ROCK" };
        var ctx = Ctx(setup: i => i.LivePet = new GearPet { Type = "ROCK" });

        (await Evaluate(ctx)).Single().Steps[0].Status.Should().Be(GuideStepStatus.Done);
    }

    /// <summary>Measured in game (2026-12-07): 64 Enchanted Ice gave the matching Rock +9,408 pet exp and a Rat of another skill +3,136.</summary>
    [Test]
    public void PetExp_ReproducesTheMeasurement_OfSixtyFourEnchantedIce()
    {
        experience.Items["ENCHANTED_ICE"] = new ItemExperience("mining", 80);
        var minion = Minion(1, 0) with { Type = "ICE", GeneratorTag = "ICE_GENERATOR_11", Storage = [new MinionStack("ENCHANTED_ICE", 64)] };
        var fill = MinionFillModel.Create(minion);
        var claims = new List<MinionClaim> { new(fill, "k", 1, 1, true, Now, Now, Now, []) };

        var matching = MinionCollectText.ExpectedPetExperience(claims, experience, "MINING", derpyActive: false);

        matching.Should().BeApproximately(9408, 0.5);
        (matching * MinionMechanics.NonMatchingPetExpShare).Should().BeApproximately(3136, 0.5);
    }

    [Test]
    public async Task PetStep_MentionsTheExpAndTheThird()
    {
        derpy.Outlook = Outlook(DerpyStatus.InOffice, -25);
        Rows(Minion(1, 0, seen: derpy.Outlook.TermStart.AddHours(-3)) with { Storage = [new MinionStack("ENCHANTED_ICE", 64)], Type = "ICE", GeneratorTag = "ICE_GENERATOR_11" });
        experience.Items["ENCHANTED_ICE"] = new ItemExperience("mining", 80);
        pets.Flips["MINING"] = new PetLevelingFlip { ExpType = "MINING", Tag = "PET_ROCK", BuyPrice = 1_200_000 };

        // Derpy's 1.5x applies on top of the measured 9,408
        (await Evaluate()).Single().Steps[0].Text.Should().EndWith("; ~+14.1k pet exp (another pet gets a third)");
    }

    // throttling, titles, claimed value

    [Test]
    public async Task ThrottledRead_KeepsTheDueTime_AndAsksForARefreshAtTheThrottleEnd()
    {
        Rows(Minion(1, 10));
        var first = (await Evaluate()).Single();
        clock.Advance(TimeSpan.FromSeconds(5));
        var changed = Ctx(stamp: seenAt.AddSeconds(5));

        var item = (await Evaluate(changed)).Single();

        store.Reads.Should().Be(1);
        item.DueAt.Should().Be(first.DueAt);
        item.IsDue(Now).Should().BeTrue();
        item.RefreshAt.Should().Be(Now + PlacedMinionCache.MinRereadInterval);
    }

    [Test]
    public async Task NextEventAt_IncludesTheRefreshTime()
    {
        Rows(Minion(1, 10));
        await Evaluate();
        var item = (await Evaluate(Ctx(stamp: seenAt.AddSeconds(5)))).Single();
        var plan = new RecommendationPlan { Checklist = [item] };

        RecommendationPlanBuilder.NextEventAt(plan, Now).Should().Be(item.RefreshAt);
    }

    [Test]
    public async Task Title_SaysFullOnlyForMinionsThatAreFullNow()
    {
        Rows(Minion(1, 10), Minion(2, 9));   // the second fills within the hour

        (await Evaluate()).Single().Title.Should().Be("Collect 2 minions (1 full)");
    }

    [Test]
    public async Task OnlyFullMinions_AreNamedFull()
    {
        Rows(Minion(1, 10), Minion(2, 10));

        (await Evaluate()).Single().Title.Should().Be("Collect 2 full minions");
    }

    [Test]
    public async Task ModeB_ValueIsOnlyTheClaimedStacks()
    {
        derpy.Outlook = Outlook(DerpyStatus.Scheduled, 4);
        Rows(Minion(1, 9));
        var ctx = Ctx(Prefs(Marker(derpy.Outlook.TermStart)));
        ctx.Prices["REDSTONE"] = 10;

        var item = (await Evaluate(ctx)).Single();

        item.Value.OneOffProfit.Should().Be(4 * 64 * 10, "4 stacks are taken, not the 9 in storage");
    }

    // real upload

    private static (List<Item> Items, MinionPosition Position) FullDarkOak()
    {
        var json = JObject.Parse(File.ReadAllText("Mock/fullDarkOakMinion.json"))["Chest"];
        var items = json["Items"].Select(t => t.Type == JTokenType.Null ? null : new Item
        {
            ItemName = (string)t["ItemName"], Tag = (string)t["Tag"], Description = (string)t["Description"], Count = (int?)t["Count"]
        }).ToList();
        items.AddRange(Enumerable.Repeat<Item>(null, 36));
        var p = json["Position"];
        return (items, new MinionPosition((int)p["X"], (int)p["Y"], (int)p["Z"]));
    }

    [Test]
    public void RealFullUpload_IsParsed()
    {
        var (items, position) = FullDarkOak();

        var minion = PlacedMinionParser.Parse(items, position, seenAt);

        minion.Type.Should().Be("DARK_OAK");
        minion.Tier.Should().Be(11);
        minion.SecondsBetweenActions.Should().Be(20);
        minion.MaxStorage.Should().Be(960);
        minion.ResourcesGenerated.Should().Be(3_825_769);
        minion.Upgrades.Should().Equal("SUPER_COMPACTOR_3000");
        minion.Fuel.Should().Be("ENCHANTED_LAVA_BUCKET");
        minion.UnlockedSlots.Should().Be(15);
        minion.Storage.Should().HaveCount(15).And.OnlyContain(s => s.Count == 64);
        minion.Storage.Count(s => s.Tag == "ENCHANTED_DARK_OAK_LOG").Should().Be(13);
        minion.Storage.Count(s => s.Tag == "LOG_2:1").Should().Be(2);
        minion.Position.Should().Be(new MinionPosition(11, 100, 8));
    }

    [Test]
    public void RealFullUpload_IsFullAtItsViewTime_WithTheCompactorResidueUnusable()
    {
        var (items, position) = FullDarkOak();
        var fill = MinionFillModel.Create(PlacedMinionParser.Parse(items, position, seenAt));

        fill.OccupiedSlots.Should().Be(15);
        fill.CapacitySlots.Should().Be(12, "15 unlocked slots less 3 that raw items below the 160 needed stay in");
        MinionFillModel.FullAt(fill).Should().Be(seenAt);
        MinionFillModel.OccupancyAt(fill, seenAt).Should().Be(fill.CapacitySlots);
    }

    [Test]
    public async Task RealFullUpload_IsCollectedNow()
    {
        var (items, position) = FullDarkOak();
        Rows(PlacedMinionParser.Parse(items, position, seenAt));

        var item = (await Evaluate()).Single();

        item.Id.Should().Be("minion_collect:collect");
        item.Title.Should().Be("Collect 1 full minion");
        item.DueAt.Should().Be(Now);
        item.Steps[1].Text.Should().Be("Dark Oak XI (11, 100, 8): collect all");
    }
}
