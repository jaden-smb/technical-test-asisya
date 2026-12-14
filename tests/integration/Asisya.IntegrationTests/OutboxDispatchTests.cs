using System.Net;
using System.Net.Sockets;
using Asisya.Application.Abstractions;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Infrastructure.Outbox;
using Asisya.IntegrationTests.Infrastructure;
using Asisya.Worker.Configuration;
using Asisya.Worker.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Asisya.IntegrationTests;

public sealed class OutboxDispatchTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task An_expired_claim_cannot_change_the_new_owners_lease_or_backoff()
    {
        await using var firstScope = factory.Services.CreateAsyncScope();
        await using var secondScope = factory.Services.CreateAsyncScope();
        var firstStore = firstScope.ServiceProvider.GetRequiredService<OutboxStore>();
        var secondStore = secondScope.ServiceProvider.GetRequiredService<OutboxStore>();
        var id = await AddMessageAsync(firstScope.ServiceProvider);
        try
        {
            var first = await ClaimAsync(firstStore, id);
            await ExpireAsync(id);
            var second = await ClaimAsync(secondStore, id);

            Assert.Equal(first.AttemptCount + 1, second.AttemptCount);
            Assert.False(await firstStore.TryRenewClaimAsync(first, Lease, _ct));
            Assert.False(await firstStore.MarkDispatchedAsync(first, _ct));
            Assert.False(await firstStore.MarkFailedAsync(first, TimeSpan.Zero, "stale failure", _ct));
            Assert.Equal(1, await BulkJobTestData.ScalarAsync(factory, """
                SELECT count(*) FROM outbox_messages WHERE message_id = @id AND locked_until > now()
                    AND dispatched_at IS NULL AND last_error IS NULL AND next_attempt_at = occurred_at
                """, _ct, ("id", id)));

            Assert.True(await secondStore.MarkFailedAsync(second, Lease, "new failure", _ct));
            Assert.False(await firstStore.MarkFailedAsync(first, TimeSpan.Zero, "stale failure", _ct));
            Assert.False(await secondStore.MarkDispatchedAsync(second, _ct));
            Assert.Equal(1, await BulkJobTestData.ScalarAsync(factory, """
                SELECT count(*) FROM outbox_messages WHERE message_id = @id AND locked_until IS NULL
                    AND dispatched_at IS NULL AND last_error = 'new failure' AND next_attempt_at > now()
                """, _ct, ("id", id)));
        }
        finally
        {
            await DeleteAsync(id);
        }
    }

    [Fact]
    public async Task A_batch_row_that_waited_past_its_lease_can_be_renewed_before_publish_if_not_reclaimed()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<OutboxStore>();
        var id = await AddMessageAsync(scope.ServiceProvider);
        try
        {
            var claim = await ClaimAsync(store, id);
            await ExpireAsync(id);

            Assert.True(await store.TryRenewClaimAsync(claim, Lease, _ct));
            Assert.Equal(1, await BulkJobTestData.ScalarAsync(factory, """
                SELECT count(*) FROM outbox_messages WHERE message_id = @id AND attempt_count = @attempt
                    AND locked_until > now() + interval '50 seconds'
                """, _ct, ("id", id), ("attempt", claim.AttemptCount)));
            Assert.True(await store.MarkDispatchedAsync(claim, _ct));
        }
        finally
        {
            await DeleteAsync(id);
        }
    }

    [Fact]
    public async Task The_publish_deadline_includes_connection_setup()
    {
        // Accept TCP handshakes but never answer the AMQP handshake.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var settings = Options.Create(new RabbitMqOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            PublishTimeoutSeconds = 1,
        });
        await using var publisher = new RabbitMqPublisher(new RabbitMqConnectionFactory(settings), settings,
            Options.Create(new BulkGenerationRetryOptions()), NullLogger<RabbitMqPublisher>.Instance);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<TimeoutException>(() => publisher.PublishAsync(
            RabbitMqTopology.CommandsExchange, RabbitMqTopology.RoutingKey, new BasicProperties(), ReadOnlyMemory<byte>.Empty, deadline.Token));
    }

    private async Task<Guid> AddMessageAsync(IServiceProvider services)
    {
        // The shared suite may leave pending messages. Put this one first without updating other tests' rows.
        var id = Guid.NewGuid();
        services.GetRequiredService<IOutbox>().Add(new OutboxEnvelope(id, BulkGenerationRequestedMessage.Type, "{}", null, DateTimeOffset.UnixEpoch));
        await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(_ct);
        return id;
    }

    private async Task<ClaimedOutboxMessage> ClaimAsync(OutboxStore store, Guid id)
    {
        var message = Assert.Single(await store.ClaimBatchAsync(1, Lease, _ct));
        Assert.Equal(id, message.MessageId);
        return message;
    }

    private Task ExpireAsync(Guid id) => BulkJobTestData.ExecuteAsync(factory,
        "UPDATE outbox_messages SET locked_until = now() - interval '1 second' WHERE message_id = @id", _ct, ("id", id));

    private Task DeleteAsync(Guid id) => BulkJobTestData.ExecuteAsync(factory,
        "DELETE FROM outbox_messages WHERE message_id = @id", _ct, ("id", id));
}
