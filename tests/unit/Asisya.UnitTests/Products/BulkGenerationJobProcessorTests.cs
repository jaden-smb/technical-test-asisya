using Asisya.Application.Abstractions;
using Asisya.Application.Categories;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Domain.Common;
using Asisya.Domain.Products;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Asisya.UnitTests.Products;

public sealed class BulkGenerationJobProcessorTests
{
    private readonly IBulkGenerationJobLockProvider _locks = Substitute.For<IBulkGenerationJobLockProvider>();
    private readonly IBulkGenerationJobRepository _jobs = Substitute.For<IBulkGenerationJobRepository>();
    private readonly ICategoryRepository _categories = Substitute.For<ICategoryRepository>();
    private readonly IProductBulkWriter _writer = Substitute.For<IProductBulkWriter>();
    private readonly IOutbox _outbox = Substitute.For<IOutbox>();
    private DateTimeOffset _now = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);
    private readonly BulkGenerationJobProcessor _processor;
    private readonly BulkGenerationJob _job;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public BulkGenerationJobProcessorTests()
    {
        _job = BulkGenerationJob.Create(Guid.CreateVersion7(_now), 1, 30, [1, 2], 5, null, new string('f', 64), _now);
        _locks.TryAcquireAsync(_job.Id, Arg.Any<CancellationToken>()).Returns(Substitute.For<IAsyncDisposable>());
        _jobs.FindAsync(_job.Id, Arg.Any<CancellationToken>()).Returns(_job);
        _categories.GetReferencesAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns([new CategoryReference(1, "SERVIDORES"), new CategoryReference(2, "CLOUD")]);
        var clock = Substitute.For<TimeProvider>();
        clock.GetUtcNow().Returns(_ => _now);
        _processor = new BulkGenerationJobProcessor(_locks, _jobs, _categories, _writer, _outbox, Substitute.For<IUnitOfWork>(),
            Options.Create(new BulkGenerationOptions()), Options.Create(new BulkGenerationJobOptions { MaxRetryAttempts = 2 }),
            Options.Create(new BulkGenerationRetryOptions()), Substitute.For<ICatalogCache>(), clock,
            NullLogger<BulkGenerationJobProcessor>.Instance);
    }

    private Task<BulkGenerationProcessingResult> ProcessAsync() => _processor.ProcessAsync(_job.Id, "corr", _ct);

    private void WriterThrows(Exception exception) =>
        _writer.InsertAsync(Arg.Any<IEnumerable<Product>>(), Arg.Any<TimeSpan>(), Arg.Any<Func<long, CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(exception);

    [Fact]
    public async Task Transient_failures_schedule_a_retry_until_the_budget_is_exhausted()
    {
        WriterThrows(new TimeoutException("Host=db;Password=secret"));
        var messages = new List<OutboxEnvelope>();
        _outbox.Add(Arg.Do<OutboxEnvelope>(messages.Add));

        var first = await ProcessAsync();
        var firstDueAt = _now.AddSeconds(5);
        Assert.Equal(firstDueAt, _job.NextRetryAt);

        _now = firstDueAt.AddTicks(-1);
        var redelivered = await ProcessAsync();
        Assert.Equal(BulkGenerationOutcome.RetryNotDue, redelivered.Outcome);
        Assert.Equal(1, _job.AttemptCount);
        Assert.Equal(firstDueAt, _job.NextRetryAt);

        _now = firstDueAt;
        var second = await ProcessAsync();
        var secondDueAt = _now.AddSeconds(30);
        Assert.Equal(secondDueAt, _job.NextRetryAt);

        _now = secondDueAt;
        var third = await ProcessAsync();

        Assert.Equal([BulkGenerationOutcome.RetryScheduled, BulkGenerationOutcome.RetryScheduled, BulkGenerationOutcome.Failed],
            [first.Outcome, second.Outcome, third.Outcome]);
        Assert.Equal(3, _job.AttemptCount);
        Assert.Equal(BulkGenerationJobStatus.Failed, _job.Status);
        Assert.Null(_job.NextRetryAt);
        Assert.Equal(new DateTimeOffset?[] { firstDueAt, secondDueAt }, messages.Select(message => message.AvailableAt));
        Assert.All(messages, message => Assert.Equal("corr", message.CorrelationId));
        Assert.Equal("Temporary database or network error.", _job.FailureReason);
    }

    [Fact]
    public async Task Domain_failures_are_terminal_and_not_requeued()
    {
        WriterThrows(new DomainException(nameof(Product.Name), "Name is required."));

        var result = await ProcessAsync();

        Assert.Equal(BulkGenerationOutcome.Failed, result.Outcome);
        Assert.Equal(BulkGenerationJobStatus.Failed, _job.Status);
        Assert.Equal(1, _job.AttemptCount);
        Assert.Equal("Invalid generation parameters: Name is required.", _job.FailureReason);
        _outbox.DidNotReceive().Add(Arg.Any<OutboxEnvelope>());
    }

    [Fact]
    public async Task An_ambiguous_commit_is_resolved_by_the_reloaded_job_state()
    {
        WriterThrows(new IOException("connection reset"));
        _jobs.ReloadAsync(_job, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _job.Complete(_job.RequestedCount, _now);
            return Task.CompletedTask;
        });

        var result = await ProcessAsync();

        Assert.Equal(BulkGenerationOutcome.Completed, result.Outcome);
        Assert.Equal(BulkGenerationJobStatus.Completed, _job.Status);
        Assert.Equal(30, _job.InsertedCount);
        _outbox.DidNotReceive().Add(Arg.Any<OutboxEnvelope>());
    }
}
