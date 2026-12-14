using System.Text;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Infrastructure.Outbox;
using Asisya.Worker.Health;
using Asisya.Worker.Messaging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Asisya.Worker.HostedServices;

internal sealed partial class OutboxDispatcherService(
    IServiceScopeFactory scopeFactory,
    RabbitMqPublisher publisher,
    WorkerStatus status,
    IOptions<OutboxOptions> options,
    ILogger<OutboxDispatcherService> logger) : BackgroundService
{
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(10);
    private const int CleanupBatchSize = 1_000;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var batchLease = TimeSpan.FromSeconds(settings.ClaimLeaseSeconds);
        var publishLease = TimeSpan.FromSeconds(Math.Max(batchLease.TotalSeconds, publisher.PublishTimeout.TotalSeconds + 5));
        var nextCleanup = DateTimeOffset.UtcNow;
        while (!stoppingToken.IsCancellationRequested)
        {
            var claimedFullBatch = false;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<OutboxStore>();

                var batch = await store.ClaimBatchAsync(settings.BatchSize, batchLease, stoppingToken);
                var failures = 0;
                var brokerUnavailable = false;
                foreach (var message in batch)
                {
                    if (brokerUnavailable)
                    {
                        if (!await store.MarkFailedAsync(message, settings.RetryDelay(message.AttemptCount),
                                "Not attempted: message broker unavailable.", stoppingToken))
                        {
                            LogClaimLost(message.MessageId, message.AttemptCount);
                        }

                        failures++;
                        continue;
                    }

                    var result = await DispatchAsync(store, message, publishLease, settings, stoppingToken);
                    if (result is DispatchResult.Rejected or DispatchResult.BrokerUnavailable)
                    {
                        failures++;
                        brokerUnavailable = result == DispatchResult.BrokerUnavailable;
                    }
                }

                if (failures == 0)
                {
                    status.OutboxCycleSucceeded();
                }

                claimedFullBatch = batch.Count == settings.BatchSize && failures == 0;

                if (DateTimeOffset.UtcNow >= nextCleanup)
                {
                    var deleted = await store.DeleteDispatchedAsync(TimeSpan.FromHours(settings.RetentionHours), CleanupBatchSize, stoppingToken);
                    if (deleted > 0)
                    {
                        LogCleanedUp(deleted);
                    }

                    nextCleanup = DateTimeOffset.UtcNow + CleanupInterval;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LogCycleFailed(ex);
            }

            if (!claimedFullBatch)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(settings.PollIntervalSeconds), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private enum DispatchResult
    {
        Published,
        ClaimLost,
        Rejected,
        BrokerUnavailable,
    }

    private async Task<DispatchResult> DispatchAsync(
        OutboxStore store, ClaimedOutboxMessage message, TimeSpan publishLease, OutboxOptions settings, CancellationToken cancellationToken)
    {
        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["MessageId"] = message.MessageId,
            ["CorrelationId"] = message.CorrelationId,
            ["PublishAttempt"] = message.AttemptCount,
        });

        if (!await store.TryRenewClaimAsync(message, publishLease, cancellationToken))
        {
            LogClaimLost(message.MessageId, message.AttemptCount);
            return DispatchResult.ClaimLost;
        }

        try
        {
            var (exchange, routingKey) = Route(message.MessageType);
            var properties = new BasicProperties
            {
                MessageId = message.MessageId.ToString(),
                CorrelationId = message.CorrelationId,
                Type = message.MessageType,
                ContentType = "application/json",
                Timestamp = new AmqpTimestamp(message.OccurredAt.ToUnixTimeSeconds()),
                AppId = "asisya-catalog",
            };
            await publisher.PublishAsync(exchange, routingKey, properties, Encoding.UTF8.GetBytes(message.Payload), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var delay = settings.RetryDelay(message.AttemptCount);
            var error = Describe(ex);
            if (await store.MarkFailedAsync(message, delay, error, cancellationToken))
            {
                LogPublishFailed(ex, message.MessageId, message.AttemptCount, delay.TotalSeconds, error);
            }
            else
            {
                LogClaimLost(message.MessageId, message.AttemptCount);
            }

            return ex is PublishException or NotSupportedException ? DispatchResult.Rejected : DispatchResult.BrokerUnavailable;
        }

        if (!await store.MarkDispatchedAsync(message, cancellationToken))
        {
            LogClaimLost(message.MessageId, message.AttemptCount);
            return DispatchResult.ClaimLost;
        }

        LogPublished(message.MessageId, message.AttemptCount, DateTimeOffset.UtcNow - message.OccurredAt);
        return DispatchResult.Published;
    }

    private static (string Exchange, string RoutingKey) Route(string messageType) => messageType switch
    {
        BulkGenerationRequestedMessage.Type => (RabbitMqTopology.CommandsExchange, RabbitMqTopology.RoutingKey),
        _ => throw new NotSupportedException("No route is configured for this outbox message type."),
    };

    private static string Describe(Exception exception) => exception switch
    {
        PublishException { IsReturn: true } => "Unroutable: the broker returned the message (missing binding).",
        PublishException => "The broker rejected (nacked) the message.",
        TimeoutException => "Timed out publishing to the broker.",
        BrokerUnreachableException or ConnectFailureException => "Message broker unreachable.",
        OperationInterruptedException or AlreadyClosedException => "Broker connection or channel closed during publication.",
        NotSupportedException => "No route is configured for this outbox message type.",
        _ => $"Publication failed ({exception.GetType().Name}).",
    };

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Outbox message {MessageId} published (attempt {PublishAttempt}, {Delay} after it was stored)")]
    private partial void LogPublished(Guid messageId, int publishAttempt, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Outbox message {MessageId} publication attempt {PublishAttempt} failed; retrying in {DelaySeconds} s: {Error}")]
    private partial void LogPublishFailed(Exception exception, Guid messageId, int publishAttempt, double delaySeconds, string error);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignoring stale outbox claim for message {MessageId} (attempt {PublishAttempt})")]
    private partial void LogClaimLost(Guid messageId, int publishAttempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox dispatch cycle failed; retrying after the poll interval")]
    private partial void LogCycleFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} dispatched outbox messages past retention")]
    private partial void LogCleanedUp(int count);
}
