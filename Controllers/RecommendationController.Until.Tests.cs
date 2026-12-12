using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerName.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Recommendations;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.AspNetCore.Mvc;
using Moq;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Controllers;

public class RecommendationControllerUntilTests
{
    private const string Item = MinionCollectProvider.UntilDerpyId;
    private RecommendationController controller = null!;
    private FlakyPreferenceStore prefs = null!;
    private StubDerpy derpy = null!;
    private DateTime termStart;

    [SetUp]
    public void SetUp()
    {
        var provider = new StubProvider(Kind("minion_collect"), Kind("forge"));
        var (engine, contexts, store, time) = Engine(provider);
        prefs = store;
        var persistence = new Mock<IPersistenceService>();
        persistence.Setup(p => p.GetStateObject(Player)).ReturnsAsync(State());
        var focus = new RecommendationFocusService(engine, contexts, new InMemoryFocusSessionStore(), null, time);
        termStart = Now.AddDays(35);
        derpy = new StubDerpy(new DerpyOutlook(DerpyStatus.Scheduled, 536, termStart, termStart.AddHours(124)));
        controller = new RecommendationController(engine, focus, prefs, persistence.Object, time, derpy, Mock.Of<IPlayerNameApi>());
    }

    private static RecommendationPreferenceUpdate Until(string until = "derpy") => new() { Until = until };

    [Test]
    public async Task UntilDerpy_SnoozesTheMarkerUntilTheTermStart_BeyondTheMaxSnooze()
    {
        (termStart - Now).Should().BeGreaterThan(TimeSpan.FromDays(30));

        var result = await controller.SetItemPreference(Player, "minion_collect", Item, Until());

        var entry = result.Value!.Entries.Single();
        entry.Kind.Should().Be("minion_collect");
        entry.ItemId.Should().Be(Item);
        entry.Disabled.Should().BeFalse();
        entry.SnoozedUntil.Should().Be(termStart);
    }

    [TestCase(DerpyStatus.Unknown)]
    [TestCase(DerpyStatus.InOffice)]
    public async Task WithoutAScheduledTerm_Is409(DerpyStatus status)
    {
        derpy.Outlook = new DerpyOutlook(status, 536, termStart, termStart.AddHours(124));

        var result = await controller.SetItemPreference(Player, "minion_collect", Item, Until());

        result.Result.Should().BeOfType<ConflictObjectResult>();
        (await prefs.Get(Uuid)).Entries.Should().BeEmpty();
    }

    [Test]
    public async Task UnknownUntilValue_IsRejected()
        => (await controller.SetItemPreference(Player, "minion_collect", Item, Until("tomorrow"))).Result.Should().BeOfType<BadRequestObjectResult>();

    [Test]
    public async Task Until_WithASnoozeLength_IsRejected()
        => (await controller.SetItemPreference(Player, "minion_collect", Item, new() { Until = "derpy", SnoozeMinutes = 60 })).Result.Should().BeOfType<BadRequestObjectResult>();

    [Test]
    public async Task Until_WithDisabled_IsRejected()
        => (await controller.SetItemPreference(Player, "minion_collect", Item, new() { Until = "derpy", Disabled = true })).Result.Should().BeOfType<BadRequestObjectResult>();

    [Test]
    public async Task Until_ForAnotherItemOrKind_IsRejected()
    {
        (await controller.SetItemPreference(Player, "minion_collect", "minion_collect:collect", Until())).Result.Should().BeOfType<BadRequestObjectResult>();
        (await controller.SetItemPreference(Player, "forge", "forge:fill", Until())).Result.Should().BeOfType<BadRequestObjectResult>();
        (await controller.SetKindPreference(Player, "minion_collect", Until())).Result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Test]
    public async Task Resume_IsTheExistingDelete()
    {
        await controller.SetItemPreference(Player, "minion_collect", Item, Until());

        var result = await controller.ClearItemPreference(Player, "minion_collect", Item);

        result.Value!.Entries.Should().BeEmpty();
    }

    [Test]
    public async Task SnoozeMinutes_StillBoundedByTheMaxSnooze()
        => (await controller.SetItemPreference(Player, "minion_collect", "minion_collect:collect", new() { SnoozeMinutes = 91 * 24 * 60 })).Result.Should().BeOfType<BadRequestObjectResult>();
}
