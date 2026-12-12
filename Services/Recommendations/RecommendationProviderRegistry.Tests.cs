using System;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Pins the provider list Startup registers and the kinds they own (like TaskCatalog.Registration.Tests.cs), so a
/// provider or kind cannot be dropped or renamed unnoticed: kinds are stored in players' preferences.
/// </summary>
public class RecommendationProviderRegistryTests
{
    private static readonly string[] ExpectedProviders = ["PassiveSlotProvider", "ActiveTaskProvider", "MinionProvider", "MinionCollectProvider", "MinionPlaceProvider", "MinionSetupProvider", "BazaarSlotProvider", "AuctionSlotsProvider", "PetCompanionProvider", "BankProvider", "GardenVisitorsProvider", "GreenhouseProvider", "StatUpgradeProvider", "ModifierUpgradeProvider", "UnlockInvestmentProvider"];
    private static readonly string[] ExpectedKinds = ["kat", "forge", "composter", "risky_picks", "active_task", "minion_scan", "minion_collect", "minion_place", "minion_setup", "bazaar_slots", "auction_slots", "pet_companion", "bank", "garden_visitors", "greenhouse", "upgrade_stat", "upgrade_modifier", "task_unlock"];

    private static IRecommendationProvider Create(Type type)
    {
        var parameters = type.GetConstructors().Single().GetParameters();
        return (IRecommendationProvider)Activator.CreateInstance(type, parameters.Select(_ => (object)null).ToArray());
    }

    [Test]
    public void ProviderTypes_AreThePinnedSet()
    {
        RecommendationProviderRegistry.ProviderTypes.Select(t => t.Name).Should().Equal(ExpectedProviders);
    }

    [Test]
    public void Kinds_AreThePinnedSet_AndUnique()
    {
        var kinds = RecommendationProviderRegistry.ProviderTypes.SelectMany(t => Create(t).Kinds).Select(k => k.Kind).ToList();

        kinds.Should().Equal(ExpectedKinds);
        kinds.Should().OnlyHaveUniqueItems();
    }

    [Test]
    public void OnlyTaskBasedKinds_NeedTheTaskList()
    {
        var kinds = RecommendationProviderRegistry.ProviderTypes.SelectMany(t => Create(t).Kinds);

        kinds.Where(k => k.NeedsTaskList).Select(k => k.Kind).Should().Equal(ActiveTaskProvider.Kind, PetCompanionProvider.Kind, StatUpgradeProvider.Kind, ModifierUpgradeProvider.Kind, UnlockInvestmentProvider.Kind);
    }

    [Test]
    public void Registration_ResolvesEveryProviderOnce_AsSingletons()
    {
        var services = new ServiceCollection();
        services.AddRecommendations();
        services.AddSingleton(Moq.Mock.Of<Services.IPlacedMinionCache>());
        services.AddSingleton(Moq.Mock.Of<Services.IMinionSetupCache>());
        services.AddSingleton(Moq.Mock.Of<Services.IMinionPlacementRanking>());
        services.AddSingleton(Moq.Mock.Of<Services.IDerpySchedule>());
        services.AddSingleton(Moq.Mock.Of<Services.IMinionExperience>());
        services.AddSingleton(Moq.Mock.Of<Services.IPetLevelingSource>());
        using var provider = services.BuildServiceProvider();

        var resolved = provider.GetServices<IRecommendationProvider>().ToList();

        resolved.Select(p => p.GetType()).Should().Equal(RecommendationProviderRegistry.ProviderTypes);
        resolved[0].Should().BeSameAs(provider.GetRequiredService(RecommendationProviderRegistry.ProviderTypes[0]));
        resolved[0].Should().BeSameAs(provider.GetServices<IRecommendationProvider>().First());
    }

    [Test]
    public void PassiveSlotKinds_AreNotTaskListKinds()
    {
        new PassiveSlotProvider().Kinds.Should().OnlyContain(k => !k.NeedsTaskList);
        new PassiveSlotProvider().Kinds.Where(k => !k.DefaultEnabled).Select(k => k.Kind).Should().Equal("risky_picks");
    }
}
