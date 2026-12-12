#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class MinionScanPositionsTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private CountingMinionStore store;
    private MinionProvider scanProvider;
    private MinionCollectProvider collectProvider;

    [SetUp]
    public void Setup()
    {
        store = new();
        var cache = new PlacedMinionCache(store, new ManualTimeProvider(Now));
        scanProvider = new MinionProvider(cache);
        collectProvider = new MinionCollectProvider(cache, new StubDerpy(), new FakeMinionExperience(), new FakePetSource());
    }

    private static PlacedMinion Row(int x, DateTime? seen = null, bool chest = false, bool positioned = true) => new()
    {
        GeneratorTag = chest ? MinionChest.Tag : "LILY_PAD_GENERATOR_7", SeenAt = seen ?? Now - TimeSpan.FromDays(1),
        Position = positioned ? new MinionPosition(x, 70, 0) : null
    };

    private void Rows(params PlacedMinion[] rows) => store.Rows[Profile] = rows.ToList();

    private static readonly DateTime LastScan = Now - TimeSpan.FromDays(9);

    /// <summary>
    /// A state at home with an open refresh pass: the last scan was <paramref name="previous"/>, <paramref name="opened"/> minions
    /// at x = 0..opened-1 were opened just now.
    /// </summary>
    private RecommendationContext Ctx(int opened, DateTime? previous = null, Action<ExtractedInfo> setup = null, RecommendationPreferences prefs = null)
    {
        var state = State();
        var info = state.ExtractedInfo;
        info.CurrentProfileId = Profile;
        info.CurrentLocation = "Your Island";
        info.CurrentLocationSeenAt = Now;
        info.MinionCounts[Profile] = new MinionCountReading { Placed = 100, Max = 100, SeenAt = Now };
        if (previous != null)
            info.MinionsSeenAt[Profile] = previous.Value;
        for (var i = 0; i < opened; i++)
        {
            MinionScans.Opened(info, Row(i, Now));
            info.MinionsSeenAt[Profile] = Now;
        }
        setup?.Invoke(info);
        return Context(state, null, prefs);
    }

    private async Task<Recommendation> FirstScan(RecommendationContext ctx) => (await scanProvider.Evaluate(ctx, default)).Single();

    private static string Keys(Recommendation item) => string.Join(" ", item.Positions.Select(p => $"{p.X},{p.Y},{p.Z}"));

    private static PlacedMinion Batch(int x) => Row(x, LastScan);

    private static RecommendationPreferences Forgot(int x) => new()
    {
        Entries = [new RecommendationPreference { Kind = "minion_collect", ItemId = MinionRowFilter.ForgetId(new MinionPosition(x, 70, 0)), Disabled = true }]
    };

    [Test]
    public async Task RefreshPass_ListsTheLastBatchNotOpenedInThisPass()
    {
        Rows(Batch(0), Batch(1), Batch(2), Batch(3));

        var items = await collectProvider.Evaluate(Ctx(2, LastScan), default);

        var scan = items.Single();
        scan.Id.Should().Be("minion_collect:refresh");
        Keys(scan).Should().Be("2,70,0 3,70,0");
    }

    [Test]
    public async Task GhostRowFromLongBeforeTheLastBatch_IsNotListed()
    {
        Rows(Batch(1), Batch(2), Row(9, Now - TimeSpan.FromDays(90)));

        var scan = (await collectProvider.Evaluate(Ctx(1, LastScan), default)).Single();

        Keys(scan).Should().Be("1,70,0 2,70,0");
    }

    [Test]
    public async Task ForgottenPosition_IsNotListed()
    {
        Rows(Batch(1), Batch(2));

        var scan = (await collectProvider.Evaluate(Ctx(1, LastScan, prefs: Forgot(2)), default)).Single();

        Keys(scan).Should().Be("1,70,0");
    }

    [Test]
    public async Task FirstScan_HasNoBatch_AndListsNothing()
    {
        Rows(Row(1), Row(2));

        var scan = await FirstScan(Ctx(1));

        scan.Positions.Should().BeNull();
        scan.Steps.Single().Done.Should().Be(1);
    }

    [Test]
    public async Task ScanAfterTheRowTtl_ListsNothing_BecauseNoRowIsLeft()
    {
        Rows(Row(1, Now - CassandraPlacedMinionStore.Ttl - TimeSpan.FromDays(1)));

        var scan = await FirstScan(Ctx(1, Now - CassandraPlacedMinionStore.Ttl - TimeSpan.FromDays(1)));

        scan.Positions.Should().BeNull();
    }

    [Test]
    public async Task MoreThanThirtyKnown_AreCapped()
    {
        Rows(Enumerable.Range(1, 45).Select(Batch).ToArray());

        var scan = (await collectProvider.Evaluate(Ctx(1, LastScan), default)).Single();

        scan.Positions.Should().HaveCount(MinionScanPositions.Cap);
    }

    [Test]
    public async Task ChestsAndPositionlessRows_AreNotHighlighted()
    {
        Rows(Row(2, LastScan, chest: true), Row(3, LastScan, positioned: false), Batch(4));

        var scan = (await collectProvider.Evaluate(Ctx(1, LastScan), default)).Single();

        Keys(scan).Should().Be("4,70,0");
    }

    [Test]
    public async Task NoScanPassOpen_ReadsNoRows()
    {
        Rows(Batch(1));

        var items = await scanProvider.Evaluate(Ctx(0, setup: i => i.MinionsSeenAt[Profile] = Now), default);

        items.Should().BeEmpty();
        store.Reads.Should().Be(0);
    }

    [Test]
    public async Task HiddenKind_ReadsNoRows()
    {
        Rows(Batch(1));
        var prefs = new RecommendationPreferences { Entries = [new RecommendationPreference { Kind = "minion_scan", ItemId = "", Disabled = true }] };

        (await scanProvider.Evaluate(Ctx(1, prefs: prefs), default)).Should().BeEmpty();
        store.Reads.Should().Be(0);
    }

    private async Task<Recommendation> RefreshAt(Action<ExtractedInfo> location)
    {
        Rows(Batch(1), Batch(2));
        return (await collectProvider.Evaluate(Ctx(1, LastScan, location), default)).Single();
    }

    [Test]
    public async Task AtHome_ListsThePositions()
        => Keys(await RefreshAt(_ => { })).Should().Be("1,70,0 2,70,0");

    [Test]
    public async Task OnAnotherIsland_HasNoPositions()
    {
        var scan = await RefreshAt(i => i.CurrentLocation = "Village");

        scan.Positions.Should().BeNull();
        scan.Steps.Single().Done.Should().Be(1, "the scan itself is still shown");
    }

    [Test]
    public async Task UnknownLocation_HasNoPositions()
        => (await RefreshAt(i => i.CurrentLocation = "Unknown")).Positions.Should().BeNull();

    [Test]
    public async Task StaleLocation_HasNoPositions()
        => (await RefreshAt(i => i.CurrentLocationSeenAt = Now - TimeSpan.FromHours(1))).Positions.Should().BeNull();

    [Test]
    public async Task FriendsIsland_HasNoPositions()
    {
        var scan = await RefreshAt(i =>
        {
            i.CurrentIsland = "Private Island";
            i.CurrentIslandAt = Now;
            i.CurrentLocation = "Village";
        });

        scan.Positions.Should().BeNull("the tab says Private Island but the scoreboard zone is not Your Island");
    }

    [Test]
    public async Task FailedRead_KeepsTheScanWithoutPositions()
    {
        store.Failure = new InvalidOperationException("scylla down");

        var scan = (await collectProvider.Evaluate(Ctx(1, LastScan), default)).Single();

        scan.Positions.Should().BeNull();
    }

    [Test]
    public async Task WithoutCache_HasNoPositions()
    {
        Rows(Batch(1));

        var scan = (await new MinionProvider(null).Evaluate(Ctx(1), default)).Single();

        scan.Positions.Should().BeNull();
    }

    [Test]
    public void PositionsChange_ChangeTheFocusHash()
    {
        Recommendation Item(params int[] xs) => new()
        {
            Kind = "minion_scan", Id = "minion_scan:scan", Positions = xs.Select(x => new GuidePosition { X = x }).ToList()
        };
        string Hash(Recommendation i) => RecommendationFocusService.FocusHash(new FocusSnapshot { Focus = i, Status = FocusStatuses.Ok });

        Hash(Item(1, 2)).Should().NotBe(Hash(Item(2)));
        Hash(Item(1, 2)).Should().Be(Hash(Item(1, 2)));
    }
}
