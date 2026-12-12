using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class RecommendationPreferenceReaderTests
{
    [Test]
    public async Task PushReadsWithinFiveSeconds_AskTheStoreOnce()
    {
        var (_, contexts, prefs, time) = Engine();

        await contexts.Reader.Read(Uuid, default, allowFresh: true);
        await contexts.Reader.Read(Uuid, default, allowFresh: true);
        prefs.Reads.Should().Be(1, "every focus push run reads the preferences");

        time.Advance(RecommendationPreferenceReader.FreshFor);
        await contexts.Reader.Read(Uuid, default, allowFresh: true);
        prefs.Reads.Should().Be(2);
    }

    [Test]
    public async Task AWriteOnAnotherPod_IsSeenByTheNextRestRead_WhilePushReadsUseTheFreshCopy()
    {
        // regression: /cofl op skip went to pod A, the redraw GET to pod B, which served 5 s old preferences
        var (_, contexts, prefs, _) = Engine();
        await contexts.Reader.Read(Uuid, default);

        await prefs.Set(Uuid, "forge", "", true, null);

        (await contexts.Reader.Read(Uuid, default, allowFresh: true)).Preferences.Entries.Should().BeEmpty("the push path may use the copy");
        (await contexts.Reader.Read(Uuid, default)).Preferences.Entries.Should().ContainSingle("REST reads always ask the store");
    }

    [Test]
    public async Task RestReads_AlwaysAskTheStore()
    {
        var (engine, contexts, prefs, _) = Engine();

        await contexts.Reader.Read(Uuid, default);
        await engine.GetPlan(Player, default);

        prefs.Reads.Should().Be(2);
    }

    [Test]
    public async Task AWriteThroughThisPod_IsSeenByTheNextReadRightAway()
    {
        var (engine, contexts, _, _) = Engine();
        await contexts.Reader.Read(Uuid, default, allowFresh: true);

        await engine.SetPreference(Player, Uuid, "forge", "", true, null);
        var read = await contexts.Reader.Read(Uuid, default, allowFresh: true);

        read.Preferences.Entries.Should().ContainSingle(e => e.Kind == "forge" && e.Disabled);
    }

    [Test]
    public async Task AClearThroughThisPod_IsSeenByTheNextReadRightAway()
    {
        var (engine, contexts, _, _) = Engine();
        await engine.SetPreference(Player, Uuid, "forge", "", true, null);
        await contexts.Reader.Read(Uuid, default, allowFresh: true);

        await engine.ClearPreferences(Player, Uuid);

        (await contexts.Reader.Read(Uuid, default, allowFresh: true)).Preferences.Entries.Should().BeEmpty();
    }

    [Test]
    public async Task AWriteOnAnotherPod_ReachesPushReadsWithinFiveSeconds()
    {
        var (_, contexts, prefs, time) = Engine();
        await contexts.Reader.Read(Uuid, default, allowFresh: true);

        await prefs.Set(Uuid, "forge", "", true, null);
        time.Advance(RecommendationPreferenceReader.FreshFor);

        (await contexts.Reader.Read(Uuid, default, allowFresh: true)).Preferences.Entries.Should().ContainSingle();
    }
}
