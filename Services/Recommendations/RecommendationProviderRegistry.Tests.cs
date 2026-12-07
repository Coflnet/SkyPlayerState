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
    private static readonly string[] ExpectedProviders = ["PassiveSlotProvider", "ActiveTaskProvider", "MinionProvider"];
    private static readonly string[] ExpectedKinds = ["kat", "forge", "composter", "risky_picks", "active_task", "minion_scan"];

    private static IRecommendationProvider Create(Type type) => (IRecommendationProvider)Activator.CreateInstance(type);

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
    public void OnlyActiveTask_NeedsTheTaskList()
    {
        var kinds = RecommendationProviderRegistry.ProviderTypes.SelectMany(t => Create(t).Kinds);

        kinds.Where(k => k.NeedsTaskList).Select(k => k.Kind).Should().Equal(ActiveTaskProvider.Kind);
    }

    [Test]
    public void Registration_ResolvesEveryProviderOnce_AsSingletons()
    {
        var services = new ServiceCollection();
        services.AddRecommendations();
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
