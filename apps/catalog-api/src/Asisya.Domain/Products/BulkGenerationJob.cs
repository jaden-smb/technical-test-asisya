using Asisya.Domain.Common;

namespace Asisya.Domain.Products;

public enum BulkGenerationJobStatus
{
    Pending,
    Processing,
    Retrying,
    Completed,
    Failed,
}

public sealed class BulkGenerationJob
{
    public const int IdempotencyKeyMaxLength = 128;
    public const int FingerprintLength = 64;
    public const int FailureReasonMaxLength = 500;

    private BulkGenerationJob()
    {
        CategoryIds = [];
        RequestFingerprint = string.Empty;
    }

    public Guid Id { get; private set; }

    public uint Version { get; private set; }

    public int RequestedByUserId { get; private set; }

    public BulkGenerationJobStatus Status { get; private set; }

    public int RequestedCount { get; private set; }

    public long InsertedCount { get; private set; }

    public int[] CategoryIds { get; private set; }

    public int Seed { get; private set; }

    public string? IdempotencyKey { get; private set; }

    public string RequestFingerprint { get; private set; }

    public int AttemptCount { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? NextRetryAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public string? FailureReason { get; private set; }

    public bool IsTerminal => Status is BulkGenerationJobStatus.Completed or BulkGenerationJobStatus.Failed;

    public static BulkGenerationJob Create(
        Guid id,
        int requestedByUserId,
        int requestedCount,
        IReadOnlyCollection<int> categoryIds,
        int seed,
        string? idempotencyKey,
        string requestFingerprint,
        DateTimeOffset now)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException(nameof(Id), "A job id is required.");
        }

        if (requestedByUserId <= 0)
        {
            throw new DomainException(nameof(RequestedByUserId), "The requesting user is required.");
        }

        if (requestedCount <= 0)
        {
            throw new DomainException(nameof(RequestedCount), "RequestedCount must be positive.");
        }

        if (categoryIds.Count == 0 || categoryIds.Any(categoryId => categoryId <= 0) || categoryIds.Distinct().Count() != categoryIds.Count)
        {
            throw new DomainException(nameof(CategoryIds), "CategoryIds must be distinct positive ids.");
        }

        if (idempotencyKey is { Length: 0 or > IdempotencyKeyMaxLength })
        {
            throw new DomainException(nameof(IdempotencyKey), $"IdempotencyKey must be 1 to {IdempotencyKeyMaxLength} characters.");
        }

        if (requestFingerprint.Length != FingerprintLength)
        {
            throw new DomainException(nameof(RequestFingerprint), $"RequestFingerprint must be {FingerprintLength} characters.");
        }

        var createdAt = RequireUtc(now);
        return new BulkGenerationJob
        {
            Id = id,
            RequestedByUserId = requestedByUserId,
            Status = BulkGenerationJobStatus.Pending,
            RequestedCount = requestedCount,
            CategoryIds = [.. categoryIds],
            Seed = seed,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = requestFingerprint,
            CreatedAt = createdAt,
            UpdatedAt = createdAt,
        };
    }

    public void StartAttempt(DateTimeOffset now)
    {
        if (Status is not (BulkGenerationJobStatus.Pending or BulkGenerationJobStatus.Retrying or BulkGenerationJobStatus.Processing))
        {
            throw InvalidTransition(BulkGenerationJobStatus.Processing);
        }

        Status = BulkGenerationJobStatus.Processing;
        AttemptCount++;
        StartedAt = RequireUtc(now);
        NextRetryAt = null;
        FailureReason = null;
        Touch(now);
    }

    public void MarkRecoveryQueued(DateTimeOffset now)
    {
        if (IsTerminal)
        {
            throw new InvalidOperationException($"Bulk generation job {Id} cannot queue recovery from {Status}.");
        }

        Touch(now);
    }

    public void Complete(long insertedCount, DateTimeOffset now)
    {
        EnsureProcessing(BulkGenerationJobStatus.Completed);
        if (insertedCount != RequestedCount)
        {
            throw new DomainException(nameof(InsertedCount),
                $"A completed job must insert exactly {RequestedCount} products (inserted {insertedCount}).");
        }

        Status = BulkGenerationJobStatus.Completed;
        InsertedCount = insertedCount;
        CompletedAt = RequireUtc(now);
        FailureReason = null;
        Touch(now);
    }

    public void ScheduleRetry(string failureReason, DateTimeOffset now, DateTimeOffset nextRetryAt)
    {
        EnsureProcessing(BulkGenerationJobStatus.Retrying);
        Status = BulkGenerationJobStatus.Retrying;
        FailureReason = ValidateReason(failureReason);
        NextRetryAt = RequireUtc(nextRetryAt);
        Touch(now);
    }

    public void Fail(string failureReason, DateTimeOffset now)
    {
        EnsureProcessing(BulkGenerationJobStatus.Failed);
        Status = BulkGenerationJobStatus.Failed;
        FailureReason = ValidateReason(failureReason);
        CompletedAt = RequireUtc(now);
        Touch(now);
    }

    public TimeSpan? Duration => CompletedAt - StartedAt;

    private void EnsureProcessing(BulkGenerationJobStatus target)
    {
        if (Status != BulkGenerationJobStatus.Processing)
        {
            throw InvalidTransition(target);
        }
    }

    private InvalidOperationException InvalidTransition(BulkGenerationJobStatus target) =>
        new($"Bulk generation job {Id} cannot move from {Status} to {target}.");

    private void Touch(DateTimeOffset now) => UpdatedAt = RequireUtc(now);

    private static string ValidateReason(string reason)
    {
        var trimmed = reason.Trim();
        if (trimmed.Length == 0)
        {
            throw new DomainException(nameof(FailureReason), "A failure reason is required.");
        }

        return trimmed.Length <= FailureReasonMaxLength ? trimmed : trimmed[..FailureReasonMaxLength];
    }

    private static DateTimeOffset RequireUtc(DateTimeOffset value) =>
        value.Offset == TimeSpan.Zero ? value : throw new DomainException(nameof(UpdatedAt), "Timestamps must be UTC.");
}
