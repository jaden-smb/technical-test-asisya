using Asisya.Application.Abstractions;
using Asisya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Asisya.Infrastructure.Outbox;

internal sealed class EfOutbox(AsisyaDbContext db) : IOutbox
{
    public void Add(OutboxEnvelope message) => db.OutboxMessages.Add(new OutboxMessage
    {
        Id = message.MessageId,
        MessageType = message.MessageType,
        Payload = message.Payload,
        CorrelationId = message.CorrelationId,
        OccurredAt = message.OccurredAt,
        AvailableAt = message.AvailableAt,
        NextAttemptAt = message.AvailableAt ?? message.OccurredAt,
    });
}

public sealed record ClaimedOutboxMessage(
    Guid MessageId, string MessageType, string Payload, string? CorrelationId, DateTimeOffset OccurredAt, int AttemptCount);

public sealed record OutboxBacklog(long PendingCount, DateTimeOffset? OldestPendingAt);


public sealed class OutboxStore(AsisyaDbContext db)
{
    private const string ClaimSql = """
        UPDATE outbox_messages AS o
        SET locked_until = now() + @lease, attempt_count = o.attempt_count + 1
        FROM (
            SELECT message_id
            FROM outbox_messages
            WHERE dispatched_at IS NULL
              AND next_attempt_at <= now()
              AND (locked_until IS NULL OR locked_until < now())
            ORDER BY occurred_at, message_id
            LIMIT @batch_size
            FOR UPDATE SKIP LOCKED
        ) AS claimable
        WHERE o.message_id = claimable.message_id
        RETURNING o.message_id, o.message_type, o.payload::text, o.correlation_id, o.occurred_at, o.attempt_count
        """;

    private const string ClaimFilter =
        " WHERE message_id = @id AND attempt_count = @attempt AND dispatched_at IS NULL AND locked_until IS NOT NULL";

    public async Task<IReadOnlyList<ClaimedOutboxMessage>> ClaimBatchAsync(int batchSize, TimeSpan lease, CancellationToken cancellationToken)
    {
        await using var command = await CreateCommandAsync(ClaimSql, cancellationToken);
        command.Parameters.Add(new NpgsqlParameter("lease", NpgsqlDbType.Interval) { Value = lease });
        command.Parameters.Add(new NpgsqlParameter("batch_size", NpgsqlDbType.Integer) { Value = batchSize });

        var claimed = new List<ClaimedOutboxMessage>(batchSize);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                claimed.Add(new ClaimedOutboxMessage(
                    reader.GetGuid(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    await reader.IsDBNullAsync(3, cancellationToken) ? null : reader.GetString(3),
                    reader.GetFieldValue<DateTimeOffset>(4),
                    reader.GetInt32(5)));
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        claimed.Sort((a, b) => a.OccurredAt != b.OccurredAt ? a.OccurredAt.CompareTo(b.OccurredAt) : a.MessageId.CompareTo(b.MessageId));
        return claimed;
    }

    public Task<bool> TryRenewClaimAsync(ClaimedOutboxMessage claim, TimeSpan lease, CancellationToken cancellationToken) => UpdateClaimAsync(
        "UPDATE outbox_messages SET locked_until = greatest(locked_until, clock_timestamp() + @lease)" + ClaimFilter,
        claim, cancellationToken,
        new NpgsqlParameter("lease", NpgsqlDbType.Interval) { Value = lease });

    public Task<bool> MarkDispatchedAsync(ClaimedOutboxMessage claim, CancellationToken cancellationToken) => UpdateClaimAsync(
        "UPDATE outbox_messages SET dispatched_at = now(), locked_until = NULL, last_error = NULL" + ClaimFilter,
        claim, cancellationToken);

    public Task<bool> MarkFailedAsync(ClaimedOutboxMessage claim, TimeSpan retryDelay, string error, CancellationToken cancellationToken) => UpdateClaimAsync(
        "UPDATE outbox_messages SET locked_until = NULL, next_attempt_at = now() + @delay, last_error = @error" + ClaimFilter,
        claim, cancellationToken,
        new NpgsqlParameter("delay", NpgsqlDbType.Interval) { Value = retryDelay },
        new NpgsqlParameter("error", NpgsqlDbType.Varchar) { Value = error.Length <= OutboxMessage.LastErrorMaxLength ? error : error[..OutboxMessage.LastErrorMaxLength] });

    public async Task<int> DeleteDispatchedAsync(TimeSpan retention, int batchSize, CancellationToken cancellationToken)
    {
        await using var command = await CreateCommandAsync(
            """
            DELETE FROM outbox_messages
            WHERE message_id IN (
                SELECT message_id FROM outbox_messages
                WHERE dispatched_at IS NOT NULL AND dispatched_at < now() - @retention
                LIMIT @batch_size)
            """,
            cancellationToken);
        command.Parameters.Add(new NpgsqlParameter("retention", NpgsqlDbType.Interval) { Value = retention });
        command.Parameters.Add(new NpgsqlParameter("batch_size", NpgsqlDbType.Integer) { Value = batchSize });
        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public async Task<OutboxBacklog> GetBacklogAsync(CancellationToken cancellationToken)
    {
        await using var command = await CreateCommandAsync(
            """
            SELECT count(*), min(coalesce(available_at, occurred_at))
            FROM outbox_messages
            WHERE dispatched_at IS NULL AND (available_at IS NULL OR available_at <= now())
            """, cancellationToken);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            return new OutboxBacklog(
                reader.GetInt64(0),
                await reader.IsDBNullAsync(1, cancellationToken) ? null : reader.GetFieldValue<DateTimeOffset>(1));
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<bool> UpdateClaimAsync(
        string sql, ClaimedOutboxMessage claim, CancellationToken cancellationToken, params NpgsqlParameter[] parameters)
    {
        await using var command = await CreateCommandAsync(sql, cancellationToken);
        command.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, claim.MessageId);
        command.Parameters.AddWithValue("attempt", NpgsqlDbType.Integer, claim.AttemptCount);
        command.Parameters.AddRange(parameters);
        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<NpgsqlCommand> CreateCommandAsync(string sql, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        return new NpgsqlCommand(sql, (NpgsqlConnection)db.Database.GetDbConnection());
    }
}
