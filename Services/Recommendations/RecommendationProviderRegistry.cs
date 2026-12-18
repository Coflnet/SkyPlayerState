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
        typeof(MinionProvider),
        typeof(MinionCollectProvider),
        typeof(MinionPlaceProvider),
        typeof(MinionSetupProvider),
        typeof(BazaarSlotProvider),
        typeof(AuctionSlotsProvider),
        typeof(PetCompanionProvider),
        typeof(BankProvider),
        typeof(GardenVisitorsProvider),
        typeof(GreenhouseProvider),
        typeof(StatUpgradeProvider),
        typeof(ModifierUpgradeProvider),
        typeof(UnlockInvestmentProvider),
    ];

    /// <summary>Registers the providers as singletons, the engine, the focus service and their stores.</summary>
    public static IServiceCollection AddRecommendations(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICoopMembers>(p => new CoopMemberService(p.GetService<Coflnet.Sky.Proxy.Client.Api.IProxyApi>(),
            p.GetRequiredService<TimeProvider>(), p.GetService<ILogger<CoopMemberService>>()));
        services.TryAddSingleton<IMeasuredGearEffects>(p => new GearModelMeasuredEffects(p.GetService<Services.Gear.GearModelService>()));
        services.TryAddSingleton<GearSetupInvestmentSource>();
        services.TryAddSingleton<ModifierInvestmentSource>();
        services.TryAddSingleton(p => new UnlockInvestmentSource(p.GetService<IConfiguration>()));
        foreach (var type in ProviderTypes)
        {
            services.AddSingleton(type);
            services.AddSingleton(typeof(IRecommendationProvider), p => p.GetRequiredService(type));
        }
        services.AddSingleton<CassandraRecommendationPreferenceStore>();
        services.AddSingleton<IWarmable>(p => p.GetRequiredService<CassandraRecommendationPreferenceStore>());
        services.AddHostedService<PreferenceStoreWarmup>();
        services.AddSingleton<IPreferenceVersions, RedisPreferenceVersions>();
        services.AddSingleton<IRecommendationPreferenceStore>(p => new CachedRecommendationPreferenceStore(
            p.GetRequiredService<CassandraRecommendationPreferenceStore>(), p.GetRequiredService<IPreferenceVersions>(),
            p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ILogger<CachedRecommendationPreferenceStore>>()));
        services.AddSingleton<RecommendationPreferenceReader>();
        services.AddSingleton<IFocusSessionStore, RedisFocusSessionStore>();
        services.AddSingleton<IRecommendationContextFactory, RecommendationContextFactory>();
        services.AddSingleton<RecommendationEngine>();
        services.AddSingleton<RecommendationFocusService>();
        // WP3 push: off (logged once) unless EVENTS_REDIS_HOST is set
        services.AddSingleton<Push.IModUserPublisher>(p => Push.RedisFocusPublisher.FromConfiguration(p.GetRequiredService<IConfiguration>(),
            p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ILogger<Push.RedisFocusPublisher>>()));
        services.AddSingleton<Push.FocusPushService>();
        return services;
    }
}
