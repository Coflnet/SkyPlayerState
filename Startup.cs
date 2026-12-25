using System;
using System.IO;
using System.Reflection;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi;
using Prometheus;
using Coflnet.Sky.EventBroker.Client.Api;
using Coflnet.Sky.PlayerName.Client.Api;
using Coflnet.Sky.Proxy.Client.Api;
using Coflnet.Sky.Items.Client.Api;
using Coflnet.Sky.Core;
using Cassandra;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;
using System.Linq;
using System.Collections.Generic;
using Coflnet.Sky.Bazaar.Client.Api;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.Sniper.Client.Api;
using Coflnet.Sky.PlayerState.Bazaar;
using StackExchange.Redis;
using Coflnet.Core.Security;
using Coflnet.Sky.PlayerState.Infrastructure;

namespace Coflnet.Sky.PlayerState;

public class Startup
{
    public Startup(IConfiguration configuration)
    {
        Configuration = configuration;
    }

    public IConfiguration Configuration { get; }

    // This method gets called by the runtime. Use this method to add services to the container.
    public void ConfigureServices(IServiceCollection services)
    {
        // give the background service room to flush all in-memory states to cassandra on a
        // planned restart before the host force-stops it. Kept below the k8s
        // terminationGracePeriodSeconds (30s) so the process can exit cleanly before SIGKILL.
        services.Configure<HostOptions>(o =>
        {
            o.ShutdownTimeout = TimeSpan.FromSeconds(25);
            // A partition watchdog failure must stop the process so the StatefulSet restarts it.
            o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.StopHost;
        });
        services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.IncludeFields = true);
        services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new OpenApiInfo { Title = "SkyPlayerState", Version = "v1" });
            // Swashbuckle's JsonSerializerDataContractResolver only reflects public properties
            // (Type.GetProperties), ignoring JsonSerializerOptions.IncludeFields entirely, so models
            // that use public fields (KatStatus, ForgeItems, Composter, ChestView, ...) come out as
            // empty/missing in the schema even though they serialize fine at runtime. Patch it in.
            c.SchemaFilter<IncludeFieldsSchemaFilter>();
            // Set the comments path for the Swagger JSON and UI.
            var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
            var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
            c.IncludeXmlComments(xmlPath);
        });

        // registered as a singleton as well so the deletion path can evict the live in-memory state
        services.AddSingleton<PlayerStateBackgroundService>();
        if (Configuration["MIGRATOR"] == "true")
        {
            services.AddHostedService<MigrationService>();
        }
        else
        {
            services.AddSingleton<BazaarOrderDispatch>();
            services.AddHostedService<BazaarOrderDispatchWorker>();
            services.AddHostedService(p => p.GetRequiredService<PlayerStateBackgroundService>());
        }
        services.AddSingleton<PlayerDataDeletionService>();
        services.AddSingleton<IAchievementService, AchievementService>();
        services.AddJaeger(Configuration, 0.001);
        services.AddResponseCaching();
        services.AddResponseCompression();

        services.Configure<MongoSettings>(Configuration.GetSection("Mongo"));
        services.AddSingleton<IItemsService, ItemsService>();
        services.AddSingleton<ItemIdCache>();
        services.AddSingleton<Services.CoinParser>();
        services.AddSingleton<ITradeService, TradeService>();
        services.AddSingleton<Kafka.KafkaCreator>();
        services.AddSingleton<IPersistenceService, PersistenceService>();
        services.AddSingleton<ITransactionService, TransactionService>();
        services.AddSingleton<IShenStorage, ShenHistoryService>();
        services.AddSingleton<SkillService>();
        services.AddSingleton<SniperService>();
        services.AddSingleton<ISniperApi>(di => new SniperApi(Configuration["SNIPER_BASE_URL"]));
        services.AddSingleton<TrackedProfitService>();
        services.AddSingleton<MethodAggregateService>();
        services.AddSingleton<IBazaarProfitTracker, BazaarProfitTracker>();
        services.AddSingleton<IMayorAuraService, MayorAuraService>();
        services.AddSingleton<IBitService, BitService>();
        services.AddSingleton<IMenuSampleStore, RedisMenuSampleStore>();
        services.AddHttpClient(nameof(KatOffers), client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.MaxResponseContentBufferSize = 4_000_000;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Coflnet-SkyPlayerState/1.0 (+https://github.com/Coflnet/SkyPlayerState)");
        }).ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false });
        services.AddHostedService<KatOffers>();
        services.AddSingleton<IRunLengthStore, RedisRunLengthStore>();
        services.AddSingleton<IRunLengthRecorder, RunLengthRecorder>();
        services.AddSingleton<ReadOnlyCqlRunner>();
        services.AddSingleton<IPlayerElectionService, PlayerElectionService>();
        services.AddSingleton<IMythologicalRitualService, MythologicalRitualService>();
        services.AddSingleton<RecipeService>();
        services.AddSingleton<CraftRecipeCache>();
        services.AddSingleton<RngMeterService>();
        services.AddSingleton<ItemDetails>();
        services.AddSingleton<StorageService>();
        services.AddSingleton<AccessoryBagService>();
        services.AddSingleton<IPlacedMinionStore, CassandraPlacedMinionStore>();
        // minion collect advice (kind minion_collect): row cache, pet leveling flips and the item experience of minion drops
        services.AddSingleton<IPlacedMinionCache>(p => new PlacedMinionCache(p.GetRequiredService<IPlacedMinionStore>(), p.GetRequiredService<TimeProvider>()));
        // minion setup advice (kind minion_setup): SkyApi's batch evaluation through the generated client (API_BASE_URL, like IFlipApi)
        services.AddSingleton<Coflnet.Sky.Api.Client.Api.IMinionApiAsync>(context => new Coflnet.Sky.Api.Client.Api.MinionApi(Configuration["API_BASE_URL"]));
        services.AddSingleton<ITasksApiAsync>(_ => new TasksApi(Configuration["API_BASE_URL"]));
        services.AddSingleton<Recommendations.GearResalePricing>();
        services.AddSingleton<IMinionPlacementRanking, ApiMinionPlacementRanking>();
        services.AddSingleton<IMinionSetupEvaluator, ApiMinionSetupEvaluator>();
        services.AddSingleton<IMinionSetupCache>(p => new MinionSetupCache(p.GetRequiredService<IMinionSetupEvaluator>(), p.GetRequiredService<TimeProvider>()));
        services.AddSingleton<Coflnet.Sky.Api.Client.Api.IFlipApi>(context => new Coflnet.Sky.Api.Client.Api.FlipApi(Configuration["API_BASE_URL"]));
        services.AddSingleton<IPetLevelingSource, PetLevelingSource>();
        services.AddHttpClient<Coflnet.Sky.Core.Services.HypixelItemService>();
        services.AddSingleton(p => new MinionExperience(() => p.GetRequiredService<Coflnet.Sky.Core.Services.HypixelItemService>(),
            p.GetRequiredService<ILogger<MinionExperience>>()));
        services.AddSingleton<IMinionExperience>(p => p.GetRequiredService<MinionExperience>());
        // the item data comes from api.hypixel.net (production egress allows it since fleet b6eee154); HypixelItemService retries
        // without end once started, so the warm-up only runs when MINION_ITEM_EXP=true (without it, pet advice has no exp figures)
        if (Configuration["MINION_ITEM_EXP"] == "true")
            services.AddHostedService<MinionExperienceWarmup>();
        services.AddSingleton<NBT>();
        services.AddSingleton<ICassandraService>(di => di.GetRequiredService<ITransactionService>() as ICassandraService
                    ?? throw new Exception("ITransactionService is not a ICassandraService"));
        services.AddSingleton<ICoinCounterService, CoinCounterService>();
        services.AddSingleton<IMessageApi>(sp => new MessageApi(Configuration["EVENTS_BASE_URL"]));
        services.AddSingleton<IScheduleApi>(sp => new ScheduleApi(Configuration["EVENTS_BASE_URL"]));
        services.AddSingleton<IPlayerNameApi>(sp => new PlayerNameApi(Configuration["PLAYERNAME_BASE_URL"]));
        // checks that logged in senders verified the minecraft account they write to, see StateWriteGuard:VerifiedSenders
        if (!string.IsNullOrEmpty(Configuration["MCCONNECT_BASE_URL"]))
        {
            services.AddSingleton<McConnect.Api.IConnectApi>(sp => new McConnect.Api.ConnectApi(Configuration["MCCONNECT_BASE_URL"]));
            services.AddSingleton<VerifiedSenderCheck>();
        }
        services.AddSingleton<IBaseApi>(sp => new BaseApi(Configuration["PROXY_BASE_URL"]));
        services.AddSingleton<IProxyApi>(sp => new ProxyApi(Configuration["PROXY_BASE_URL"]));
        services.AddHttpClient(nameof(BazaarOrderSync), client =>
            client.BaseAddress = new Uri(Configuration["BAZAAR_BASE_URL"]!.TrimEnd('/') + "/"))
            .AddTypedClient((client, sp) => sp.GetService<BazaarOrderDispatch>() is { } dispatch
                ? new BazaarOrderSync(client, dispatch.Publish) : new BazaarOrderSync(client));
        services.AddSingleton<IOrderBookApi>(sp => new OrderBookApi(Configuration["BAZAAR_BASE_URL"]));
        services.AddSingleton<Sky.Bazaar.Client.Api.IBazaarApi>(sp => new Sky.Bazaar.Client.Api.BazaarApi(Configuration["BAZAAR_BASE_URL"]));
        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(Configuration["REDIS_HOST"]));
        services.AddSingleton<BazaarSignalPublisher>();
        services.AddSingleton<Bazaar.BazaarFlipExportProducer>();
        services.AddSingleton<Bazaar.IBazaarOrderLifecycleProducer, Bazaar.BazaarOrderLifecycleProducer>();
        // cross-player bazaar order/flip history on the existing Scylla session (disabled without BAZAAR_HISTORY:SALT)
        services.AddSingleton(_ => Bazaar.History.BazaarHistoryOptions.From(Configuration));
        services.AddSingleton<Bazaar.History.IBazaarHistoryStore, Bazaar.History.CassandraBazaarHistoryStore>();
        services.AddSingleton<Bazaar.History.IBazaarOrderHistoryWriter>(p =>
        {
            var options = p.GetRequiredService<Bazaar.History.BazaarHistoryOptions>();
            // disabled: no-op writer, so the hooks cost nothing and no Scylla schema work is triggered
            return options.Enabled
                ? new Bazaar.History.BazaarHistoryWriter(p.GetRequiredService<Bazaar.History.IBazaarHistoryStore>(), options, p.GetRequiredService<ILogger<Bazaar.History.BazaarHistoryWriter>>())
                : new Bazaar.History.NoopBazaarOrderHistoryWriter();
        });
        services.AddSingleton<Bazaar.History.BazaarHistoryReader>();
        // measured gear setups: task session gear observations (task_gear_observations, gear_fingerprints)
        services.AddSingleton(_ => Services.Gear.GearObservationOptions.From(Configuration));
        services.AddSingleton<Services.Gear.CassandraGearObservationStore>();
        services.AddSingleton<Services.Gear.IGearObservationStore>(p => p.GetRequiredService<Services.Gear.CassandraGearObservationStore>());
        services.AddSingleton<Services.Gear.IGearObservationReader>(p => p.GetRequiredService<Services.Gear.CassandraGearObservationStore>());
        services.AddSingleton<Services.Gear.GearObservationService>();
        services.AddSingleton<Services.Gear.IGearObservationSink>(p => p.GetRequiredService<Services.Gear.GearObservationService>());

        services.AddSingleton<IItemsApi>(context => new ItemsApi(Configuration["ITEMS_BASE_URL"]));
        services.AddSingleton<IAuctionsApi>(context => new AuctionsApi(Configuration["API_BASE_URL"]));
        services.AddSingleton<IPlayerApi>(context => new PlayerApi(Configuration["API_BASE_URL"]));
        services.AddSingleton<ISearchApi>(context => new SearchApi(Configuration["API_BASE_URL"]));
        services.AddSingleton<IPricesApi>(context => new PricesApi(Configuration["API_BASE_URL"]));

        // task estimation system
        services.AddSingleton<Crafts.Client.Api.IKatApi>(sp => new Crafts.Client.Api.KatApi(Configuration["CRAFTS_BASE_URL"]));
        services.AddSingleton<Crafts.Client.Api.ICraftsApi>(sp => new Crafts.Client.Api.CraftsApi(Configuration["CRAFTS_BASE_URL"]));
        services.AddSingleton<Tasks.ItemUpgradeService>();
        services.AddSingleton<Crafts.Client.Api.IForgeApi>(sp => new Crafts.Client.Api.ForgeApi(Configuration["CRAFTS_BASE_URL"]));
        services.AddSingleton<Mayor.Client.Api.IMayorApi>(sp => new Mayor.Client.Api.MayorApi(Configuration["MAYOR_BASE_URL"]));
        services.AddSingleton<Mayor.Client.Api.IElectionPeriodsApi>(sp => new Mayor.Client.Api.ElectionPeriodsApi(Configuration["MAYOR_BASE_URL"]));
        services.AddSingleton<Tasks.ProfileForgeClient>();
        services.AddHttpClient("GardenProfile", client =>
            client.BaseAddress = new Uri(Configuration["PROFILE_BASE_URL"] ?? "http://localhost:5014"))
            .AddTypedClient<Tasks.IGardenProfileApi>(Tasks.ProfileGardenDataSource.CreateClient);
        services.AddSingleton<Tasks.IGardenDataSource, Tasks.ProfileGardenDataSource>();
        services.AddSingleton<Tasks.ProfileSnapshotService>();
        services.AddSingleton<Tasks.ForgeFlipService>();
        services.AddSingleton<Tasks.IForgeFlipService>(p => p.GetRequiredService<Tasks.ForgeFlipService>());
        services.AddSingleton<Tasks.CurrentMayorService>();
        services.AddSingleton<Tasks.SkyblockEventClock>();
        services.AddSingleton<IDerpySchedule, DerpySchedule>();
        services.AddSingleton<Tasks.ComposterService>();
        services.AddSingleton<Tasks.CoinValueRegistry>();
        services.AddSingleton<Tasks.TaskRegistry>();
        services.AddSingleton<Tasks.TaskClassifier>();
        services.AddSingleton<Tasks.TaskSessionService>();
        services.AddSingleton<Tasks.TaskActivityService>();
        services.AddSingleton<Tasks.StatScoreService>();
        services.AddSingleton<Tasks.TaskAggregateService>();
        Tasks.TaskRateOptions.FullValueRates = Configuration.GetValue<bool>("TASKS:FULL_VALUE_RATES");
        services.AddSingleton<Tasks.TaskPeriodFolder>();
        // resolved per call: the gear model depends on the estimator (GearSetupService)
        services.AddSingleton(p => new Tasks.GatheringGearRates(task => p.GetRequiredService<Services.Gear.GearModelService>().GetMeasured(task)));
        services.AddSingleton<Tasks.TaskEstimator>();
        // task prices: 7-day median sell offers (hourly) and the vanilla blacklist's NPC prices (6 hourly), refreshed in the background
        services.AddSingleton<Tasks.BazaarWeeklyMedians>();
        services.AddSingleton<Tasks.NpcSellPrices>();
        services.AddSingleton<Tasks.TaskPriceService>();
        services.AddSingleton<Tasks.TaskBackfillService>();
        services.AddSingleton<Tasks.TaskExecutionService>();
        // recommendation engine, providers (Recommendations/RecommendationProviderRegistry.cs), preferences and focus
        Recommendations.RecommendationProviderRegistry.AddRecommendations(services);
        services.AddSingleton<Tasks.Gear.GearSetupService>();
        // measured gear model derived hourly from the observations (GET /Task/gear-model/{task})
        services.AddSingleton<Services.Gear.GearModelStore>();
        services.AddSingleton<Services.Gear.GearModelService>();
        services.AddHostedService<Services.Gear.GearModelRefresher>();
        services.AddHostedService<Tasks.TaskAggregateFlusher>();
        services.AddSingleton<Tasks.PeriodQueue>();
        if (Configuration["MIGRATOR"] != "true")
            services.AddHostedService(p => p.GetRequiredService<Tasks.PeriodQueue>());
        services.AddHostedService<Tasks.CopperValueRefresher>();
        // exports whether SkyBlock is in maintenance, when no updates can arrive (consume-rate alerts gate on it)
        services.AddHttpClient(Services.SkyblockStatusMonitor.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddHostedService<Services.SkyblockStatusMonitor>();
        // export the fold/estimate spans (and the existing consumer spans) to jaeger.
        // AddOpenTelemetry().WithTracing is additive to the config AddJaeger set up.
        services.AddOpenTelemetry().WithTracing(b => b.AddSource(Tasks.TaskTelemetry.SourceName).AddSource(BazaarOrderSync.SourceName).AddSource(Recommendations.RecommendationTelemetry.SourceName));
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions
            .TryAddSingleton(services, Tasks.TaskTelemetry.Source);
        RegisterScyllaSession(services);
    }

    // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
    public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
    {
        app.UseExceptionHandler(errorApp =>
        {
            ErrorHandler.Add(errorApp, "playerstate");
        });
        if (env.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }
        app.UseSwagger();
        app.UseSwaggerUI(c =>
        {
            c.SwaggerEndpoint("/swagger/v1/swagger.json", "SkyPlayerState v1");
            c.RoutePrefix = "api";
        });

        app.UseResponseCaching();
        app.UseResponseCompression();

        app.UseRouting();

        app.UseAuthorization();

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapMetrics();
            endpoints.MapControllers();
            endpoints.MapGet("/health/ready", DatabaseReadiness.HandleAsync);
        });
    }
    internal static SSLOptions? CreatePemScyllaOptions(IConfiguration configuration, IServiceProvider services)
    {
        if (!configuration.GetValue<bool>("SCYLLA:TLS:ENABLED"))
            return null;
        var name = configuration["SCYLLA:TLS:SERVER_NAME"];
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("SCYLLA:TLS:SERVER_NAME is required for strict CQL TLS.");
        return Coflnet.Cassandra.PemTlsExtensions.CreateCassandraSslOptions(
            services.GetRequiredKeyedService<PemTlsOptions>("SCYLLA"), name);
    }

    private void RegisterScyllaSession(IServiceCollection services)
    {
        services.AddKeyedSingleton<PemTlsOptions>("SCYLLA", (p, _) =>
            PemTlsOptions.FromConfiguration(p.GetRequiredService<IConfiguration>().GetSection("SCYLLA:TLS")));
        services.AddSingleton<ISession>(p =>
        {
            var logger = p.GetRequiredService<ILogger<Startup>>();
            logger.LogInformation("Connecting to Scylla...");
            var builder = Cluster.Builder().AddContactPoints(Configuration["SCYLLA:HOSTS"].Split(","))
                .WithLoadBalancingPolicy(new TokenAwarePolicy(new DCAwareRoundRobinPolicy()))
                .WithCredentials(Configuration["SCYLLA:USER"], Configuration["SCYLLA:PASSWORD"])
                .WithDefaultKeyspace(Configuration["SCYLLA:KEYSPACE"]);

            logger.LogDebug("Connecting to servers {hosts}", Configuration["SCYLLA:HOSTS"]);
            logger.LogDebug("Using keyspace {keyspace}", Configuration["SCYLLA:KEYSPACE"]);
            logger.LogDebug("Using replication class {replicationClass}", Configuration["SCYLLA:REPLICATION_CLASS"]);
            logger.LogDebug("Using replication factor {replicationFactor}", Configuration["SCYLLA:REPLICATION_FACTOR"]);
            logger.LogDebug("Using user {user}", Configuration["SCYLLA:USER"]);
            var certificatePaths = Configuration["SCYLLA:X509Certificate_PATHS"];
            logger.LogDebug("Using certificate paths {certificatePaths}", certificatePaths);
            var validationCertificatePath = Configuration["SCYLLA:X509Certificate_VALIDATION_PATH"];
            var pem = CreatePemScyllaOptions(Configuration, p);
            if (pem != null)
                builder.WithSSL(pem);
            else if (!string.IsNullOrEmpty(certificatePaths))
            {
                var password = Configuration["SCYLLA:X509Certificate_PASSWORD"] ?? throw new InvalidOperationException("SCYLLA:X509Certificate_PASSWORD must be set if SCYLLA:X509Certificate_PATHS is set.");
                CustomRootCaCertificateValidator certificateValidator = null;
                if (!string.IsNullOrEmpty(validationCertificatePath))
                    certificateValidator = new CustomRootCaCertificateValidator(new X509Certificate2(validationCertificatePath, password));
                var sslOptions = new SSLOptions(
                    // TLSv1.2 is required as of October 9, 2019.
                    // See: https://www.instaclustr.com/removing-support-for-outdated-encryption-mechanisms/
                    SslProtocols.Tls12,
                    false,
                    // Custom validator avoids need to trust the CA system-wide.
                    (sender, certificate, chain, errors) => certificateValidator?.Validate(certificate, chain, errors) ?? true
                ).SetCertificateCollection(new(certificatePaths.Split(',').Select(p => new X509Certificate2(p, password)).ToArray()));
                builder.WithSSL(sslOptions);
            }
            var cluster = builder.Build();
            var session = cluster.Connect(null);
            var defaultKeyspace = cluster.Configuration.ClientOptions.DefaultKeyspace;
            if (!string.IsNullOrEmpty(defaultKeyspace))
            {
                var keyspaceExists = session.Execute(new SimpleStatement(
                    "SELECT keyspace_name FROM system_schema.keyspaces WHERE keyspace_name = ?",
                    defaultKeyspace)).Any();

                if (!keyspaceExists)
                {
                    try
                    {
                        session.CreateKeyspaceIfNotExists(defaultKeyspace, new Dictionary<string, string>()
                        {
                            {"class", Configuration["CASSANDRA:REPLICATION_CLASS"]},
                            {"replication_factor", Configuration["CASSANDRA:REPLICATION_FACTOR"]}
                        });
                        logger.LogInformation("Created cassandra keyspace");
                    }
                    catch (Exception exception)
                    {
                        logger.LogError(exception, "Startup migration for keyspace {keyspace} failed", defaultKeyspace);
                    }
                }

                session.ChangeKeyspace(defaultKeyspace);
            }
            return session;
        });
    }
}
