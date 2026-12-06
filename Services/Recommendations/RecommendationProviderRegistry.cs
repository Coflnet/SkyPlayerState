using System;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The one list of recommendation providers. Startup registers exactly these and
/// <c>RecommendationProviderRegistry.Tests.cs</c> pins them, so a provider cannot be added or dropped unnoticed.
/// </summary>
public static class RecommendationProviderRegistry
{
    public static readonly IReadOnlyList<Type> ProviderTypes =
    [
        typeof(PassiveSlotProvider),
        typeof(ActiveTaskProvider),
    ];

    /// <summary>Registers the providers as singletons, the engine, the focus service and their stores.</summary>
    public static IServiceCollection AddRecommendations(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        foreach (var type in ProviderTypes)
        {
            services.AddSingleton(type);
            services.AddSingleton(typeof(IRecommendationProvider), p => p.GetRequiredService(type));
        }
        services.AddSingleton<IRecommendationPreferenceStore, CassandraRecommendationPreferenceStore>();
        services.AddSingleton<RecommendationPreferenceReader>();
        services.AddSingleton<IFocusSessionStore, RedisFocusSessionStore>();
        services.AddSingleton<IRecommendationContextFactory, RecommendationContextFactory>();
        services.AddSingleton<RecommendationEngine>();
        services.AddSingleton<RecommendationFocusService>();
        // WP3 push: off (logged once) unless EVENTS_REDIS_HOST is set
        services.AddSingleton<Push.IFocusPublisher>(p => Push.RedisFocusPublisher.FromConfiguration(p.GetRequiredService<IConfiguration>(),
            p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ILogger<Push.RedisFocusPublisher>>()));
        services.AddSingleton<Push.FocusPushService>();
        return services;
    }
}
