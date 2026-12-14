using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Asisya.Infrastructure.Outbox;

internal sealed class OutboxMessage
{
    public const int LastErrorMaxLength = 500;

    public Guid Id { get; init; }

    public required string MessageType { get; init; }

    public required string Payload { get; init; }

    public string? CorrelationId { get; init; }

    public DateTimeOffset OccurredAt { get; init; }

    public DateTimeOffset? AvailableAt { get; init; }

    public DateTimeOffset NextAttemptAt { get; init; }

    public DateTimeOffset? DispatchedAt { get; init; }

    public DateTimeOffset? LockedUntil { get; init; }

    public int AttemptCount { get; init; }

    public string? LastError { get; init; }
}

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages", t =>
            t.HasCheckConstraint("ck_outbox_messages_attempt_count_non_negative", "attempt_count >= 0"));

        builder.HasKey(m => m.Id).HasName("pk_outbox_messages");
        builder.Property(m => m.Id).HasColumnName("message_id").ValueGeneratedNever();
        builder.Property(m => m.MessageType).HasColumnName("message_type").HasMaxLength(200);
        builder.Property(m => m.Payload).HasColumnName("payload").HasColumnType("jsonb");
        builder.Property(m => m.CorrelationId).HasColumnName("correlation_id").HasMaxLength(64);
        builder.Property(m => m.OccurredAt).HasColumnName("occurred_at");
        builder.Property(m => m.AvailableAt).HasColumnName("available_at");
        builder.Property(m => m.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(m => m.DispatchedAt).HasColumnName("dispatched_at");
        builder.Property(m => m.LockedUntil).HasColumnName("locked_until");
        builder.Property(m => m.AttemptCount).HasColumnName("attempt_count");
        builder.Property(m => m.LastError).HasColumnName("last_error").HasMaxLength(OutboxMessage.LastErrorMaxLength);
        builder.HasIndex(m => m.OccurredAt, "ix_outbox_messages_pending").HasFilter("dispatched_at IS NULL");
        builder.HasIndex(m => m.DispatchedAt, "ix_outbox_messages_dispatched_at").HasFilter("dispatched_at IS NOT NULL");
    }
}
