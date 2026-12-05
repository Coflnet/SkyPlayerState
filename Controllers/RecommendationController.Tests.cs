using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AwesomeAssertions;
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
    private RecommendationController controller;

    [SetUp]
    public void SetUp()
    {
        provider = new StubProvider(Kind("forge")).Returning(Item("forge", "fill"));
        (engine, contexts, prefs, var time) = Engine(provider);
        persistence = new Mock<IPersistenceService>();
        persistence.Setup(p => p.GetStateObject(Player)).ReturnsAsync(State());
        // the real store answers an unknown name with an empty state, not null
        persistence.Setup(p => p.GetStateObject("Nobody")).ReturnsAsync(new StateObject { PlayerId = "Nobody" });
        var focus = new RecommendationFocusService(engine, contexts, new InMemoryFocusSessionStore());
        controller = new RecommendationController(engine, focus, prefs, persistence.Object, time);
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
        await controller.GetPlan(Player, default);

        var result = await controller.SetItemPreference(Player, "forge", "forge:fill", Snooze(90 * 24 * 60));

        result.Value.Entries.Should().ContainSingle(e => e.ItemId == "forge:fill" && e.SnoozedUntil == Now.AddDays(90));
        var plan = (await controller.GetPlan(Player, default)).Value;
        provider.Runs.Should().Be(2);
        plan.Suppressed.Should().ContainSingle(s => s.ItemId == "forge:fill");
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
}
