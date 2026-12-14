using Asisya.Application.Abstractions;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Asisya.Worker.HostedServices;

internal sealed partial class BulkGenerationRecoveryService(
    IServiceScopeFactory scopeFactory,
    IOptions<BulkGenerationRetryOptions> retryOptions,
    IOptions<BulkGenerationJobOptions> jobOptions,
    TimeProvider timeProvider,
    ILogger<BulkGenerationRecoveryService> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private const int BatchSize = 100;

    private sealed record RecoveryCandidate(Guid Id, DateTimeOffset UpdatedAt);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryWindow = TimeSpan.Zero;
        for (var retry = 1; retry <= jobOptions.Value.MaxRetryAttempts; retry++)
        {
            retryWindow += retryOptions.Value.Delay(retry);
        }

        var grace = TimeSpan.FromSeconds(Math.Max(300, retryWindow.TotalSeconds + 60));
        using var timer = new PeriodicTimer(PollInterval, timeProvider);
        do
        {
            try
            {
                await ReconcileAsync(timeProvider.GetUtcNow() - grace, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogScanFailed(ex);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task ReconcileAsync(DateTimeOffset staleBefore, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var after = new RecoveryCandidate(Guid.Empty, DateTimeOffset.MinValue);
        while (true)
        {
            List<RecoveryCandidate> batch;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AsisyaDbContext>();
                batch = await db.Database.SqlQuery<RecoveryCandidate>($"""
                    SELECT j.job_id AS "Id", j.updated_at AS "UpdatedAt"
                    FROM bulk_generation_jobs j
                    WHERE j.status NOT IN ('Completed', 'Failed')
                      AND j.updated_at <= {staleBefore}
                      AND (j.updated_at, j.job_id) > ({after.UpdatedAt}, {after.Id})
                      AND (j.next_retry_at IS NULL OR j.next_retry_at <= {now})
                      AND NOT EXISTS (
                          SELECT 1 FROM outbox_messages o
                          WHERE o.dispatched_at IS NULL AND o.payload->>'jobId' = j.job_id::text
                      )
                    ORDER BY j.updated_at, j.job_id
                    LIMIT {BatchSize}
                    """).ToListAsync(cancellationToken);
            }

            foreach (var candidate in batch)
            {
                await QueueRecoveryAsync(candidate.Id, staleBefore, cancellationToken);
            }

            if (batch.Count < BatchSize)
            {
                return;
            }

            after = batch[^1];
        }
    }

    private async Task QueueRecoveryAsync(Guid jobId, DateTimeOffset staleBefore, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await using var jobLock = await services.GetRequiredService<IBulkGenerationJobLockProvider>().TryAcquireAsync(jobId, cancellationToken);
        if (jobLock is null)
        {
            return;
        }

        var job = await services.GetRequiredService<IBulkGenerationJobRepository>().FindAsync(jobId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        if (job is null || job.IsTerminal || job.UpdatedAt > staleBefore || job.NextRetryAt > now)
        {
            return;
        }

        var db = services.GetRequiredService<AsisyaDbContext>();
        var jobKey = jobId.ToString();

        if (await db.Database.SqlQuery<int>($"""
            SELECT 1 FROM outbox_messages WHERE dispatched_at IS NULL AND payload->>'jobId' = {jobKey}
            """).AnyAsync(cancellationToken))
        {
            return;
        }

        var message = BulkGenerationRequestedMessage.Create(jobId, correlationId: null, now);
        job.MarkRecoveryQueued(now);
        services.GetRequiredService<IOutbox>().Add(new OutboxEnvelope(message.MessageId, message.MessageType, message.Serialize(), null, now));
        await db.SaveChangesAsync(cancellationToken);
        LogRecoveryQueued(jobId, message.MessageId);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bulk generation recovery scan failed; will retry on the next scan")]
    private partial void LogScanFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Queued recovery for abandoned bulk generation job {JobId} in outbox message {MessageId}")]
    private partial void LogRecoveryQueued(Guid jobId, Guid messageId);
}
