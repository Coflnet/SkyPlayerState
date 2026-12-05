using System;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class TravelStepTests
{
    private static GuideStep StepFor(TravelDestination destination, Action<ExtractedInfo> setup, StateObject state = null)
    {
        state ??= State();
        setup(state.ExtractedInfo);
        return TravelStep.Step(destination, Context(state));
    }

    [TestCase("The Garden", "Garden")]
    [TestCase(" The Garden", "Garden")]
    [TestCase("Pet Care", "Hub")]
    [TestCase("Your Island", "Private Island")]
    public void ScoreboardZone_ResolvesToItsIsland(string zone, string island)
    {
        var info = new ExtractedInfo { CurrentLocation = zone, CurrentLocationSeenAt = Now };

        TravelStep.LocationOf(info).Island.Should().Be(island);
    }

    [Test]
    public void FreshMatch_IsDone_AndExactlyAtTheWindowStillCounts()
    {
        StepFor(TravelStep.Hub, i => { i.CurrentLocation = "Pet Care"; i.CurrentLocationSeenAt = Now - TravelStep.FreshnessWindow; })
            .Status.Should().Be(GuideStepStatus.Done);
    }

    [Test]
    public void OlderThanTheWindow_IsTodo()
    {
        StepFor(TravelStep.Hub, i => { i.CurrentLocation = "Pet Care"; i.CurrentLocationSeenAt = Now - TravelStep.FreshnessWindow - TimeSpan.FromSeconds(1); })
            .Status.Should().Be(GuideStepStatus.Todo);
    }

    [Test]
    public void UnknownLocation_IsTodoWithTheWarp()
    {
        var step = StepFor(TravelStep.PrivateIsland, _ => { });

        (step.Text, step.OnClick, step.Status).Should().Be(("Warp to your Island", "/is", GuideStepStatus.Todo));
    }

    [Test]
    public void OtherIsland_IsTodo()
    {
        StepFor(TravelStep.Garden, i => { i.CurrentLocation = "Pet Care"; i.CurrentLocationSeenAt = Now; })
            .Status.Should().Be(GuideStepStatus.Todo);
    }

    [Test]
    public void NewerTabIsland_WinsOverAnOlderScoreboardZone()
    {
        var step = StepFor(TravelStep.Garden, i =>
        {
            i.CurrentLocation = "Pet Care";
            i.CurrentLocationSeenAt = Now.AddMinutes(-2);
            i.CurrentIsland = "Garden";
            i.CurrentIslandAt = Now.AddSeconds(-5);
        });

        step.Status.Should().Be(GuideStepStatus.Done);
    }

    [Test]
    public void LocationSeenBeforeTheFirstLogin_DoesNotCount()
    {
        var state = State();
        state.AuthenticatedSince = Now.AddMinutes(-1);

        StepFor(TravelStep.Hub, i => { i.CurrentLocation = "Pet Care"; i.CurrentLocationSeenAt = Now.AddMinutes(-2); }, state)
            .Status.Should().Be(GuideStepStatus.Todo);
    }

    [Test]
    public void For_UsesTheTaskWarp_AndNullWithoutOne()
    {
        TravelStep.For("Garden", "/warp garden").Should().BeSameAs(TravelStep.Garden);
        TravelStep.For("Crimson Isle", "/warp isle").Label.Should().Be("Crimson Isle");
        TravelStep.For("Crimson Isle", null).Should().BeNull();
    }
}
