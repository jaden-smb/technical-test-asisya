using System.Text.Json;
using Asisya.Application.Abstractions;
using Asisya.Application.Categories;
using Asisya.Application.Common;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Domain.Products;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Asisya.UnitTests.Products;

public sealed class BulkGenerationJobServiceTests
{
    private const int UserId = 7;
    private readonly IBulkGenerationJobRepository _jobs = Substitute.For<IBulkGenerationJobRepository>();
    private readonly ICategoryRepository _categories = Substitute.For<ICategoryRepository>();
    private readonly IOutbox _outbox = Substitute.For<IOutbox>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly BulkGenerationJobService _service;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public BulkGenerationJobServiceTests()
    {
        _categories.GetReferencesAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IReadOnlyCollection<int>>().Select(id => new CategoryReference(id, $"C{id}")).ToArray());
        _service = new BulkGenerationJobService(_jobs, _categories, _outbox, _unitOfWork,
            Options.Create(new BulkGenerationOptions { MaxProductsPerRequest = 1_000 }), TimeProvider.System,
            NullLogger<BulkGenerationJobService>.Instance);
    }

    [Fact]
    public async Task Equivalent_submissions_share_one_job_and_event_but_changes_conflict()
    {
        const string Key = "key-1";
        BulkGenerationJob? added = null;
        OutboxEnvelope? enqueued = null;
        _jobs.Add(Arg.Do<BulkGenerationJob>(job => added = job));
        _outbox.Add(Arg.Do<OutboxEnvelope>(message => enqueued = message));
        _jobs.FindByIdempotencyKeyAsync(UserId, Key, Arg.Any<CancellationToken>()).Returns(_ => added);

        var request = new GenerateProductsRequest(10, [2, 1], null);
        var submitted = await _service.SubmitAsync(UserId, request with { CategoryIds = [2, 1, 2] }, Key, "corr-1", _ct);

        Assert.False(submitted.Replayed);
        Assert.NotNull(added);
        Assert.NotNull(enqueued);
        Assert.Equal(BulkGenerationJobStatus.Pending, submitted.Job.Status);
        Assert.Equal([2, 1], added.CategoryIds);
        Assert.Equal(added.Seed, submitted.Job.Seed);
        Assert.Equal(UserId, added.RequestedByUserId);
        using var json = JsonDocument.Parse(enqueued.Payload);
        var message = json.RootElement;
        Assert.Equal(added.Id, message.GetProperty("jobId").GetGuid());
        Assert.Equal(enqueued.MessageId, message.GetProperty("messageId").GetGuid());
        Assert.NotEqual(Guid.Empty, enqueued.MessageId);
        Assert.Equal("corr-1", message.GetProperty("correlationId").GetString());
        Assert.Equal(added.CreatedAt, message.GetProperty("occurredAt").GetDateTimeOffset());
        Assert.Equal("catalog.products.bulk-generation.requested", enqueued.MessageType);
        Assert.Equal(enqueued.MessageType, message.GetProperty("messageType").GetString());
        Assert.Equal(1, message.GetProperty("schemaVersion").GetInt32());

        var replay = await _service.SubmitAsync(UserId, request, Key, null, _ct);
        Assert.True(replay.Replayed);
        Assert.Equal(added.Id, replay.Job.JobId);
        Assert.Equal(added.Seed, replay.Job.Seed);

        foreach (var changed in new[] { request with { Count = 11 }, request with { CategoryIds = [1, 2] }, request with { Seed = 0 } })
        {
            var ex = await Assert.ThrowsAsync<ConflictException>(() => _service.SubmitAsync(UserId, changed, Key, null, _ct));
            Assert.Equal(ConflictCodes.IdempotencyKeyReused, ex.Code);
        }

        _jobs.Received(1).Add(Arg.Any<BulkGenerationJob>());
        _outbox.Received(1).Add(Arg.Any<OutboxEnvelope>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Losing_a_concurrent_insert_with_the_same_key_returns_the_winner()
    {
        var winner = Job(BulkGenerationRequestValidator.Fingerprint(10, [1], 5));
        _jobs.FindByIdempotencyKeyAsync(UserId, "key-1", Arg.Any<CancellationToken>()).Returns(null, winner);
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .ThrowsAsync(new ConflictException(ConflictCodes.IdempotencyKeyTaken, "duplicate"));

        var submitted = await _service.SubmitAsync(UserId, new GenerateProductsRequest(10, [1], 5), "key-1", null, _ct);

        Assert.True(submitted.Replayed);
        Assert.Equal(winner.Id, submitted.Job.JobId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ключ")]
    public async Task Malformed_idempotency_keys_are_rejected_before_any_lookup(string key)
    {
        var ex = await Assert.ThrowsAsync<RequestValidationException>(() =>
            _service.SubmitAsync(UserId, new GenerateProductsRequest(10, [1], null), key, null, _ct));

        Assert.Contains("idempotencyKey", ex.Errors.Keys);
        await _jobs.DidNotReceive().FindByIdempotencyKeyAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    private static BulkGenerationJob Job(string fingerprint) =>
        BulkGenerationJob.Create(Guid.CreateVersion7(), UserId, 10, [1], 99, "key-1", fingerprint, TimeProvider.System.GetUtcNow());
}
