using System.Diagnostics;
using Asisya.Application.Abstractions;
using Asisya.Application.Caching;
using Asisya.Domain.Products;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Asisya.Application.Products.BulkGeneration;

public sealed partial class BulkGenerationJobProcessor(
    IBulkGenerationJobLockProvider locks,
    IBulkGenerationJobRepository jobs,
    ICategoryRepository categories,
    IProductBulkWriter writer,
    IOutbox outbox,
    IUnitOfWork unitOfWork,
    IOptions<BulkGenerationOptions> limits,
    IOptions<BulkGenerationJobOptions> jobOptions,
    IOptions<BulkGenerationRetryOptions> retryOptions,
    ICatalogCache cache,
    TimeProvider timeProvider,
    ILogger<BulkGenerationJobProcessor> logger)
{
    private readonly BulkGenerationJobOptions _jobOptions = jobOptions.Value;

    public async Task<BulkGenerationProcessingResult> ProcessAsync(Guid jobId, string? correlationId, CancellationToken cancellationToken)
    {
        await using var jobLock = await locks.TryAcquireAsync(jobId, cancellationToken);
        if (jobLock is null)
        {
            LogInProgressElsewhere(jobId);
            return new BulkGenerationProcessingResult(BulkGenerationOutcome.InProgressElsewhere, 0);
        }

        var job = await jobs.FindAsync(jobId, cancellationToken);
        if (job is null)
        {
            return new BulkGenerationProcessingResult(BulkGenerationOutcome.NotFound, 0);
        }

        if (job.IsTerminal)
        {
            LogAlreadyFinished(jobId, job.Status);
            return new BulkGenerationProcessingResult(BulkGenerationOutcome.AlreadyFinished, job.AttemptCount, job.FailureReason);
        }

        var now = timeProvider.GetUtcNow();
        if (job.NextRetryAt > now)
        {
            return new BulkGenerationProcessingResult(BulkGenerationOutcome.RetryNotDue, job.AttemptCount);
        }

        if (job.Status == BulkGenerationJobStatus.Processing)
        {
            LogReclaimingAbandonedAttempt(jobId, job.AttemptCount);
            if (job.AttemptCount >= _jobOptions.MaxAttempts)
            {
                return await FailAsync(job, "Processing was interrupted repeatedly; the retry budget is exhausted.", cancellationToken);
            }
        }

        job.StartAttempt(now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        LogAttemptStarted(jobId, job.AttemptCount, job.RequestedCount);

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var categoryIds = job.CategoryIds;
            BulkGenerationRequestValidator.ValidateLimits(job.RequestedCount, categoryIds, limits.Value);
            var ordered = await BulkGenerationRequestValidator.ResolveCategoriesAsync(categories, categoryIds, cancellationToken);
            var products = ProductDataGenerator.Generate(job.RequestedCount, ordered, job.Seed);

            var inserted = await writer.InsertAsync(
                products,
                TimeSpan.FromSeconds(_jobOptions.ProductLockWaitSeconds),
                async (rows, token) =>
                {
                    job.Complete(rows, timeProvider.GetUtcNow());
                    await unitOfWork.SaveChangesAsync(token);
                },
                cancellationToken);

            stopwatch.Stop();
            var rowsPerSecond = stopwatch.Elapsed.TotalSeconds > 0 ? inserted / stopwatch.Elapsed.TotalSeconds : inserted;
            LogCompleted(jobId, job.AttemptCount, inserted, stopwatch.ElapsedMilliseconds, rowsPerSecond);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await jobs.ReloadAsync(job, cancellationToken);
            if (job.Status != BulkGenerationJobStatus.Completed)
            {
                return await HandleFailedAttemptAsync(job, ex, stopwatch.ElapsedMilliseconds, correlationId, cancellationToken);
            }
        }

        await cache.InvalidateAsync([CatalogCacheKeys.ProductQueries]);
        return new BulkGenerationProcessingResult(BulkGenerationOutcome.Completed, job.AttemptCount);
    }

    private async Task<BulkGenerationProcessingResult> HandleFailedAttemptAsync(
        BulkGenerationJob job, Exception ex, long elapsedMilliseconds, string? correlationId, CancellationToken cancellationToken)
    {
        var failure = BulkGenerationFailure.From(ex);
        LogAttemptFailed(ex, job.Id, job.AttemptCount, failure.IsPermanent, elapsedMilliseconds);
        if (failure.IsPermanent || job.AttemptCount >= _jobOptions.MaxAttempts)
        {
            return await FailAsync(job, failure.Reason, cancellationToken);
        }

        var now = timeProvider.GetUtcNow();
        var dueAt = now + retryOptions.Value.Delay(job.AttemptCount);
        var message = BulkGenerationRequestedMessage.Create(job.Id, correlationId, now);
        job.ScheduleRetry(failure.Reason, now, dueAt);
        outbox.Add(new OutboxEnvelope(message.MessageId, message.MessageType, message.Serialize(), message.CorrelationId, now, dueAt));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new BulkGenerationProcessingResult(BulkGenerationOutcome.RetryScheduled, job.AttemptCount);
    }

    private async Task<BulkGenerationProcessingResult> FailAsync(BulkGenerationJob job, string reason, CancellationToken cancellationToken)
    {
        job.Fail(reason, timeProvider.GetUtcNow());
        await unitOfWork.SaveChangesAsync(cancellationToken);
        LogFailed(job.Id, job.AttemptCount, reason);
        return new BulkGenerationProcessingResult(BulkGenerationOutcome.Failed, job.AttemptCount, job.FailureReason);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Bulk generation job {JobId} is being processed by another worker")]
    private partial void LogInProgressElsewhere(Guid jobId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bulk generation job {JobId} already {JobStatus}; duplicate message ignored")]
    private partial void LogAlreadyFinished(Guid jobId, BulkGenerationJobStatus jobStatus);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bulk generation job {JobId} attempt {Attempt} was abandoned by a previous worker; reclaiming")]
    private partial void LogReclaimingAbandonedAttempt(Guid jobId, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bulk generation job {JobId} attempt {Attempt} started: {Count} products")]
    private partial void LogAttemptStarted(Guid jobId, int attempt, int count);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Bulk generation job {JobId} completed on attempt {Attempt}: {Inserted} rows in {ElapsedMs} ms ({RowsPerSecond:F0} rows/s)")]
    private partial void LogCompleted(Guid jobId, int attempt, long inserted, long elapsedMs, double rowsPerSecond);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Bulk generation job {JobId} attempt {Attempt} failed after {ElapsedMs} ms (permanent: {Permanent}); transaction rolled back")]
    private partial void LogAttemptFailed(Exception exception, Guid jobId, int attempt, bool permanent, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "Bulk generation job {JobId} failed after {Attempt} attempt(s): {FailureReason}")]
    private partial void LogFailed(Guid jobId, int attempt, string failureReason);
}
