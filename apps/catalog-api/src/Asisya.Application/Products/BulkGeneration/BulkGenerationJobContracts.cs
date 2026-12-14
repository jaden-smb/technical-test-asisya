using System.Text.Json.Serialization;
using Asisya.Domain.Products;

namespace Asisya.Application.Products.BulkGeneration;

public sealed record BulkGenerationJobDto(
    Guid JobId,
    [property: JsonConverter(typeof(JsonStringEnumConverter<BulkGenerationJobStatus>))] BulkGenerationJobStatus Status,
    int RequestedCount,
    long InsertedCount,
    IReadOnlyList<int> CategoryIds,
    int Seed,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    long? DurationMilliseconds,
    int AttemptCount,
    string? FailureReason)
{
    internal static BulkGenerationJobDto From(BulkGenerationJob job) => new(
        job.Id,
        job.Status,
        job.RequestedCount,
        job.InsertedCount,
        job.CategoryIds,
        job.Seed,
        job.CreatedAt,
        job.StartedAt,
        job.CompletedAt,
        job.Duration is { } duration ? (long)duration.TotalMilliseconds : null,
        job.AttemptCount,
        job.FailureReason);
}

public sealed record SubmittedBulkGenerationJob(BulkGenerationJobDto Job, bool Replayed);

public sealed class BulkGenerationJobListQuery
{
    public int? Page { get; init; }

    public int? PageSize { get; init; }

    public string? Status { get; init; }
}

public sealed record BulkGenerationJobListCriteria(int Page, int PageSize, BulkGenerationJobStatus? Status);

public sealed class BulkGenerationJobOptions
{
    public const string SectionName = "BulkGenerationJobs";

    public int MaxRetryAttempts { get; set; } = 3;

    public int ProductLockWaitSeconds { get; set; } = 120;

    public int MaxAttempts => MaxRetryAttempts + 1;
}

public sealed class BulkGenerationRetryOptions
{
    public int[] RetryDelaysSeconds { get; set; } = [5, 30, 120];

    public TimeSpan Delay(int retryNumber) =>
        TimeSpan.FromSeconds(RetryDelaysSeconds[Math.Clamp(retryNumber - 1, 0, RetryDelaysSeconds.Length - 1)]);
}

public enum BulkGenerationOutcome
{
    Completed,
    AlreadyFinished,
    InProgressElsewhere,
    NotFound,
    RetryScheduled,
    RetryNotDue,
    Failed,
}

public sealed record BulkGenerationProcessingResult(BulkGenerationOutcome Outcome, int AttemptCount, string? FailureReason = null);
