using System.Globalization;
using System.Text;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Worker.Configuration;
using Asisya.Worker.Consumers;
using Asisya.Worker.Health;
using Asisya.Worker.Messaging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Asisya.Worker.HostedServices;

internal sealed partial class BulkGenerationConsumerService(
    RabbitMqConnectionFactory connectionFactory,
    RabbitMqPublisher publisher,
    BulkGenerationMessageHandler handler,
    WorkerStatus status,
    IOptions<WorkerOptions> workerOptions,
    IOptions<BulkGenerationRetryOptions> retryOptions,
    IOptions<RabbitMqOptions> rabbitOptions,
    ILogger<BulkGenerationConsumerService> logger) : BackgroundService
{
    public const string RetryCountHeader = "x-asisya-retry-count";
    public const string FailureReasonHeader = "x-asisya-failure-reason";
    public const string FailedAtHeader = "x-asisya-failed-at";

    private readonly CancellationTokenSource _processingCancellation = new();
    private readonly Lock _inFlightSync = new();
    private int _inFlight;
    private TaskCompletionSource _idle = CompletedIdle();

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (cancellationToken.IsCancellationRequested)
        {
            await _processingCancellation.CancelAsync();
        }
    }

    public override void Dispose()
    {
        _processingCancellation.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeUntilClosedAsync(stoppingToken);
                failures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failures++;
                LogConsumerFailed(ex, failures);
            }
            finally
            {
                status.SetConsumerConnected(false);
            }

            var delay = TimeSpan.FromSeconds(Math.Min(rabbitOptions.Value.ReconnectMaxDelaySeconds, Math.Pow(2, Math.Min(failures, 10))));
            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ConsumeUntilClosedAsync(CancellationToken stoppingToken)
    {
        var settings = workerOptions.Value;
        await using var connection = await connectionFactory.CreateConnectionAsync("asisya-worker-consumer", stoppingToken);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: false, publisherConfirmationTrackingEnabled: false,
                consumerDispatchConcurrency: (ushort)settings.MaxConcurrency),
            stoppingToken);
        await RabbitMqTopology.DeclareAsync(channel, retryOptions.Value.RetryDelaysSeconds, stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: settings.PrefetchCount, global: false, stoppingToken);

        var closed = new TaskCompletionSource<ShutdownEventArgs?>(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, args) =>
        {
            closed.TrySetResult(args);
            return Task.CompletedTask;
        };

        using var channelGate = new SemaphoreSlim(1, 1);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => OnDeliveryAsync(channel, channelGate, delivery);
        consumer.UnregisteredAsync += (_, _) =>
        {
            closed.TrySetResult(null);
            return Task.CompletedTask;
        };
        var consumerTag = await channel.BasicConsumeAsync(RabbitMqTopology.Queue, autoAck: false, consumer, stoppingToken);

        status.SetConsumerConnected(true);
        LogConsuming(RabbitMqTopology.Queue, settings.PrefetchCount, settings.MaxConcurrency);
        try
        {
            var shutdown = await closed.Task.WaitAsync(stoppingToken);
            if (shutdown is not null)
            {
                LogChannelClosed(shutdown.ReplyCode, shutdown.ReplyText);
            }
            else
            {
                LogSubscriptionCancelled();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            LogDraining(InFlight);
            try
            {
                await channel.BasicCancelAsync(consumerTag, noWait: false, CancellationToken.None);
            }
            catch (Exception ex) when (ex is OperationInterruptedException or AlreadyClosedException)
            {
                // Channel already gone
            }

            await WaitForIdleAsync();
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "RabbitMQ cancelled the bulk generation subscription; reconnecting")]
    private partial void LogSubscriptionCancelled();

    private async Task OnDeliveryAsync(IChannel channel, SemaphoreSlim channelGate, BasicDeliverEventArgs delivery)
    {
        EnterInFlight();
        try
        {
            var incoming = new IncomingDelivery(delivery.Body, delivery.BasicProperties.MessageId, delivery.Redelivered,
                ReadRetryCount(delivery.BasicProperties));
            var decision = await handler.HandleAsync(incoming, _processingCancellation.Token);
            await SettleAsync(channel, channelGate, delivery, decision);
        }
        catch (OperationCanceledException) when (_processingCancellation.IsCancellationRequested)
        {
            LogAbandonedOnShutdown(delivery.DeliveryTag);
        }
        catch (Exception ex)
        {
            LogSettlementFailed(ex, delivery.DeliveryTag);
        }
        finally
        {
            ExitInFlight();
        }
    }

    private async Task SettleAsync(IChannel channel, SemaphoreSlim channelGate, BasicDeliverEventArgs delivery, DeliveryDecision decision)
    {
        switch (decision.Action)
        {
            case DeliveryAction.Ack:
                await WithChannelAsync(channelGate, () => channel.BasicAckAsync(delivery.DeliveryTag, multiple: false).AsTask());
                return;

            case DeliveryAction.Retry:
                var delay = retryOptions.Value.Delay(decision.RetryNumber);
                var delaySeconds = (int)delay.TotalSeconds;
                try
                {
                    await publisher.PublishAsync(RabbitMqTopology.RetryExchange, RabbitMqTopology.RetryRoutingKey(delaySeconds),
                        CopyProperties(delivery.BasicProperties, decision.RetryNumber, decision.Reason, deadLetter: false), delivery.Body,
                        _processingCancellation.Token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogRepublishFailed(ex, "retry");
                    await WithChannelAsync(channelGate, () => channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true).AsTask());
                    return;
                }

                LogRetryScheduled(decision.RetryNumber, delaySeconds, decision.Reason);
                await WithChannelAsync(channelGate, () => channel.BasicAckAsync(delivery.DeliveryTag, multiple: false).AsTask());
                return;

            case DeliveryAction.DeadLetter:
                try
                {
                    await publisher.PublishAsync(RabbitMqTopology.DeadLetterExchange, RabbitMqTopology.RoutingKey,
                        CopyProperties(delivery.BasicProperties, null, decision.Reason, deadLetter: true), delivery.Body,
                        _processingCancellation.Token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogRepublishFailed(ex, "dead-letter");
                    await WithChannelAsync(channelGate, () => channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false).AsTask());
                    return;
                }

                LogDeadLettered(decision.Reason);
                await WithChannelAsync(channelGate, () => channel.BasicAckAsync(delivery.DeliveryTag, multiple: false).AsTask());
                return;

            default:
                throw new InvalidOperationException($"Unknown delivery action {decision.Action}.");
        }
    }

    private static BasicProperties CopyProperties(IReadOnlyBasicProperties original, int? retryCount, string? reason, bool deadLetter)
    {
        var headers = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (original.Headers is not null)
        {
            foreach (var (key, value) in original.Headers)
            {
                if (!string.Equals(key, "x-death", StringComparison.Ordinal))
                {
                    headers[key] = value;
                }
            }
        }

        if (retryCount is { } count)
        {
            headers[RetryCountHeader] = count;
        }

        if (reason is not null)
        {
            headers[FailureReasonHeader] = reason;
        }

        if (deadLetter)
        {
            headers[FailedAtHeader] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        }

        return new BasicProperties
        {
            MessageId = original.MessageId,
            CorrelationId = original.CorrelationId,
            Type = original.Type,
            ContentType = original.ContentType,
            Timestamp = original.Timestamp,
            AppId = original.AppId,
            Headers = headers,
        };
    }

    internal static int ReadRetryCount(IReadOnlyBasicProperties properties) =>
        properties.Headers?.TryGetValue(RetryCountHeader, out var value) == true
            ? value switch
            {
                int count => Math.Max(0, count),
                long count => (int)Math.Clamp(count, 0, int.MaxValue),
                byte[] text when int.TryParse(Encoding.UTF8.GetString(text), NumberStyles.None, CultureInfo.InvariantCulture, out var count) => count,
                _ => 0,
            }
            : 0;

    private static async Task WithChannelAsync(SemaphoreSlim gate, Func<Task> operation)
    {
        await gate.WaitAsync();
        try
        {
            await operation();
        }
        finally
        {
            gate.Release();
        }
    }

    private int InFlight
    {
        get
        {
            lock (_inFlightSync)
            {
                return _inFlight;
            }
        }
    }

    private void EnterInFlight()
    {
        lock (_inFlightSync)
        {
            if (_inFlight++ == 0)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    private void ExitInFlight()
    {
        lock (_inFlightSync)
        {
            if (--_inFlight == 0)
            {
                _idle.TrySetResult();
            }
        }
    }

    private Task WaitForIdleAsync()
    {
        lock (_inFlightSync)
        {
            return _idle.Task;
        }
    }

    private static TaskCompletionSource CompletedIdle()
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        idle.SetResult();
        return idle;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Consuming {Queue} (prefetch {PrefetchCount}, concurrency {MaxConcurrency}); RabbitMQ connection state: open")]
    private partial void LogConsuming(string queue, ushort prefetchCount, int maxConcurrency);

    [LoggerMessage(Level = LogLevel.Warning, Message = "RabbitMQ channel closed ({ReplyCode} {ReplyText}); reconnecting")]
    private partial void LogChannelClosed(ushort replyCode, string replyText);

    [LoggerMessage(Level = LogLevel.Warning, Message = "RabbitMQ consumer unavailable (consecutive failure {Failures}); reconnecting with backoff")]
    private partial void LogConsumerFailed(Exception exception, int failures);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stopping consumer; waiting for {InFlight} in-flight message(s)")]
    private partial void LogDraining(int inFlight);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Delivery {DeliveryTag} cancelled by shutdown before completion; it will be redelivered")]
    private partial void LogAbandonedOnShutdown(ulong deliveryTag);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivery {DeliveryTag} could not be settled; the broker will redeliver it")]
    private partial void LogSettlementFailed(Exception exception, ulong deliveryTag);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not publish the {Kind} copy of a message; falling back to nack")]
    private partial void LogRepublishFailed(Exception exception, string kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retry {RetryNumber} scheduled in {DelaySeconds} s: {Reason}")]
    private partial void LogRetryScheduled(int retryNumber, int delaySeconds, string? reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message dead-lettered: {Reason}")]
    private partial void LogDeadLettered(string? reason);
}
