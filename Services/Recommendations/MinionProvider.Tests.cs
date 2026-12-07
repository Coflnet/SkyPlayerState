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

    private static async Task<System.Collections.Generic.IReadOnlyList<Recommendation>> Evaluate(Action<ExtractedInfo> setup = null, RecommendationPreferences prefs = null)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        setup?.Invoke(state.ExtractedInfo);
        return await new MinionProvider().Evaluate(Context(state, null, prefs), default);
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
        var items = await new MinionProvider().Evaluate(Context(State()), default);

        items.Should().HaveCount(1);
    }

    [Test]
    public async Task HiddenKind_EmitsNothing()
    {
        var prefs = new RecommendationPreferences { Entries = [new RecommendationPreference { Kind = "minion_scan", ItemId = "", Disabled = true }] };

        (await Evaluate(prefs: prefs)).Should().BeEmpty();
    }

    [Test]
    public void Provider_HasNoStoreDependency_SoEvaluationNeverReadsTheTable()
        => typeof(MinionProvider).GetConstructors().Single().GetParameters().Should().BeEmpty();

    [Test]
    public void Kind_IsDefaultEnabled_WithoutTaskList()
    {
        var kind = new MinionProvider().Kinds.Single();

        kind.Should().BeEquivalentTo(new RecommendationKindInfo { Kind = "minion_scan", DisplayName = "Minions", Group = "Minions", DefaultEnabled = true, NeedsTaskList = false });
    }
}
