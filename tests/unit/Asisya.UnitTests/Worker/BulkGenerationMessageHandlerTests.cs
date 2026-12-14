using System.Data.Common;
using System.Text;
using Asisya.Application.Abstractions;
using Asisya.Application.Categories;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Domain.Products;
using Asisya.Worker.Consumers;
using Asisya.Worker.DependencyInjection;
using Asisya.Worker.HostedServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using RabbitMQ.Client;

namespace Asisya.UnitTests.Worker;

public sealed class BulkGenerationMessageHandlerTests : IDisposable
{
    private const int MaxRetryAttempts = 3;
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);
    private readonly IBulkGenerationJobLockProvider _locks = Substitute.For<IBulkGenerationJobLockProvider>();
    private readonly IBulkGenerationJobRepository _jobs = Substitute.For<IBulkGenerationJobRepository>();
    private readonly IProductBulkWriter _writer = Substitute.For<IProductBulkWriter>();
    private readonly BulkGenerationJob _job;
    private readonly ServiceProvider _services;
    private readonly BulkGenerationMessageHandler _handler;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public BulkGenerationMessageHandlerTests()
    {
        var clock = Substitute.For<TimeProvider>();
        clock.GetUtcNow().Returns(Now);
        _job = BulkGenerationJob.Create(Guid.CreateVersion7(Now), 1, 4, [1], 5, null, new string('f', 64), Now);
        _locks.TryAcquireAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(Substitute.For<IAsyncDisposable>());
        _jobs.FindAsync(_job.Id, Arg.Any<CancellationToken>()).Returns(_job);
        var categories = Substitute.For<ICategoryRepository>();
        categories.GetReferencesAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns([new CategoryReference(1, "CLOUD")]);
        var jobOptions = Options.Create(new BulkGenerationJobOptions { MaxRetryAttempts = MaxRetryAttempts });

        var services = new ServiceCollection();
        services.AddScoped(_ => new BulkGenerationJobProcessor(_locks, _jobs, categories, _writer, Substitute.For<IOutbox>(),
            Substitute.For<IUnitOfWork>(), Options.Create(new BulkGenerationOptions()), jobOptions,
            Options.Create(new BulkGenerationRetryOptions()), Substitute.For<ICatalogCache>(), clock,
            NullLogger<BulkGenerationJobProcessor>.Instance));
        _services = services.BuildServiceProvider();
        _handler = new BulkGenerationMessageHandler(_services.GetRequiredService<IServiceScopeFactory>(),
            jobOptions, NullLogger<BulkGenerationMessageHandler>.Instance);
    }

    public void Dispose() => _services.Dispose();

    private IncomingDelivery Delivery(int retryCount = 0, Guid? jobId = null) => new(
        Encoding.UTF8.GetBytes(BulkGenerationRequestedMessage.Create(jobId ?? _job.Id, "corr", Now).Serialize()),
        "message-id", Redelivered: false, retryCount);

    [Fact]
    public async Task Malformed_messages_go_to_the_dead_letter_queue_without_touching_any_job()
    {
        var oversized = new byte[BulkGenerationRequestedMessage.MaxBodyBytes + 1];
        var invalid = await _handler.HandleAsync(new IncomingDelivery("{oops"u8.ToArray(), null, false, 0), _ct);
        var tooLarge = await _handler.HandleAsync(new IncomingDelivery(oversized, null, false, 0), _ct);

        Assert.Equal(DeliveryAction.DeadLetter, invalid.Action);
        Assert.StartsWith("Invalid message:", invalid.Reason, StringComparison.Ordinal);
        Assert.Equal(DeliveryAction.DeadLetter, tooLarge.Action);
        Assert.Contains("body exceeds", tooLarge.Reason, StringComparison.Ordinal);
        await _locks.DidNotReceiveWithAnyArgs().TryAcquireAsync(default, _ct);
    }

    [Fact]
    public async Task A_message_with_an_extra_field_and_its_redelivery_are_acknowledged_without_duplicate_inserts()
    {
        _writer.InsertAsync(Arg.Any<IEnumerable<Product>>(), Arg.Any<TimeSpan>(), Arg.Any<Func<long, CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await call.Arg<Func<long, CancellationToken, Task>>()(4, CancellationToken.None);
                return 4L;
            });

        var delivery = Delivery();
        var extended = Encoding.UTF8.GetString(delivery.Body.Span).Insert(1, "\"priority\":\"high\",");
        delivery = delivery with { Body = Encoding.UTF8.GetBytes(extended) };

        Assert.Equal(DeliveryAction.Ack, (await _handler.HandleAsync(delivery, _ct)).Action);
        Assert.Equal(BulkGenerationJobStatus.Completed, _job.Status);
        Assert.Equal(4, _job.InsertedCount);
        Assert.Equal(DeliveryAction.Ack, (await _handler.HandleAsync(delivery with { Redelivered = true }, _ct)).Action);
        await _writer.ReceivedWithAnyArgs(1).InsertAsync(default!, default, default!, _ct);
    }

    [Fact]
    public async Task Unknown_jobs_are_dead_lettered()
    {
        var decision = await _handler.HandleAsync(Delivery(jobId: Guid.CreateVersion7()), _ct);

        Assert.Equal(DeliveryAction.DeadLetter, decision.Action);
    }

    [Fact]
    public async Task A_recorded_retry_and_an_early_redelivery_are_acknowledged_despite_the_delivery_retry_count()
    {
        _writer.InsertAsync(Arg.Any<IEnumerable<Product>>(), Arg.Any<TimeSpan>(), Arg.Any<Func<long, CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException());

        var delivery = Delivery(retryCount: 99);
        Assert.Equal(DeliveryAction.Ack, (await _handler.HandleAsync(delivery, _ct)).Action);
        Assert.Equal(DeliveryAction.Ack, (await _handler.HandleAsync(delivery with { Redelivered = true }, _ct)).Action);
        Assert.Equal(BulkGenerationJobStatus.Retrying, _job.Status);
        Assert.Equal(1, _job.AttemptCount);
    }

    [Theory]
    [InlineData(-1, true, 1)]
    [InlineData((long)MaxRetryAttempts - 1, true, MaxRetryAttempts)]
    [InlineData("3", false, 0)]
    public async Task Unrecorded_failures_follow_the_retry_budget_from_the_delivery_header(
        object header, bool retried, int expectedRetryNumber)
    {
        _locks.TryAcquireAsync(_job.Id, Arg.Any<CancellationToken>()).ThrowsAsync(new TestDbException());
        var properties = new BasicProperties
        {
            Headers = new Dictionary<string, object?>
            {
                [BulkGenerationConsumerService.RetryCountHeader] = header is string text ? Encoding.UTF8.GetBytes(text) : header,
            },
        };

        var decision = await _handler.HandleAsync(Delivery(BulkGenerationConsumerService.ReadRetryCount(properties)), _ct);

        Assert.Equal(retried ? DeliveryAction.Retry : DeliveryAction.DeadLetter, decision.Action);
        Assert.Equal(expectedRetryNumber, decision.RetryNumber);
        Assert.DoesNotContain("connection refused", decision.Reason, StringComparison.Ordinal);
        Assert.Equal(BulkGenerationJobStatus.Pending, _job.Status);
    }

    [Fact]
    public async Task A_job_locked_elsewhere_is_retried_later_instead_of_being_dropped()
    {
        _locks.TryAcquireAsync(_job.Id, Arg.Any<CancellationToken>()).Returns((IAsyncDisposable?)null);

        var decision = await _handler.HandleAsync(Delivery(), _ct);

        Assert.Equal(DeliveryAction.Retry, decision.Action);
        Assert.Equal(BulkGenerationJobStatus.Pending, _job.Status);
    }

    [Theory]
    [InlineData(null, new[] { 5, 30, 120 })]
    [InlineData(new[] { 1, 2 }, new[] { 1, 2 })]
    public void Retry_delays_use_the_configured_schedule_or_defaults_and_repeat_the_last_value(
        int[]? configured, int[] expected)
    {
        var configuration = new ConfigurationManager();
        configured ??= [];
        for (var index = 0; index < configured.Length; index++)
        {
            configuration[$"Worker:RetryDelaysSeconds:{index}"] = configured[index].ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        }

        using var services = new ServiceCollection().AddCatalogWorker(configuration).BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<BulkGenerationRetryOptions>>().Value;

        Assert.Equal(expected, options.RetryDelaysSeconds);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(TimeSpan.FromSeconds(expected[index]), options.Delay(index + 1));
        }
        Assert.Equal(TimeSpan.FromSeconds(expected[^1]), options.Delay(7));
    }

    private sealed class TestDbException() : DbException("connection refused");
}
