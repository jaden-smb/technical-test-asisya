using Asisya.Domain.Products;
using Asisya.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Asisya.Infrastructure.Persistence.Configurations;

internal sealed class BulkGenerationJobConfiguration : IEntityTypeConfiguration<BulkGenerationJob>
{
    internal const string IdempotencyKeyIndexName = "ux_bulk_generation_jobs_user_idempotency_key";

    private const string Terminal = "status IN ('Completed', 'Failed')";

    public void Configure(EntityTypeBuilder<BulkGenerationJob> builder)
    {
        var statuses = string.Join(", ", Enum.GetNames<BulkGenerationJobStatus>().Select(name => $"'{name}'"));
        builder.ToTable("bulk_generation_jobs", t =>
        {
            t.HasCheckConstraint("ck_bulk_generation_jobs_status", $"status IN ({statuses})");
            t.HasCheckConstraint("ck_bulk_generation_jobs_requested_count_positive", "requested_count > 0");
            t.HasCheckConstraint("ck_bulk_generation_jobs_attempt_count_non_negative", "attempt_count >= 0");
            t.HasCheckConstraint("ck_bulk_generation_jobs_category_ids_not_empty", "cardinality(category_ids) >= 1");
            t.HasCheckConstraint("ck_bulk_generation_jobs_inserted_count",
                "(status = 'Completed' AND inserted_count = requested_count) OR (status <> 'Completed' AND inserted_count = 0)");
            t.HasCheckConstraint("ck_bulk_generation_jobs_completed_at", $"({Terminal}) = (completed_at IS NOT NULL)");
        });

        builder.HasKey(j => j.Id).HasName("pk_bulk_generation_jobs");
        builder.Property(j => j.Id).HasColumnName("job_id").ValueGeneratedNever();
        builder.Property(j => j.Version).HasColumnName("xmin").IsRowVersion();
        builder.Property(j => j.RequestedByUserId).HasColumnName("requested_by_user_id");
        builder.Property(j => j.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        builder.Property(j => j.RequestedCount).HasColumnName("requested_count");
        builder.Property(j => j.InsertedCount).HasColumnName("inserted_count");
        builder.Property(j => j.CategoryIds).HasColumnName("category_ids").HasColumnType("integer[]");
        builder.Property(j => j.Seed).HasColumnName("seed");
        builder.Property(j => j.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(BulkGenerationJob.IdempotencyKeyMaxLength);
        builder.Property(j => j.RequestFingerprint).HasColumnName("request_fingerprint")
            .HasMaxLength(BulkGenerationJob.FingerprintLength).IsFixedLength();
        builder.Property(j => j.AttemptCount).HasColumnName("attempt_count");
        builder.Property(j => j.CreatedAt).HasColumnName("created_at");
        builder.Property(j => j.UpdatedAt).HasColumnName("updated_at");
        builder.Property(j => j.StartedAt).HasColumnName("started_at");
        builder.Property(j => j.NextRetryAt).HasColumnName("next_retry_at");
        builder.Property(j => j.CompletedAt).HasColumnName("completed_at");
        builder.Property(j => j.FailureReason).HasColumnName("failure_reason").HasMaxLength(BulkGenerationJob.FailureReasonMaxLength);
        builder.Ignore(j => j.Duration);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(j => j.RequestedByUserId)
            .HasConstraintName("fk_bulk_generation_jobs_users_requested_by_user_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(j => new { j.RequestedByUserId, j.IdempotencyKey }, IdempotencyKeyIndexName)
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL");

        builder.HasIndex(j => new { j.RequestedByUserId, j.CreatedAt, j.Id }, "ix_bulk_generation_jobs_user_created_at")
            .IsDescending(false, true, true);

        builder.HasIndex(j => new { j.UpdatedAt, j.Id }, "ix_bulk_generation_jobs_active_recovery")
            .HasFilter($"NOT ({Terminal})");
    }
}
