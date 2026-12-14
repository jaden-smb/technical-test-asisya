using Asisya.Application.Products.BulkGeneration;
using Asisya.IntegrationTests.Infrastructure;
using Asisya.Worker.HostedServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Asisya.IntegrationTests;

public sealed class BulkGenerationRecoveryTests(ApiFactory factory)
{
    [Fact]
    public async Task Recovery_pages_through_tied_timestamps_and_only_requeues_eligible_jobs()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = factory.Services;
        using var recovery = new BulkGenerationRecoveryService(services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new BulkGenerationRetryOptions()), Options.Create(new BulkGenerationJobOptions()),
            TimeProvider.System, NullLogger<BulkGenerationRecoveryService>.Instance);
        var fingerprint = Guid.NewGuid().ToString("N").PadRight(64, '0');
        var cutoff = new DateTimeOffset(2000, 1, 2, 0, 0, 0, TimeSpan.Zero);

        try
        {
            await BulkJobTestData.ExecuteAsync(factory, """
                INSERT INTO bulk_generation_jobs (job_id, requested_by_user_id, status, requested_count,
                    inserted_count, category_ids, seed, request_fingerprint, attempt_count, created_at, updated_at,
                    completed_at, next_retry_at)
                SELECT md5(@fingerprint || n::text)::uuid, u.user_id,
                    CASE n WHEN 104 THEN 'Retrying' WHEN 105 THEN 'Completed' ELSE 'Pending' END,
                    1, CASE WHEN n = 105 THEN 1 ELSE 0 END, ARRAY[1], n, @fingerprint, 0,
                    @cutoff - interval '1 day', CASE WHEN n = 106 THEN @cutoff + interval '1 day' ELSE @cutoff END,
                    CASE WHEN n = 105 THEN @cutoff END, CASE WHEN n = 104 THEN now() + interval '1 day' END
                FROM generate_series(1, 107) n CROSS JOIN users u WHERE u.username = @username;

                INSERT INTO outbox_messages (message_id, message_type, payload, occurred_at, next_attempt_at, dispatched_at, attempt_count)
                SELECT job_id, @messageType, jsonb_build_object('jobId', job_id), @cutoff,
                    now() + interval '1 day', CASE WHEN seed = 107 THEN @cutoff END, 0
                FROM bulk_generation_jobs WHERE request_fingerprint = @fingerprint AND seed IN (103, 107);
                """, ct, ("fingerprint", fingerprint), ("cutoff", cutoff), ("username", ApiFactory.Username),
                ("messageType", BulkGenerationRequestedMessage.Type));

            await recovery.ReconcileAsync(cutoff, ct);
            await recovery.ReconcileAsync(cutoff, ct);

            Assert.Equal(107, await BulkJobTestData.ScalarAsync(factory, """
                SELECT count(*) FROM bulk_generation_jobs j
                WHERE j.request_fingerprint = @fingerprint AND (
                    SELECT count(*) FROM outbox_messages o
                    WHERE o.payload->>'jobId' = j.job_id::text AND o.occurred_at > @cutoff
                ) = CASE WHEN j.seed <= 102 OR j.seed = 107 THEN 1 ELSE 0 END
                """, ct, ("fingerprint", fingerprint), ("cutoff", cutoff)));
        }
        finally
        {
            await BulkJobTestData.ExecuteAsync(factory, """
                DELETE FROM outbox_messages o USING bulk_generation_jobs j
                WHERE j.request_fingerprint = @fingerprint AND o.payload->>'jobId' = j.job_id::text;
                DELETE FROM bulk_generation_jobs WHERE request_fingerprint = @fingerprint;
                """, CancellationToken.None, ("fingerprint", fingerprint));
        }
    }
}
