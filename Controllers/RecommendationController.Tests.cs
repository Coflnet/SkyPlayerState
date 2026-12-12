using System.Collections.Generic;
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerName.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Recommendations;
using Microsoft.AspNetCore.Mvc;
using Moq;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Controllers;

public class RecommendationControllerTests
{
    private StubProvider provider;
    private RecommendationEngine engine;
    private FlakyPreferenceStore prefs;
    private FakeContextFactory contexts;
    private Mock<IPersistenceService> persistence;
    private Mock<IPlayerNameApi> names;
    private RecommendationController controller;
    private InMemoryFocusSessionStore sessions;
    private ManualTimeProvider clock;

    [SetUp]
    public void SetUp()
    {
        provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        (engine, contexts, prefs, var time) = Engine(provider);
        persistence = new Mock<IPersistenceService>();
        names = new Mock<IPlayerNameApi>();
        names.Setup(n => n.PlayerNameNameUuidGetAsync(Uuid.ToString("N"), 0, default)).ReturnsAsync($"\"{Player}\"");
        persistence.Setup(p => p.GetStateObject(Player)).ReturnsAsync(State());
        // the real store answers an unknown name with an empty state, not null
        persistence.Setup(p => p.GetStateObject("Nobody")).ReturnsAsync(new StateObject { PlayerId = "Nobody" });
        sessions = new InMemoryFocusSessionStore();
        var focus = new RecommendationFocusService(engine, contexts, sessions, null, time);
        clock = time;
        controller = new RecommendationController(engine, focus, prefs, persistence.Object, time, new StubDerpy(), names.Object);
    }

    private static RecommendationPreferenceUpdate Snooze(int minutes) => new() { SnoozeMinutes = minutes };

    [Test]
    public async Task UnknownKind_IsRejected()
    {
        var result = await controller.SetKindPreference(Player, "nope", new RecommendationPreferenceUpdate { Disabled = true });

        result.Result.Should().BeOfType<BadRequestObjectResult>();
        (await prefs.Get(Uuid)).Entries.Should().BeEmpty();
    }

    [Test]
    public async Task MissingStateOrEmptyUuid_IsRejected()
    {
        (await controller.SetKindPreference("Nobody", "forge", Snooze(60))).Result.Should().BeOfType<NotFoundObjectResult>();
        persistence.Setup(p => p.GetStateObject("Gone")).ReturnsAsync((StateObject)null);
        (await controller.SetKindPreference("Gone", "forge", Snooze(60))).Result.Should().BeOfType<NotFoundObjectResult>();
        (await controller.PinFocus("Nobody", new FocusPin { Kind = "forge" }, default)).Result.Should().BeOfType<NotFoundObjectResult>();
        (await controller.UnpinFocus("Nobody", default)).Result.Should().BeOfType<NotFoundObjectResult>();
        (await controller.ClearPreferences("Nobody")).Result.Should().BeOfType<NotFoundObjectResult>();
        (await controller.GetPreferences(Guid.Empty.ToString("N"))).Result.Should().BeOfType<NotFoundObjectResult>();
        names.VerifyNoOtherCalls();
    }

    [TestCase(0)]
    [TestCase(-5)]
    [TestCase(90 * 24 * 60 + 1)]
    public async Task SnoozeOutOfBounds_IsRejected(int minutes)
    {
        (await controller.SetKindPreference(Player, "forge", Snooze(minutes))).Result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Test]
    public async Task ItemIdTooLongOrOfAnotherKind_IsRejected()
    {
        var tooLong = "forge:" + new string('x', RecommendationController.MaxItemIdLength);
        (await controller.SetItemPreference(Player, "forge", tooLong, Snooze(60))).Result.Should().BeOfType<BadRequestObjectResult>();
        (await controller.SetItemPreference(Player, "forge", "kat:start", Snooze(60))).Result.Should().BeOfType<BadRequestObjectResult>();
        (await controller.PinFocus(Player, new FocusPin { Kind = "forge", ItemId = tooLong }, default)).Result
            .Should().BeOfType<BadRequestObjectResult>();
        (await controller.PinFocus(Player, new FocusPin { Kind = "nope" }, default)).Result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Test]
    public async Task ValidSnooze_IsStored_AndInvalidatesTheCachedPlan()
    {
        await engine.GetPlan(Player, default);

        var result = await controller.SetItemPreference(Player, "forge", "forge:fill", Snooze(90 * 24 * 60));

        result.Value.Entries.Should().ContainSingle(e => e.ItemId == "forge:fill" && e.SnoozedUntil == Now.AddDays(90));
        var plan = await engine.GetPlan(Player, default);
        provider.Runs.Should().Be(2);
        plan.Suppressed.Should().ContainSingle(s => s.ItemId == "forge:fill");
    }

    [TestCase("N")]
    [TestCase("D")]
    public async Task UuidPlanAndPreferences_UseTheNameKeyedStateAndCache(string format)
    {
        var playerId = Uuid.ToString(format);
        var plan = await controller.GetPlan(playerId, default);
        plan.Value.Checklist.Should().ContainSingle(x => x.Id == "forge:fill");
        engine.IsCached(Player).Should().BeTrue();
        engine.IsCached(playerId).Should().BeFalse();
        await engine.GetPlan(Player, default);
        await StampStored();

        var set = await controller.SetItemPreference(playerId, "forge", "forge:fill", Snooze(60));
        set.Value.Entries.Should().ContainSingle(e => e.ItemId == "forge:fill" && e.SnoozedUntil == Now.AddHours(1));
        engine.CachedPlan(Player).Should().BeNull();
        (await controller.GetStoredFocus(Player)).Result.Should().BeOfType<NoContentResult>();
        (await controller.GetPreferences(playerId)).Value.Entries.Should().BeEquivalentTo(set.Value.Entries);

        (await controller.ClearItemPreference(playerId, "forge", "forge:fill")).Value.Entries.Should().BeEmpty();
        await controller.SetKindPreference(playerId, "forge", Snooze(60));
        (await controller.ClearKindPreference(playerId, "forge")).Value.Entries.Should().BeEmpty();
        await controller.SetKindPreference(playerId, "forge", Snooze(60));
        (await controller.ClearPreferences(playerId)).Value.Entries.Should().BeEmpty();
        persistence.Verify(p => p.GetStateObject(Player), Times.Exactly(8));
        persistence.VerifyNoOtherCalls();
    }

    [Test]
    public async Task UuidLookup_WhenNameStateBelongsToAnotherPlayer_RejectsReadsAndWrites()
    {
        var playerId = Uuid.ToString("N");
        (await controller.GetPlan(playerId, default)).Value.Should().NotBeNull();
        var otherUuid = Guid.NewGuid();
        persistence.Setup(p => p.GetStateObject(Player)).ReturnsAsync(State(otherUuid));
        await prefs.Set(otherUuid, "forge", "", true, null);
        var readsBefore = prefs.Reads;

        (await controller.GetPlan(playerId, default)).Result.Should().BeOfType<NotFoundObjectResult>();
        (await controller.GetPreferences(playerId)).Result.Should().BeOfType<NotFoundObjectResult>();
        (await controller.SetKindPreference(playerId, "forge", Snooze(60))).Result.Should().BeOfType<NotFoundObjectResult>();
        (await controller.ClearPreferences(playerId)).Result.Should().BeOfType<NotFoundObjectResult>();

        contexts.Creates.Should().Be(1);
        prefs.Reads.Should().Be(readsBefore);
        (await prefs.Get(otherUuid)).Entries.Should().ContainSingle(e => e.Disabled);
        (await prefs.Get(Uuid)).Entries.Should().BeEmpty();
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("11111111222233334444555555555555")]
    public async Task UuidLookup_WithoutAResolvedName_RejectsBeforeReadingState(string name)
    {
        names.Setup(n => n.PlayerNameNameUuidGetAsync(Uuid.ToString("N"), 0, default)).ReturnsAsync(name);

        (await controller.GetPreferences(Uuid.ToString("N"))).Result.Should().BeOfType<NotFoundObjectResult>();
        persistence.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ClearKind_RemovesTheKindAndItsItems()
    {
        await controller.SetKindPreference(Player, "forge", new RecommendationPreferenceUpdate { Disabled = true });
        await controller.SetItemPreference(Player, "forge", "forge:fill", Snooze(60));

        var result = await controller.ClearKindPreference(Player, "forge");

        result.Value.Entries.Should().BeEmpty();
    }

    [Test]
    public async Task PinAndUnpin_RoundTrip()
    {
        var pinned = await controller.PinFocus(Player, new FocusPin { Kind = "forge", ItemId = "forge:fill" }, default);
        pinned.Value.Pinned.Should().BeTrue();
        pinned.Value.Focus.Id.Should().Be("forge:fill");

        var unpinned = await controller.UnpinFocus(Player, default);
        unpinned.Value.Pinned.Should().BeFalse();
        unpinned.Value.Revision.Should().BeGreaterThan(pinned.Value.Revision);
    }

    private Task StampStored(bool isRead = true, FocusSnapshot stored = null)
        => sessions.Stamp(Uuid, new FocusStampRequest("h", 100, System.Text.Json.JsonSerializer.Serialize(stored ?? new FocusSnapshot { Focus = Item("forge", "fill") }),
            clock.Now, isRead, Player));

    [Test]
    public async Task StoredFocus_WithAnActiveSession_ReturnsItWithoutEvaluatingOrReadingState()
    {
        var item = Item("forge", "fill");
        item.Steps = [new GuideStep { Text = "Buy", Purchase = new StepPurchase { Tag = "MOONDEW", Name = "Moondew", Amount = 12, Market = PurchaseMarkets.Bazaar } }];
        await StampStored(stored: new FocusSnapshot { Focus = item });

        var result = await controller.GetStoredFocus(Player.ToUpperInvariant());

        result.Value.Focus.Steps.Single().Purchase.Should().BeEquivalentTo(item.Steps[0].Purchase);
        result.Value.Revision.Should().Be(1);
        contexts.Creates.Should().Be(0);
        provider.Runs.Should().Be(0);
        persistence.Verify(p => p.GetStateObject(It.IsAny<string>()), Times.Never);
        names.VerifyNoOtherCalls();
        (await sessions.LastRead(Uuid)).Should().Be(clock.Now, "a stored read does not count as a read by the mod");
    }

    [Test]
    public async Task StoredFocus_ForAPlayerWithoutASession_Is204_WithoutReadingState()
    {
        (await controller.GetStoredFocus(Player)).Result.Should().BeOfType<NoContentResult>();
        (await controller.GetStoredFocus("Nobody")).Result.Should().BeOfType<NoContentResult>();

        contexts.Creates.Should().Be(0);
        persistence.Verify(p => p.GetStateObject(It.IsAny<string>()), Times.Never);
        (await sessions.GetSnapshot(Uuid)).Should().BeNull();
    }

    [Test]
    public async Task StoredFocus_WhenTheModLastReadLongAgo_Is204()
    {
        await StampStored();
        clock.Advance(FocusSessionRules.ActiveWindow + TimeSpan.FromMinutes(1));

        (await controller.GetStoredFocus(Player)).Result.Should().BeOfType<NoContentResult>();
    }

    [Test]
    public async Task StoredFocus_WithoutAnyRead_Is204()
    {
        await StampStored(isRead: false);

        (await controller.GetStoredFocus(Player)).Result.Should().BeOfType<NoContentResult>();
    }

    [Test]
    public async Task StoredFocus_AfterAPreferenceChange_Is204_UntilTheNextStamp()
    {
        await StampStored();
        await controller.SetKindPreference(Player, "forge", Snooze(60));

        (await controller.GetStoredFocus(Player)).Result.Should().BeOfType<NoContentResult>("the snapshot was built with the old preferences");
    }

    [Test]
    public async Task StoredFocus_WhenRedisFails_Is204()
    {
        var failing = new Mock<IFocusSessionStore>();
        failing.Setup(s => s.FindPlayer(It.IsAny<string>())).ThrowsAsync(new InvalidOperationException("redis down"));
        var focus = new RecommendationFocusService(engine, contexts, failing.Object, null, clock);
        var broken = new RecommendationController(engine, focus, prefs, persistence.Object, clock, new StubDerpy(), names.Object);

        (await broken.GetStoredFocus(Player)).Result.Should().BeOfType<NoContentResult>();
    }

    [Test]
    public async Task StoredFocus_WhenTheSnapshotReadFails_Is204()
    {
        var failing = new Mock<IFocusSessionStore>();
        failing.Setup(s => s.FindPlayer(It.IsAny<string>())).ReturnsAsync(Uuid);
        failing.Setup(s => s.GetStored(It.IsAny<Guid>())).ThrowsAsync(new InvalidOperationException("redis down"));
        var focus = new RecommendationFocusService(engine, contexts, failing.Object, null, clock);
        var broken = new RecommendationController(engine, focus, prefs, persistence.Object, clock, new StubDerpy(), names.Object);

        (await broken.GetStoredFocus(Player)).Result.Should().BeOfType<NoContentResult>();
    }

    [Test]
    public async Task StoredFocus_WhenTheSnapshotReadHangs_Is204_WithinTheTimeout()
    {
        var sessions = new Mock<IFocusSessionStore>();
        sessions.Setup(s => s.FindPlayer(It.IsAny<string>())).ReturnsAsync(Uuid);
        sessions.Setup(s => s.GetStored(It.IsAny<Guid>())).Returns(new TaskCompletionSource<StoredFocus>().Task);
        var focus = new RecommendationFocusService(engine, contexts, sessions.Object, null, clock) { StoredReadTimeout = TimeSpan.FromMilliseconds(100) };
        var slow = new RecommendationController(engine, focus, prefs, persistence.Object, clock, new StubDerpy(), names.Object);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await slow.GetStoredFocus(Player);

        result.Result.Should().BeOfType<NoContentResult>();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Test]
    public async Task FocusAndPlan_ReadTheStateOnce()
    {
        await controller.GetFocus(Player, default);
        await controller.GetPlan(Player, default);
        await controller.PinFocus(Player, new FocusPin { Kind = "forge" }, default);

        persistence.Verify(p => p.GetStateObject(Player), Times.Exactly(3));
        contexts.StateReads.Should().Be(0, "the controller passes the state it read on");
    }

    [Test]
    public async Task Reads_ForAnUnknownPlayer_Are404()
    {
        (await controller.GetPlan("Nobody", default)).Result.Should().BeOfType<NotFoundObjectResult>();
        (await controller.GetFocus("Nobody", default)).Result.Should().BeOfType<NotFoundObjectResult>();
        (await controller.GetPreferences("Nobody")).Result.Should().BeOfType<NotFoundObjectResult>();
        provider.Runs.Should().Be(0);
    }

    [Test]
    public async Task StateReadTimeout_Is504_Not500()
    {
        persistence.Setup(p => p.GetStateObject("Slow")).Returns(new TaskCompletionSource<StateObject>().Task);

        var result = await controller.GetFocus("Slow", default);

        result.Result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(504);
    }

    [Test]
    public async Task ItemPreferences_AreCappedPerPlayer_ButExistingOnesCanStillChange()
    {
        for (var i = 0; i < RecommendationController.MaxPreferenceRows; i++)
            await prefs.Set(Uuid, "forge", $"forge:{i}", true, null);

        (await controller.SetItemPreference(Player, "forge", "forge:new", Snooze(60))).Result.Should().BeOfType<BadRequestObjectResult>();
        (await controller.SetItemPreference(Player, "forge", "forge:7", Snooze(60))).Value.Should().NotBeNull();
        (await controller.SetKindPreference(Player, "forge", Snooze(60))).Value.Should().NotBeNull("kind rows are bounded by the kinds");
    }

    [Test]
    public void Kinds_Json_DoesNotExposeTheComputedExpectedMinutes()
    {
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(controller.GetKinds());
        var systemJson = System.Text.Json.JsonSerializer.Serialize(controller.GetKinds());

        json.Should().Contain("DefaultActiveMinutesMin").And.NotContainEquivalentOf("DefaultActiveMinutesExpected");
        systemJson.Should().NotContainEquivalentOf("DefaultActiveMinutesExpected");
    }

    [Test]
    public void Kinds_ListsEveryProviderKind()
    {
        controller.GetKinds().Select(k => k.Kind).Should().Equal("forge");
    }

    [Test]
    public void EveryResponse_IsNoStore()
    {
        var attribute = typeof(RecommendationController).GetCustomAttribute<ResponseCacheAttribute>();
        attribute.Should().NotBeNull();
        attribute.NoStore.Should().BeTrue();
        attribute.Location.Should().Be(ResponseCacheLocation.None);
        var actions = typeof(RecommendationController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        actions.Should().NotBeEmpty();
        actions.Should().OnlyContain(a => a.GetCustomAttribute<ResponseCacheAttribute>() == null,
            "an action level ResponseCache would override the controller's NoStore");
    }

    [Test]
    public void EveryAction_DeclaresItsSuccessResponseType_SoTheGeneratedClientIsNotVoid()
    {
        var actions = typeof(RecommendationController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Any()).ToList();
        actions.Should().HaveCountGreaterThan(8);

        foreach (var action in actions)
        {
            var body = UnwrapBody(action.ReturnType);
            var declared = action.GetCustomAttributes<ProducesResponseTypeAttribute>().Where(a => a.StatusCode == 200).ToList();
            declared.Should().ContainSingle($"{action.Name} must declare its 200 response (explicit 4xx attributes hide the implicit one)")
                .Which.Type.Should().Be(body, action.Name);
        }
    }

    /// <summary>T of Task&lt;ActionResult&lt;T&gt;&gt; or of a plain T return.</summary>
    private static Type UnwrapBody(Type returnType)
    {
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            returnType = returnType.GetGenericArguments()[0];
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ActionResult<>))
            return returnType.GetGenericArguments()[0];
        return returnType;
    }

    [Test]
    public async Task Snooze_ForgetsTheStoredFocus_SoTheNextGetUsesTheNewPreferences()
    {
        // a pushed snapshot of a newer state than the mirror wins over a GET; after a snooze it would show the hidden item
        var pushed = new FocusSnapshot { Focus = Item("forge", "fill") };
        await sessions.Stamp(Uuid, new FocusStampRequest("pushed", 100, System.Text.Json.JsonSerializer.Serialize(pushed), Now, false));
        (await controller.GetFocus(Player, default)).Value.Focus.Id.Should().Be("forge:fill");

        await controller.SetKindPreference(Player, "forge", Snooze(60));
        var after = (await controller.GetFocus(Player, default)).Value;

        after.Focus.Should().BeNull();
        (await sessions.GetSnapshot(Uuid)).Should().NotContain("forge:fill");
    }

    [Test]
    public async Task BlockedTaskList_PlanAndFocusGets_AnswerInUnderOneSecond()
    {
        // user decision 2026-12-06: requests answer in under 1 s with actionable first steps, the task list refines later
        var tasks = new StubProvider(Kind("task", needsTaskList: true)) { Body = (_, _) => new TaskCompletionSource<IReadOnlyList<Recommendation>>().Task };
        (engine, contexts, prefs, var time) = Engine(provider, tasks);
        engine.ProviderTimeout = TimeSpan.FromSeconds(30);
        var focus = new RecommendationFocusService(engine, contexts, new InMemoryFocusSessionStore());
        controller = new RecommendationController(engine, focus, prefs, persistence.Object, time, new StubDerpy(), names.Object);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var plan = (await controller.GetPlan(Player, default)).Value;
        var snapshot = (await controller.GetFocus(Player, default)).Value;

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
        plan.Checklist.Select(i => i.Id).Should().Equal("forge:fill");
        plan.ProviderStatus.Single(s => s.Kinds.Contains("task")).State.Should().Be(ProviderStates.Pending);
        snapshot.Focus.Id.Should().Be("forge:fill");
        tasks.Runs.Should().Be(1, "the full build runs once, in the background");
    }
}
