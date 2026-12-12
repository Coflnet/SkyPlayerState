using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Bazaar.Client.Api;
using Coflnet.Sky.PlayerState.Services;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using MessagePack;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prometheus;

namespace Coflnet.Sky.PlayerState.Bazaar;

[MessagePackObject(AllowPrivate = true)]
internal sealed class BazaarOrderCommand
{
    [Key(0)] public string Operation { get; init; } = "";
    [Key(1)] public string? UserId { get; init; }
    [Key(2)] public string? ItemTag { get; init; }
    [Key(3)] public DateTime? Created { get; init; }
    [Key(4)] public string? Body { get; init; }
    [Key(5)] public string? ObservationRoute { get; init; }
    [Key(6)] public bool RemoveAfter { get; init; }
    [Key(7)] public DateTime EnqueuedAt { get; init; } = DateTime.UtcNow;
}

internal sealed class BazaarOrderDispatch(Kafka.KafkaCreator kafka, IConfiguration configuration,
    ILogger<BazaarOrderDispatch> logger) : IDisposable
{
    internal const string Topic = "sky-bazaar-order-dispatch";
    private const int Partitions = 16;
    private IProducer<string, BazaarOrderCommand>? producer;
    internal TaskCompletionSource TopicReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object producerLock = new();
    private static readonly Counter Handoffs = Metrics.CreateCounter("sky_userstate_bazaar_dispatch_total",
        "Kafka handoff of Bazaar order book commands", new CounterConfiguration { LabelNames = ["result"] });

    public async Task Publish(BazaarOrderCommand command)
    {
        var message = new Message<string, BazaarOrderCommand> { Key = command.UserId ?? "", Value = command };
        var backoff = new ConsumeBackoff();
        // The player lock is held until acknowledgment, including during shutdown. Saving state
        // after abandoning this handoff could prevent Kafka replay from recreating the command.
        while (true)
        {
            try
            {
                await TopicReady.Task;
                IProducer<string, BazaarOrderCommand> current;
                lock (producerLock)
                    current = producer ??= kafka.BuildProducer<string, BazaarOrderCommand>();
                var result = await current.ProduceAsync(Topic, message);
                if (result.Status != PersistenceStatus.Persisted)
                    throw new InvalidOperationException($"Kafka delivery status was {result.Status}");
                Handoffs.WithLabels("accepted").Inc();
                return;
            }
            catch (Exception e)
            {
                var delay = backoff.Next();
                Handoffs.WithLabels("retry").Inc();
                logger.LogWarning(e, "Could not publish Bazaar {Operation} for {UserId}. Retrying in {Delay}",
                    command.Operation, command.UserId, delay);
                await Task.Delay(delay);
            }
        }
    }

    internal volatile bool ProvisioningChecked;

    // EU uses an OrderedReady StatefulSet. Pod 0 is replaced last. Only it can create the
    // topic on first rollout, so an old direct delete cannot overtake a queued registration.
    // Before downgrading, stop source intake, drain dispatch, then restore direct writers.
    // With an existing topic, a migration from direct writers requires stopping ALL direct pods first.
    internal static bool CanCreateTopic(string host) =>
        !host.StartsWith("sky-player-state-", StringComparison.Ordinal) || host == "sky-player-state-0";

    internal async Task EnsureTopic(CancellationToken token)
    {
        if (TopicReady.Task.IsCompleted)
            return;
        var settings = Kafka.KafkaCreator.GetClientConfig(configuration);
        settings.AllowAutoCreateTopics = false;
        using var admin = new AdminClientBuilder(settings).Build();
        var validateOnly = !CanCreateTopic(Environment.MachineName);
        await CreateTopic(admin, validateOnly);
        // Keep the first replacement unready if the broker rejects the provisioning request.
        ProvisioningChecked = true;
        while (validateOnly && !admin.GetMetadata(TimeSpan.FromSeconds(10)).Topics.Any(t => t.Topic == Topic && !t.Error.IsError))
            await Task.Delay(TimeSpan.FromSeconds(3), token);
        TopicReady.TrySetResult();
    }

    private async Task CreateTopic(IAdminClient admin, bool validateOnly)
    {
        try
        {
            // Increasing partitions after the topic has orders can change a user's partition.
            await admin.CreateTopicsAsync([new TopicSpecification
            {
                Name = Topic, NumPartitions = Partitions, ReplicationFactor = configuration.GetValue<short>("KAFKA:REPLICATION_FACTOR")
            }], new CreateTopicsOptions { ValidateOnly = validateOnly });
        }
        catch (CreateTopicsException e) when (e.Results.All(result => result.Error.Code == ErrorCode.TopicAlreadyExists))
        {
        }
        catch (CreateTopicsException)
        {
            // A pre-provisioned topic only needs the runtime principal to read and write it.
            if (!admin.GetMetadata(TimeSpan.FromSeconds(10)).Topics.Any(topic =>
                topic.Topic == Topic && !topic.Error.IsError))
                throw;
        }
    }

    public void Dispose() => producer?.Dispose();
}

internal sealed class BazaarOrderDispatchWorker(BazaarOrderDispatch dispatch, IConfiguration configuration, BazaarOrderSync sync,
    IOrderBookApi api, ILogger<BazaarOrderSync> syncLogger, ILogger<BazaarOrderDispatchWorker> logger) : BackgroundService
{
    private static readonly Histogram QueueAge = Metrics.CreateHistogram("sky_userstate_bazaar_dispatch_age_seconds",
        "Age of an order book command when dispatch begins",
        new HistogramConfiguration { Buckets = Histogram.ExponentialBuckets(1, 4, 10) });

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var config = new ConsumerConfig(Kafka.KafkaCreator.GetClientConfig(configuration))
        {
            GroupId = BazaarOrderDispatch.Topic,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky,
            SessionTimeoutMs = 30_000,
            AllowAutoCreateTopics = false
        };
        var backoff = new ConsumeBackoff();
        return ConsumeRetryLoop.RunAsync(BazaarOrderDispatch.Topic, async () =>
        {
            await dispatch.EnsureTopic(stoppingToken);
            await Kafka.KafkaConsumer.ConsumePartitionedParallelBatch<BazaarOrderCommand>(config, [BazaarOrderDispatch.Topic],
                async (_, batch, revoked) =>
                {
                    using var work = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, revoked);
                    await DeliverBatch(batch, work.Token);
                    backoff.Reset();
                }, stoppingToken, maxChunkSizePerPartition: 32, partitionStallTimeout: TimeSpan.FromMinutes(10));
        }, backoff, logger, stoppingToken);
    }

    private Task DeliverBatch(IEnumerable<BazaarOrderCommand> batch, CancellationToken token)
        => Task.WhenAll(batch.GroupBy(command => command.UserId ?? "").Select(async group =>
        {
            foreach (var command in group)
            {
                token.ThrowIfCancellationRequested();
                QueueAge.Observe(Math.Max(0, (DateTime.UtcNow - command.EnqueuedAt).TotalSeconds));
                try
                {
                    await sync.Deliver(command, syncLogger, api, token);
                }
                catch (Exception e) when (BazaarOrderSync.IsRejected(e))
                {
                    // Delivery logged the rejection. Keep the queue moving for the user's next command.
                }
            }
        }));
}
