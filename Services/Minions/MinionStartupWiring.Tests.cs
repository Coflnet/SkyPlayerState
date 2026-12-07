#nullable disable
using System.Collections.Generic;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Recommendations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>The minion advisor singletons resolve from the real <see cref="Startup"/> service collection (a missing registration only shows at runtime otherwise).</summary>
public class MinionStartupWiringTests
{
    [Test]
    public void MinionServices_ResolveFromTheStartupServiceCollection()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["API_BASE_URL"] = "http://127.0.0.1:1", ["MAYOR_BASE_URL"] = "http://127.0.0.1:1", ["OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"] = "http://127.0.0.1:4318"
        }).Build();
        var collection = new ServiceCollection().AddSingleton<IConfiguration>(config);
        new Startup(config).ConfigureServices(collection);
        collection.Replace(ServiceDescriptor.Singleton<IPlacedMinionStore>(new InMemoryPlacedMinionStore()));
        using var services = collection.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = false });

        services.GetRequiredService<IDerpySchedule>().Should().NotBeNull();
        services.GetRequiredService<IPlacedMinionCache>().Should().NotBeNull();
        services.GetRequiredService<IPetLevelingSource>().Should().NotBeNull();
        services.GetRequiredService<IMinionExperience>().Should().NotBeNull();
        services.GetRequiredService<Coflnet.Sky.Api.Client.Api.IFlipApi>().Should().NotBeNull();
        services.GetRequiredService<MinionCollectProvider>().Should().NotBeNull();
        services.GetRequiredService<MinionPlaceProvider>().Should().NotBeNull();
        services.GetRequiredService<MinionSetupProvider>().Should().NotBeNull();
        services.GetRequiredService<IMinionSetupCache>().Should().NotBeNull();
        services.GetRequiredService<IMinionSetupEvaluator>().Should().BeOfType<ApiMinionSetupEvaluator>();
    }
}
