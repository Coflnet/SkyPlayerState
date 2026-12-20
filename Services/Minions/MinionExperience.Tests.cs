using System;
using System.Collections.Generic;
using System.Threading;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class MinionExperienceTests
{
    private static Item ItemFrom(string json)
        => JsonSerializer.Deserialize<Item>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    private static MinionExperience Loaded(params string[] itemJson)
    {
        var items = new Dictionary<string, Item>();
        foreach (var item in itemJson.Select(ItemFrom))
            items[item.Id] = item;
        var store = new Mock<IHypixelItemStore>();
        store.Setup(s => s.GetItemsAsync()).ReturnsAsync(items);
        return new MinionExperience(() => store.Object, NullLogger<MinionExperience>.Instance);
    }

    [Test]
    public async Task CatalogRecognizesNewGeneratorsBeforeTheirRatesAreKnown()
    {
        var experience = Loaded("""{"id":"SVEN_GENERATOR_1"}""");
        await experience.Load(TimeSpan.FromSeconds(5), default);
        experience.IsGenerator("SVEN_GENERATOR_1").Should().BeTrue();
        experience.IsGenerator("IMAGINARY_GENERATOR_1").Should().BeFalse();
    }

    [Test]
    public async Task CatalogOnlyTierDoesNotHideTheLastPlayableSetup()
    {
        var experience = Loaded("""{"id":"SALMON_GENERATOR_12"}""");
        await experience.Load(TimeSpan.FromSeconds(5), default);
        var chest = new Models.ChestView { Items = PlacedMinionParserTests.Sample(0) };
        chest.Items[4].Tag = "SALMON_GENERATOR_11";
        chest.Items[5] = new Models.Item();
        MinionUpgradeSamples.Key(chest, "* Minion #", experience).Should().Be("Minion Setup SALMON");
    }

    [Test]
    public void BeforeTheLoad_NothingIsKnown()
    {
        var experience = Loaded("""{"id":"ENCHANTED_ICE","experience":{"mining":{"MINION_STORAGE":80}}}""");

        experience.IsLoaded.Should().BeFalse();
        experience.Of("ENCHANTED_ICE").Should().BeNull();
    }

    [Test]
    public async Task Load_ReadsTheMinionStorageExperience_OfRealItemData()
    {
        // real Hypixel item data (2026-12-07)
        var experience = Loaded(
            """{"id":"ENCHANTED_ICE","experience":{"mining":{"MINION_STORAGE":80}}}""",
            """{"id":"ICE","experience":{"mining":{"BREAK_BLOCK":0.5,"MINION_STORAGE":0.5}}}""",
            """{"id":"REDSTONE","experience":{"alchemy":{"INGREDIENT_BREW":5},"mining":{"MINION_STORAGE":0.2}}}""",
            """{"id":"STONE"}""");

        (await experience.Load(TimeSpan.FromSeconds(5), default)).Should().BeTrue();

        experience.IsLoaded.Should().BeTrue();
        experience.Of("ENCHANTED_ICE").Should().Be(new ItemExperience("mining", 80));
        experience.Of("REDSTONE")!.Xp.Should().Be(0.2, "the brewing experience is not minion experience");
        experience.Of("STONE").Should().BeNull();
    }

    [Test]
    public async Task Load_WhenTheItemDataFails_StaysUnloaded()
    {
        var store = new Mock<IHypixelItemStore>();
        store.Setup(s => s.GetItemsAsync()).ThrowsAsync(new System.Exception("hypixel down"));
        var experience = new MinionExperience(() => store.Object, NullLogger<MinionExperience>.Instance);

        (await experience.Load(TimeSpan.FromSeconds(5), default)).Should().BeFalse();
        experience.IsLoaded.Should().BeFalse();
    }

    private static (MinionExperience Experience, Mock<IHypixelItemStore> Store) Hanging()
    {
        var store = new Mock<IHypixelItemStore>();
        store.Setup(s => s.GetItemsAsync()).Returns(new TaskCompletionSource<Dictionary<string, Item>>().Task);
        return (new MinionExperience(() => store.Object, NullLogger<MinionExperience>.Instance), store);
    }

    [Test]
    public async Task HangingSource_DoesNotDelayStop_AndIsAskedOnlyOnce()
    {
        var (experience, store) = Hanging();
        MinionExperienceWarmup.AttemptWait = TimeSpan.FromMilliseconds(50);
        MinionExperienceWarmup.RetryDelay = TimeSpan.FromMilliseconds(20);
        var warmup = new MinionExperienceWarmup(experience, NullLogger<MinionExperienceWarmup>.Instance);
        await warmup.StartAsync(CancellationToken.None);
        await Task.Delay(300);

        var stopping = warmup.StopAsync(CancellationToken.None);

        (await Task.WhenAny(stopping, Task.Delay(2000))).Should().BeSameAs(stopping);
        store.Verify(s => s.GetItemsAsync(), Times.Once);
        MinionExperienceWarmup.AttemptWait = TimeSpan.FromMinutes(2);
        MinionExperienceWarmup.RetryDelay = TimeSpan.FromMinutes(5);
    }

    [Test]
    public async Task Load_OfAHangingSource_ReturnsFalseAtTheWaitLimit_AndHonoursCancellation()
    {
        var (experience, _) = Hanging();
        using var cts = new CancellationTokenSource(50);

        (await experience.Load(TimeSpan.FromMilliseconds(30), default)).Should().BeFalse();
        (await experience.Load(TimeSpan.FromMinutes(5), cts.Token)).Should().BeFalse();
    }

    [Test]
    public async Task FailedLoad_IsRetriedWithANewCall()
    {
        var store = new Mock<IHypixelItemStore>();
        store.SetupSequence(s => s.GetItemsAsync()).ThrowsAsync(new Exception("down")).ReturnsAsync(new Dictionary<string, Item>());
        var experience = new MinionExperience(() => store.Object, NullLogger<MinionExperience>.Instance);

        (await experience.Load(TimeSpan.FromSeconds(5), default)).Should().BeFalse();
        (await experience.Load(TimeSpan.FromSeconds(5), default)).Should().BeTrue();
    }
}
