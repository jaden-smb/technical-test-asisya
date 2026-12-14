using System.Net;
using System.Net.Http.Json;
using System.Text;
using Asisya.Application.Abstractions;
using Asisya.Application.Common;
using Asisya.Application.Products;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Domain.Products;
using Asisya.Infrastructure.Persistence;
using Asisya.IntegrationTests.Infrastructure;
using Asisya.Worker.Consumers;
using Asisya.Worker.HostedServices;
using Asisya.Worker.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RabbitMQ.Client;

namespace Asisya.IntegrationTests;

/// <summary>
/// End-to-end asynchronous generation on real infrastructure: API → PostgreSQL (job + outbox) → outbox dispatcher →
/// RabbitMQ → worker → binary COPY, including post-commit Redis invalidation.
/// </summary>
public sealed class BulkGenerationWorkflowTests(ApiFactory factory, RabbitMqFixture rabbit, RedisFixture redis)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private Task<WorkerHost> StartWorkerAsync(IReadOnlyDictionary<string, string?>? overrides = null) =>
        WorkerHost.StartAsync(factory.ConnectionString, rabbit.Host, rabbit.Port, overrides);

    private async Task<(HttpClient Client, int CategoryId)> ArrangeAsync(string categoryPrefix = "CLOUD")
    {
        await IsolateAsync();
        var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client, TestData.UniqueName(categoryPrefix));
        return (client, category.CategoryId);
    }

    [Fact]
    public async Task A_job_flows_from_the_api_through_the_outbox_and_broker_to_the_worker()
    {
        await IsolateAsync();
        var client = await factory.CreateAuthenticatedClientAsync();
        var servers = await TestData.CreateCategoryAsync(client, TestData.UniqueName("SERVIDORES"));
        var cloud = await TestData.CreateCategoryAsync(client, TestData.UniqueName("CLOUD"));
        var prefix = Guid.NewGuid().ToString("N");
        await using var cachedApi = factory.WithWebHostBuilder(builder => redis.Configure(builder, prefix));
        using var cachedClient = cachedApi.CreateClient();
        cachedClient.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        var baseline = await BrowseCountAsync(cachedClient);
        await using var worker = await StartWorkerAsync(redis.Settings(prefix));

        var accepted = await BulkJobTestData.SubmitAcceptedAsync(client, 2_000, [servers.CategoryId, cloud.CategoryId], _ct);
        var job = await BulkJobTestData.WaitForStatusAsync(client, accepted.JobId, BulkGenerationJobStatus.Completed, _ct);

        Assert.Equal(2_000, job.InsertedCount);
        Assert.Equal(1, job.AttemptCount);
        Assert.NotNull(job.StartedAt);
        Assert.NotNull(job.DurationMilliseconds);
        Assert.Null(job.FailureReason);
        Assert.Equal(1_000, await BulkJobTestData.CountProductsAsync(factory, servers.CategoryId, _ct));
        Assert.Equal(1_000, await BulkJobTestData.CountProductsAsync(factory, cloud.CategoryId, _ct));
        // Completed is authoritative before best-effort invalidation; do not confuse that short window with TTL expiry.
        await Eventually.SucceedsAsync(async () => await BrowseCountAsync(cachedClient) == baseline + 2_000, _ct, TimeSpan.FromSeconds(5));
        Assert.Equal(1, await BulkJobTestData.ScalarAsync(factory,
            "SELECT count(*) FROM outbox_messages WHERE payload->>'jobId' = @jobId AND dispatched_at IS NOT NULL", _ct,
            ("jobId", accepted.JobId.ToString())));
    }

    [Fact]
    public async Task Duplicate_publication_and_redelivery_after_commit_never_duplicate_products_when_redis_is_unavailable()
    {
        var (client, categoryId) = await ArrangeAsync();
        var unavailable = redis.Settings(Guid.NewGuid().ToString("N"));
        unavailable["Redis:Password"] = "not-the-generated-password";
        await using var worker = await StartWorkerAsync(unavailable);
        var accepted = await BulkJobTestData.SubmitAcceptedAsync(client, 300, [categoryId], _ct);
        await BulkJobTestData.WaitForStatusAsync(client, accepted.JobId, BulkGenerationJobStatus.Completed, _ct);

        // 1. The outbox publishes the same message again (e.g. the dispatcher died after the broker's confirmation).
        await BulkJobTestData.ExecuteAsync(factory,
            "UPDATE outbox_messages SET dispatched_at = NULL, next_attempt_at = now() WHERE payload->>'jobId' = @jobId", _ct,
            ("jobId", accepted.JobId.ToString()));
        // 2. The identical message is delivered again (e.g. the worker died after commit but before the ack).
        await using (var connection = await rabbit.ConnectAsync())
        await using (var channel = await connection.CreateChannelAsync(cancellationToken: _ct))
        {
            var body = Encoding.UTF8.GetBytes(BulkGenerationRequestedMessage.Create(accepted.JobId, null, DateTimeOffset.UtcNow).Serialize());
            await channel.BasicPublishAsync(RabbitMqTopology.CommandsExchange, RabbitMqTopology.RoutingKey, body, _ct);
        }

        // Barrier: one consumer, prefetch 1, FIFO queue. Once a job submitted afterwards completes, the duplicates
        // ahead of it in the queue have been handled.
        var barrier = await BulkJobTestData.SubmitAcceptedAsync(client, 1, [categoryId], _ct);
        await BulkJobTestData.WaitForStatusAsync(client, barrier.JobId, BulkGenerationJobStatus.Completed, _ct);

        var job = await BulkJobTestData.WaitForStatusAsync(client, accepted.JobId, BulkGenerationJobStatus.Completed, _ct);
        Assert.Equal(1, job.AttemptCount);
        Assert.Equal(301, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));
        Assert.Equal(1, await BulkJobTestData.ScalarAsync(factory,
            "SELECT count(*) FROM outbox_messages WHERE payload->>'jobId' = @jobId AND dispatched_at IS NOT NULL AND attempt_count = 2", _ct,
            ("jobId", accepted.JobId.ToString())));
    }

    [Fact]
    public async Task Concurrent_processing_of_the_same_job_inserts_its_products_once()
    {
        var (client, categoryId) = await ArrangeAsync();
        var accepted = await BulkJobTestData.SubmitAcceptedAsync(client, 200, [categoryId], _ct);

        BulkGenerationProcessingResult first;
        BulkGenerationProcessingResult second;
        await using (var bulkLock = await BulkJobTestData.HoldBulkWriteLockAsync(factory, _ct))
        {
            // The first attempt claims the job and then waits for the bulk write lock, holding the job lock meanwhile.
            await using var firstScope = factory.Services.CreateAsyncScope();
            var firstAttempt = Task.Run(() => firstScope.ServiceProvider.GetRequiredService<BulkGenerationJobProcessor>()
                .ProcessAsync(accepted.JobId, correlationId: null, _ct), _ct);
            await BulkJobTestData.WaitForStatusAsync(client, accepted.JobId, BulkGenerationJobStatus.Processing, _ct);

            await using var secondScope = factory.Services.CreateAsyncScope();
            second = await secondScope.ServiceProvider.GetRequiredService<BulkGenerationJobProcessor>().ProcessAsync(accepted.JobId, correlationId: null, _ct);

            await bulkLock.DisposeAsync();
            first = await firstAttempt;
        }

        Assert.Equal(BulkGenerationOutcome.InProgressElsewhere, second.Outcome);
        Assert.Equal(BulkGenerationOutcome.Completed, first.Outcome);
        Assert.Equal(200, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));
    }

    [Fact]
    public async Task Exhausted_retries_fail_the_job_and_dead_letter_the_message()
    {
        var (client, categoryId) = await ArrangeAsync();
        await using var worker = await StartWorkerAsync(new Dictionary<string, string?> { ["BulkGenerationJobs:MaxRetryAttempts"] = "1" });
        await using var bulkLock = await BulkJobTestData.HoldBulkWriteLockAsync(factory, _ct);

        var accepted = await BulkJobTestData.SubmitAcceptedAsync(client, 100, [categoryId], _ct);
        var failed = await BulkJobTestData.WaitForStatusAsync(client, accepted.JobId, BulkGenerationJobStatus.Failed, _ct);

        Assert.Equal(2, failed.AttemptCount);
        Assert.Equal("Another bulk generation held the product write lock for too long.", failed.FailureReason);
        Assert.NotNull(failed.CompletedAt);
        Assert.Equal(0, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));
        var headers = await rabbit.WaitForDeadLetterAsync(await OutboxMessageIdAsync(accepted.JobId, scheduledRetry: true), _ct);
        Assert.Equal(failed.FailureReason, Encoding.UTF8.GetString((byte[])headers[BulkGenerationConsumerService.FailureReasonHeader]!));
    }

    [Fact]
    public async Task Invalid_parameters_fail_permanently_without_retries()
    {
        var (_, categoryId) = await ArrangeAsync();
        var missingCategory = int.MaxValue - 7;
        var ownerId = (int)await BulkJobTestData.ScalarAsync(factory,
            "SELECT user_id FROM users WHERE username = @username", _ct, ("username", ApiFactory.Username));
        Guid jobId;
        OutboxEnvelope envelope;

        // A job whose category no longer exists (written directly; the API would reject it at submission).
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var now = DateTimeOffset.UtcNow;
            var job = BulkGenerationJob.Create(Guid.CreateVersion7(), ownerId, 10, [categoryId, missingCategory], 1, null, new string('0', 64), now);
            var message = BulkGenerationRequestedMessage.Create(job.Id, "invalid-params", now);
            envelope = new OutboxEnvelope(message.MessageId, message.MessageType, message.Serialize(), message.CorrelationId, now);
            scope.ServiceProvider.GetRequiredService<IBulkGenerationJobRepository>().Add(job);
            scope.ServiceProvider.GetRequiredService<IOutbox>().Add(envelope);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(_ct);
            jobId = job.Id;
        }

        await using var worker = await StartWorkerAsync();
        var headers = await rabbit.WaitForDeadLetterAsync(envelope.MessageId.ToString(), _ct);

        await using var readScope = factory.Services.CreateAsyncScope();
        var stored = await readScope.ServiceProvider.GetRequiredService<AsisyaDbContext>().BulkGenerationJobs.FindAsync([jobId], _ct);
        Assert.Equal(BulkGenerationJobStatus.Failed, stored!.Status);
        Assert.Equal(1, stored.AttemptCount);
        Assert.Equal($"Invalid generation parameters: Categories not found: {missingCategory}.", stored.FailureReason);
        Assert.Equal(stored.FailureReason, Encoding.UTF8.GetString((byte[])headers[BulkGenerationConsumerService.FailureReasonHeader]!));
        Assert.Equal(0, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));
    }

    [Fact]
    public async Task Malformed_messages_are_dead_lettered_without_creating_jobs()
    {
        await IsolateAsync();
        var jobsBefore = await BulkJobTestData.ScalarAsync(factory, "SELECT count(*) FROM bulk_generation_jobs", _ct);
        await using var worker = await StartWorkerAsync();
        var messageId = Guid.NewGuid().ToString();

        await using (var connection = await rabbit.ConnectAsync())
        await using (var channel = await connection.CreateChannelAsync(cancellationToken: _ct))
        {
            var properties = new BasicProperties { MessageId = messageId, Persistent = true };
            await channel.BasicPublishAsync(RabbitMqTopology.CommandsExchange, RabbitMqTopology.RoutingKey, mandatory: true, properties,
                Encoding.UTF8.GetBytes("""{"messageType":"catalog.products.bulk-generation.requested","schemaVersion":99}"""), _ct);
        }

        var headers = await rabbit.WaitForDeadLetterAsync(messageId, _ct);

        Assert.StartsWith("Invalid message: Unsupported schema version 99.",
            Encoding.UTF8.GetString((byte[])headers[BulkGenerationConsumerService.FailureReasonHeader]!), StringComparison.Ordinal);
        Assert.Equal(jobsBefore, await BulkJobTestData.ScalarAsync(factory, "SELECT count(*) FROM bulk_generation_jobs", _ct));
    }

    [Fact]
    public async Task Products_and_job_completion_commit_atomically()
    {
        var (client, categoryId) = await ArrangeAsync();
        // Fail exactly the "Completed" transition, which runs after the COPY in the same transaction.
        await BulkJobTestData.ExecuteAsync(factory, """
            CREATE FUNCTION test_reject_completion() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW.status = 'Completed' THEN RAISE EXCEPTION 'completion rejected'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER test_reject_completion BEFORE UPDATE ON bulk_generation_jobs FOR EACH ROW EXECUTE FUNCTION test_reject_completion();
            """, _ct);
        Guid jobId;
        await using var worker = await StartWorkerAsync();
        try
        {
            jobId = (await BulkJobTestData.SubmitAcceptedAsync(client, 500, [categoryId], _ct)).JobId;
            var retrying = await BulkJobTestData.WaitForStatusAsync(client, jobId, BulkGenerationJobStatus.Retrying, _ct);

            Assert.Equal(0, retrying.InsertedCount);
            Assert.Equal(0, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));
        }
        finally
        {
            await BulkJobTestData.ExecuteAsync(factory,
                "DROP TRIGGER test_reject_completion ON bulk_generation_jobs; DROP FUNCTION test_reject_completion();", _ct);
        }

        var completed = await BulkJobTestData.WaitForStatusAsync(client, jobId, BulkGenerationJobStatus.Completed, _ct);
        Assert.True(completed.AttemptCount >= 2);
        Assert.Equal(500, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));
    }

    [Fact]
    public async Task A_worker_stopped_mid_job_rolls_back_and_another_worker_reclaims_the_job()
    {
        var (client, categoryId) = await ArrangeAsync();
        var overrides = new Dictionary<string, string?>
        {
            ["BulkGenerationJobs:ProductLockWaitSeconds"] = "60",
            ["Worker:ShutdownTimeoutSeconds"] = "1",
        };
        Guid jobId;
        await using (var bulkLock = await BulkJobTestData.HoldBulkWriteLockAsync(factory, _ct))
        {
            var firstWorker = await StartWorkerAsync(overrides);
            jobId = (await BulkJobTestData.SubmitAcceptedAsync(client, 400, [categoryId], _ct)).JobId;
            await BulkJobTestData.WaitForStatusAsync(client, jobId, BulkGenerationJobStatus.Processing, _ct);

            // Interrupted before commit: the in-flight attempt is cancelled, its transaction rolls back, the message
            // stays unacknowledged and the job is left Processing (abandoned).
            await firstWorker.DisposeAsync();

            var abandoned = await BulkJobTestData.WaitForStatusAsync(client, jobId, BulkGenerationJobStatus.Processing, _ct);
            Assert.Equal(1, abandoned.AttemptCount);
            Assert.Equal(0, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));
        }

        await using var secondWorker = await StartWorkerAsync();
        var completed = await BulkJobTestData.WaitForStatusAsync(client, jobId, BulkGenerationJobStatus.Completed, _ct);

        Assert.Equal(2, completed.AttemptCount);
        Assert.Equal(400, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));
    }

    [Theory]
    [InlineData(BulkGenerationJobStatus.Retrying, 3, BulkGenerationJobStatus.Completed, 4)]
    [InlineData(BulkGenerationJobStatus.Processing, 2, BulkGenerationJobStatus.Failed, 2)]
    public async Task A_dead_lettered_nonterminal_job_recovers_when_stale_and_unlocked(
        BulkGenerationJobStatus previousStatus, int previousAttempts, BulkGenerationJobStatus expectedStatus, int expectedAttempts)
    {
        var (client, categoryId) = await ArrangeAsync();
        var accepted = await BulkJobTestData.SubmitAcceptedAsync(client, 25, [categoryId], _ct);
        var jobId = accepted.JobId;
        var jobKey = jobId.ToString();
        var originalMessageId = await OutboxMessageIdAsync(jobId);
        var overrides = new Dictionary<string, string?>
        {
            ["BulkGenerationJobs:MaxRetryAttempts"] = previousStatus == BulkGenerationJobStatus.Retrying ? "3" : "1",
        };

        await using var previousSession = factory.Services.CreateAsyncScope();
        var locks = previousSession.ServiceProvider.GetRequiredService<IBulkGenerationJobLockProvider>();
        await using var jobLock = await locks.TryAcquireAsync(jobId, _ct);
        Assert.NotNull(jobLock);
        await BulkJobTestData.ExecuteAsync(factory, """
            UPDATE bulk_generation_jobs SET status = @status, attempt_count = @attempts,
                started_at = CASE WHEN @attempts > 0 THEN created_at END,
                failure_reason = CASE WHEN @status = 'Retrying' THEN 'Temporary database or network error.' END,
                updated_at = now() - interval '3 minutes'
            WHERE job_id = @id
            """, _ct, ("status", previousStatus.ToString()), ("attempts", previousAttempts), ("id", jobId));

        await using var firstWorker = await StartWorkerAsync(overrides);
        await using var secondWorker = await StartWorkerAsync(overrides);
        var headers = await rabbit.WaitForDeadLetterAsync(originalMessageId, _ct);
        Assert.Equal("The job is locked by another worker session. Retries exhausted.",
            Encoding.UTF8.GetString((byte[])headers[BulkGenerationConsumerService.FailureReasonHeader]!));

        var firstRecovery = firstWorker.Services.GetServices<IHostedService>().OfType<BulkGenerationRecoveryService>().Single();
        var secondRecovery = secondWorker.Services.GetServices<IHostedService>().OfType<BulkGenerationRecoveryService>().Single();
        // Drive recovery without waiting for the background scan's five-minute grace period.
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-2);
        await Task.WhenAll(firstRecovery.ReconcileAsync(cutoff, _ct), secondRecovery.ReconcileAsync(cutoff, _ct));
        var stillLocked = await BulkJobTestData.WaitForStatusAsync(client, jobId, previousStatus, _ct);
        Assert.Equal(previousAttempts, stillLocked.AttemptCount);
        Assert.Equal(0, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));
        Assert.Equal(1, await CountMessagesAsync());

        await jobLock.DisposeAsync();
        await firstRecovery.ReconcileAsync(cutoff.AddMinutes(-3), _ct);
        Assert.Equal(1, await CountMessagesAsync());

        await Task.WhenAll(firstRecovery.ReconcileAsync(cutoff, _ct), secondRecovery.ReconcileAsync(cutoff, _ct));
        var recovered = await BulkJobTestData.WaitForStatusAsync(client, jobId, expectedStatus, _ct);
        Assert.Equal(expectedAttempts, recovered.AttemptCount);
        var inserted = expectedStatus == BulkGenerationJobStatus.Completed ? 25 : 0;
        Assert.Equal(inserted, recovered.InsertedCount);
        Assert.Equal(2, await CountMessagesAsync());

        if (expectedStatus == BulkGenerationJobStatus.Failed)
        {
            Assert.Equal("Processing was interrupted repeatedly; the retry budget is exhausted.", recovered.FailureReason);
            var recoveryMessageId = await OutboxMessageIdAsync(jobId, originalMessageId);
            var failedHeaders = await rabbit.WaitForDeadLetterAsync(recoveryMessageId, _ct);
            Assert.Equal(recovered.FailureReason,
                Encoding.UTF8.GetString((byte[])failedHeaders[BulkGenerationConsumerService.FailureReasonHeader]!));
        }

        // Replay the original delivery after recovery. Leave one consumer so a later job acts as a FIFO barrier.
        await secondWorker.StopAsync();
        await using (var connection = await rabbit.ConnectAsync())
        await using (var channel = await connection.CreateChannelAsync(cancellationToken: _ct))
        {
            var body = Encoding.UTF8.GetBytes(BulkGenerationRequestedMessage.Create(jobId, null, DateTimeOffset.UtcNow).Serialize());
            await channel.BasicPublishAsync(RabbitMqTopology.CommandsExchange, RabbitMqTopology.RoutingKey, body, _ct);
        }

        var barrier = await BulkJobTestData.SubmitAcceptedAsync(client, 1, [categoryId], _ct);
        await BulkJobTestData.WaitForStatusAsync(client, barrier.JobId, BulkGenerationJobStatus.Completed, _ct);
        Assert.Equal(inserted + 1, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));
        Assert.Equal(expectedAttempts, (await BulkJobTestData.WaitForStatusAsync(client, jobId, expectedStatus, _ct)).AttemptCount);

        Task<long> CountMessagesAsync() => BulkJobTestData.ScalarAsync(factory,
            "SELECT count(*) FROM outbox_messages WHERE payload->>'jobId' = @jobId", _ct, ("jobId", jobKey));
    }

    [Fact]
    public async Task The_worker_resubscribes_after_the_broker_cancels_its_consumer()
    {
        var (client, categoryId) = await ArrangeAsync();
        using var catalog = client;
        await using var worker = await StartWorkerAsync();
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync(cancellationToken: _ct);
        await Eventually.SucceedsAsync(async () => await channel.ConsumerCountAsync(RabbitMqTopology.Queue, _ct) == 1, _ct);

        // The disposable broker's quorum queue does not support conditional deletion.
        await channel.QueueDeleteAsync(RabbitMqTopology.Queue, cancellationToken: _ct);

        // Wait for the recovered subscription before publishing so the transiently missing binding is not involved.
        await Eventually.SucceedsAsync(async () =>
        {
            await using var probe = await connection.CreateChannelAsync(cancellationToken: _ct);
            try
            {
                return await probe.ConsumerCountAsync(RabbitMqTopology.Queue, _ct) == 1;
            }
            catch (RabbitMQ.Client.Exceptions.OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode == 404)
            {
                return false;
            }
        }, _ct);
        var accepted = await BulkJobTestData.SubmitAcceptedAsync(catalog, 10, [categoryId], _ct);
        var completed = await BulkJobTestData.WaitForStatusAsync(catalog, accepted.JobId, BulkGenerationJobStatus.Completed, _ct);
        Assert.Equal(10, completed.InsertedCount);
    }

    [Fact]
    public async Task A_broker_outage_preserves_new_jobs_and_recorded_retries()
    {
        var (authenticated, categoryId) = await ArrangeAsync();
        using var client = authenticated;
        var newJobCategory = await TestData.CreateCategoryAsync(client);

        // Model a delivery already in the consumer's hands when the broker goes down.
        var accepted = await BulkJobTestData.SubmitAcceptedAsync(client, 100, [categoryId], _ct);
        var jobId = accepted.JobId;
        var jobKey = jobId.ToString();
        await BulkJobTestData.ExecuteAsync(factory,
            "UPDATE outbox_messages SET dispatched_at = now() WHERE payload->>'jobId' = @jobId", _ct, ("jobId", jobKey));
        var message = BulkGenerationRequestedMessage.Create(jobId, "retry-outage", DateTimeOffset.UtcNow);
        var delivery = new IncomingDelivery(Encoding.UTF8.GetBytes(message.Serialize()), message.MessageId.ToString(), false, 0);

        var (broker, port) = RabbitMqFixture.CreateRestartableBroker();
        await using var _ = broker;
        await broker.StartAsync(_ct);
        await using var worker = await WorkerHost.StartAsync(factory.ConnectionString, broker.Hostname, port,
            new Dictionary<string, string?> { ["Worker:RetryDelaysSeconds:0"] = "3" });
        await broker.StopAsync(_ct);
        var handler = worker.Services.GetRequiredService<BulkGenerationMessageHandler>();

        using var submission = await BulkJobTestData.SubmitAsync(client, 150, [newJobCategory.CategoryId], cancellationToken: _ct);
        Assert.Equal(HttpStatusCode.Accepted, submission.StatusCode);
        var newJobId = (await submission.Content.ReadFromJsonAsync<BulkGenerationJobDto>(_ct))!.JobId;
        using var anonymous = factory.CreateClient();
        using var ready = await anonymous.GetAsync("/health/ready", _ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        await using (var bulkLock = await BulkJobTestData.HoldBulkWriteLockAsync(factory, _ct))
        {
            Assert.Equal(DeliveryAction.Ack, (await handler.HandleAsync(delivery, _ct)).Action);
            Assert.Equal(DeliveryAction.Ack, (await handler.HandleAsync(delivery with { Redelivered = true }, _ct)).Action);
            Assert.Equal(1, await BulkJobTestData.ScalarAsync(factory, """
                SELECT count(*)
                FROM bulk_generation_jobs j
                JOIN outbox_messages o ON o.payload->>'jobId' = j.job_id::text
                WHERE j.job_id::text = @jobId AND j.status = 'Retrying' AND j.attempt_count = 1
                    AND o.available_at = j.next_retry_at AND o.correlation_id = 'retry-outage'
                    AND o.available_at = o.occurred_at + interval '3 seconds' AND o.next_attempt_at = o.available_at
                """, _ct, ("jobId", jobKey)));
        }

        await Eventually.SucceedsAsync(async () => await BulkJobTestData.ScalarAsync(factory, """
            SELECT count(*) FROM (
                SELECT payload->>'jobId' FROM outbox_messages
                WHERE dispatched_at IS NULL AND attempt_count >= 1 AND last_error IS NOT NULL
                    AND ((payload->>'jobId' = @jobId AND available_at IS NOT NULL) OR payload->>'jobId' = @newJobId)
                GROUP BY payload->>'jobId' HAVING count(*) = 1
            ) failed_jobs
            """, _ct, ("jobId", jobKey), ("newJobId", newJobId.ToString())) == 2, _ct);
        var retrying = await BulkJobTestData.WaitForStatusAsync(client, jobId, BulkGenerationJobStatus.Retrying, _ct);
        Assert.Equal(1, retrying.AttemptCount);
        Assert.Equal(0, retrying.InsertedCount);
        Assert.Equal("Another bulk generation held the product write lock for too long.", retrying.FailureReason);

        await broker.StartAsync(_ct);
        var completed = await BulkJobTestData.WaitForStatusAsync(client, jobId, BulkGenerationJobStatus.Completed, _ct, TimeSpan.FromSeconds(90));
        Assert.Equal(2, completed.AttemptCount);
        Assert.Null(completed.FailureReason);
        Assert.Equal(100, await BulkJobTestData.CountProductsAsync(factory, categoryId, _ct));

        var newJob = await BulkJobTestData.WaitForStatusAsync(client, newJobId, BulkGenerationJobStatus.Completed, _ct, TimeSpan.FromSeconds(90));
        Assert.Equal(150, newJob.InsertedCount);
        Assert.Equal(150, await BulkJobTestData.CountProductsAsync(factory, newJobCategory.CategoryId, _ct));
    }

    private async Task<int> BrowseCountAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<PagedResult<ProductListItemDto>>("/Products/", _ct))!.TotalCount;

    /// <summary>
    /// Test hygiene for the shared database and broker: other test classes leave accepted jobs whose messages were never
    /// dispatched (no worker was running). Mark them dispatched and empty the work and retry queues, so each workflow
    /// test only processes its own jobs and its timing does not depend on test order.
    /// </summary>
    private async Task IsolateAsync()
    {
        _ = factory.Services; // starts the API host, which applies the migrations
        await BulkJobTestData.ExecuteAsync(factory, "UPDATE outbox_messages SET dispatched_at = now() WHERE dispatched_at IS NULL", _ct);
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync(cancellationToken: _ct);
        await RabbitMqTopology.DeclareAsync(channel, [1], _ct);
        await channel.QueuePurgeAsync(RabbitMqTopology.Queue, _ct);
        await channel.QueuePurgeAsync(RabbitMqTopology.RetryQueue(1), _ct);
    }

    private async Task<string> OutboxMessageIdAsync(Guid jobId, string? exceptMessageId = null, bool scheduledRetry = false)
    {
        await using var connection = new Npgsql.NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(_ct);
        await using var command = new Npgsql.NpgsqlCommand(
            """
            SELECT message_id FROM outbox_messages
            WHERE payload->>'jobId' = @jobId AND message_id::text <> @except AND (available_at IS NOT NULL) = @scheduledRetry
            """, connection);
        command.Parameters.AddWithValue("jobId", jobId.ToString());
        command.Parameters.AddWithValue("except", exceptMessageId ?? string.Empty);
        command.Parameters.AddWithValue("scheduledRetry", scheduledRetry);
        return ((Guid)(await command.ExecuteScalarAsync(_ct))!).ToString();
    }
}
