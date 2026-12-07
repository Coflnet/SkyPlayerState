#nullable disable
using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using NUnit.Framework;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Models;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class MinionProviderTests
{
    private static readonly Guid Profile = Guid.NewGuid();

    private static MinionProvider Provider() => new(new PlacedMinionCache(new CountingMinionStore(), new ManualTimeProvider(Now)));

    private static async Task<System.Collections.Generic.IReadOnlyList<Recommendation>> Evaluate(Action<ExtractedInfo> setup = null, RecommendationPreferences prefs = null)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        setup?.Invoke(state.ExtractedInfo);
        return await Provider().Evaluate(Context(state, null, prefs), default);
    }

    [Test]
    public async Task NoMinionSeenForTheProfile_EmitsTheScan()
    {
        var items = await Evaluate();

        var scan = items.Should().ContainSingle().Subject;
        scan.Kind.Should().Be("minion_scan");
        scan.Type.Should().Be(RecommendationTypes.Scan);
        scan.Title.Should().Be("Open your minions");
        scan.Value.Should().BeNull();
        scan.Steps.Single().Should().BeEquivalentTo(new GuideStep { Text = "Open each of your minions once", Status = GuideStepStatus.Todo });
        scan.Steps.Single().Total.Should().BeNull();
    }

    [Test]
    public async Task MinionSeenForTheProfile_EmitsNothing()
        => (await Evaluate(i => i.MinionsSeenAt[Profile] = DateTime.UtcNow)).Should().BeEmpty();

    [Test]
    public async Task MinionSeenLongerAgoThanTheRowTtl_EmitsTheScanAgain()
        => (await Evaluate(i => i.MinionsSeenAt[Profile] = Now - CassandraPlacedMinionStore.Ttl - TimeSpan.FromDays(1))).Should().HaveCount(1);

    [Test]
    public async Task Scan_OpensThePrivateIsland()
        => (await Evaluate()).Single().OnClick.Should().Be("/is");

    [Test]
    public async Task MinionsSeenOnAnotherProfile_DoNotCount()
        => (await Evaluate(i => i.MinionsSeenAt[Guid.NewGuid()] = DateTime.UtcNow)).Should().HaveCount(1);

    [Test]
    public async Task UnknownProfile_EmitsTheScan()
    {
        var items = await Provider().Evaluate(Context(State()), default);

        items.Should().HaveCount(1);
    }

    [Test]
    public async Task HiddenKind_EmitsNothing()
    {
        var prefs = new RecommendationPreferences { Entries = [new RecommendationPreference { Kind = "minion_scan", ItemId = "", Disabled = true }] };

        (await Evaluate(prefs: prefs)).Should().BeEmpty();
    }

    [Test]
    public void Provider_HasNoStoreDependency_OnlyTheCache()
        => typeof(MinionProvider).GetConstructors().Single().GetParameters().Select(p => p.ParameterType).Should().Equal(typeof(IPlacedMinionCache));

    [Test]
    public void Kind_IsDefaultEnabled_WithoutTaskList()
    {
        var kind = Provider().Kinds.Single();

        kind.Should().BeEquivalentTo(new RecommendationKindInfo { Kind = "minion_scan", DisplayName = "Minions", Group = "Minions", DefaultEnabled = true, NeedsTaskList = false });
    }

    private static void OpenMinions(ExtractedInfo info, int count, int? placed)
    {
        if (placed != null)
            info.MinionCounts[Profile] = new MinionCountReading { Placed = placed.Value, Max = 31, SeenAt = Now };
        for (var i = 0; i < count; i++)
        {
            var minion = new PlacedMinion { GeneratorTag = "LILY_PAD_GENERATOR_7", Position = new MinionPosition(i, 70, 0), SeenAt = Now };
            MinionScans.Opened(info, minion);
            info.MinionsSeenAt[Profile] = Now;
        }
    }

    [Test]
    public async Task ScanInProgress_ShowsOpenedOfPlaced_OnTheStep()
    {
        var scan = (await Evaluate(i => OpenMinions(i, 3, 22))).Single();

        scan.Id.Should().Be("minion_scan:scan");
        var step = scan.Steps.Single();
        (step.Done, step.Total, step.Status).Should().Be((3, 22, GuideStepStatus.Doing));
    }

    [Test]
    public async Task ScanInProgress_WithoutPlacedCount_HasNoTotal()
    {
        var step = (await Evaluate(i => OpenMinions(i, 3, null))).Single().Steps.Single();

        (step.Done, step.Total).Should().Be((3, (int?)null));
    }

    [Test]
    public async Task ScanFinished_EmitsNothing()
        => (await Evaluate(i => OpenMinions(i, 4, 4))).Should().BeEmpty();

    [Test]
    public async Task ScanIdleForTenMinutes_EmitsNothing()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        OpenMinions(state.ExtractedInfo, 3, 22);

        var items = await Provider().Evaluate(Context(state, now: Now + MinionScans.IdleTimeout + TimeSpan.FromMinutes(1)), default);

        items.Should().BeEmpty();
    }

    [Test]
    public async Task OneMoreMinionOpened_ChangesTheFocusHash_ButNotTitleOrSummary()
    {
        var before = (await Evaluate(i => OpenMinions(i, 3, 22))).Single();
        var after = (await Evaluate(i => OpenMinions(i, 4, 22))).Single();

        after.Title.Should().Be(before.Title);
        after.Summary.Should().Be(before.Summary);
        Hash(after).Should().NotBe(Hash(before), "a progress change must reach the HUD through the push");
        Hash((await Evaluate(i => OpenMinions(i, 3, 22))).Single()).Should().Be(Hash(before));
    }

    private static string Hash(Recommendation item)
        => RecommendationFocusService.FocusHash(new FocusSnapshot { Focus = item, Status = FocusStatuses.Ok });
}
