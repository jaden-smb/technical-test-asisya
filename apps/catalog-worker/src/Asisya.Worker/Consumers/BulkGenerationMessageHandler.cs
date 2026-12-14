using Asisya.Application.Products.BulkGeneration;
using Microsoft.Extensions.Options;

namespace Asisya.Worker.Consumers;

internal enum DeliveryAction
{
    Ack,
    Retry,
    DeadLetter,
}

internal sealed record DeliveryDecision(DeliveryAction Action, int RetryNumber = 0, string? Reason = null)
{
    public static readonly DeliveryDecision Ack = new(DeliveryAction.Ack);

    public static DeliveryDecision Retry(int retryNumber, string reason) => new(DeliveryAction.Retry, retryNumber, reason);

    public static DeliveryDecision DeadLetter(string reason) => new(DeliveryAction.DeadLetter, Reason: reason);
}

internal sealed record IncomingDelivery(ReadOnlyMemory<byte> Body, string? MessageId, bool Redelivered, int RetryCount);

internal sealed partial class BulkGenerationMessageHandler(
    IServiceScopeFactory scopeFactory,
    IOptions<BulkGenerationJobOptions> jobOptions,
    ILogger<BulkGenerationMessageHandler> logger)
{
    public async Task<DeliveryDecision> HandleAsync(IncomingDelivery delivery, CancellationToken cancellationToken)
    {
        BulkGenerationRequestedMessage message;
        try
        {
            message = BulkGenerationRequestedMessage.Deserialize(delivery.Body.Span);
        }
        catch (InvalidMessageException ex)
        {
            LogInvalidMessage(delivery.MessageId, ex.Message);
            return DeliveryDecision.DeadLetter($"Invalid message: {ex.Message}");
        }

        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["JobId"] = message.JobId,
            ["MessageId"] = message.MessageId,
            ["CorrelationId"] = message.CorrelationId,
            ["Redelivered"] = delivery.Redelivered,
            ["RetryCount"] = delivery.RetryCount,
        });
        LogReceived(message.JobId, DateTimeOffset.UtcNow - message.OccurredAt);

        BulkGenerationProcessingResult result;
        try
        {
            await using var serviceScope = scopeFactory.CreateAsyncScope();
            var processor = serviceScope.ServiceProvider.GetRequiredService<BulkGenerationJobProcessor>();
            result = await processor.ProcessAsync(message.JobId, message.CorrelationId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogStateNotRecorded(ex, message.JobId);
            return RetryUnrecorded(delivery, "The job state could not be read or recorded (database unavailable).");
        }

        LogOutcome(message.JobId, result.Outcome, result.AttemptCount);
        return result.Outcome switch
        {
            BulkGenerationOutcome.Completed or BulkGenerationOutcome.AlreadyFinished
                or BulkGenerationOutcome.RetryScheduled or BulkGenerationOutcome.RetryNotDue => DeliveryDecision.Ack,
            BulkGenerationOutcome.NotFound => DeliveryDecision.DeadLetter($"Bulk generation job {message.JobId} does not exist."),
            BulkGenerationOutcome.Failed => DeliveryDecision.DeadLetter(result.FailureReason ?? "Job failed."),
            BulkGenerationOutcome.InProgressElsewhere => RetryUnrecorded(delivery, "The job is locked by another worker session."),
            _ => throw new InvalidOperationException($"Unknown outcome {result.Outcome}."),
        };
    }

    private DeliveryDecision RetryUnrecorded(IncomingDelivery delivery, string reason) =>
        delivery.RetryCount < jobOptions.Value.MaxRetryAttempts
            ? DeliveryDecision.Retry(delivery.RetryCount + 1, reason)
            : DeliveryDecision.DeadLetter($"{reason} Retries exhausted.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message {MessageId} rejected: {Reason}")]
    private partial void LogInvalidMessage(string? messageId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Received bulk generation request for job {JobId} ({Age} after it was requested)")]
    private partial void LogReceived(Guid jobId, TimeSpan age);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bulk generation job {JobId}: state could not be read or recorded")]
    private partial void LogStateNotRecorded(Exception exception, Guid jobId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bulk generation job {JobId}: {Outcome} (attempt {Attempt})")]
    private partial void LogOutcome(Guid jobId, BulkGenerationOutcome outcome, int attempt);
}
