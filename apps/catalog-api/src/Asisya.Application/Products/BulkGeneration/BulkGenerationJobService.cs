using Asisya.Application.Abstractions;
using Asisya.Application.Common;
using Asisya.Domain.Products;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Asisya.Application.Products.BulkGeneration;

public sealed partial class BulkGenerationJobService(
    IBulkGenerationJobRepository jobs,
    ICategoryRepository categories,
    IOutbox outbox,
    IUnitOfWork unitOfWork,
    IOptions<BulkGenerationOptions> options,
    TimeProvider timeProvider,
    ILogger<BulkGenerationJobService> logger)
{
    public const int DefaultPageSize = 10;
    public const int MaxPageSize = 100;
    public const int MaxPage = 10_000;

    public async Task<SubmittedBulkGenerationJob> SubmitAsync(
        int userId, GenerateProductsRequest request, string? idempotencyKey, string? correlationId, CancellationToken cancellationToken)
    {
        BulkGenerationRequestValidator.ValidateIdempotencyKey(idempotencyKey);
        var (count, categoryIds) = BulkGenerationRequestValidator.Validate(request, options.Value);
        var fingerprint = BulkGenerationRequestValidator.Fingerprint(count, categoryIds, request.Seed);

        if (idempotencyKey is not null &&
            await jobs.FindByIdempotencyKeyAsync(userId, idempotencyKey, cancellationToken) is { } existing)
        {
            return Replay(existing, fingerprint);
        }

        await BulkGenerationRequestValidator.ResolveCategoriesAsync(categories, categoryIds, cancellationToken);

        var now = timeProvider.GetUtcNow();
        var job = BulkGenerationJob.Create(
            Guid.CreateVersion7(now), userId, count, categoryIds, request.Seed ?? Random.Shared.Next(), idempotencyKey, fingerprint, now);
        var message = BulkGenerationRequestedMessage.Create(job.Id, correlationId, now);
        jobs.Add(job);
        outbox.Add(new OutboxEnvelope(message.MessageId, message.MessageType, message.Serialize(), message.CorrelationId, now));

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConflictException ex) when (ex.Code == ConflictCodes.IdempotencyKeyTaken && idempotencyKey is not null)
        {
            var winner = await jobs.FindByIdempotencyKeyAsync(userId, idempotencyKey, cancellationToken)
                ?? throw new InvalidOperationException("The idempotency key conflicted but no job holds it.", ex);
            return Replay(winner, fingerprint);
        }

        LogJobAccepted(job.Id, message.MessageId, count, job.Seed);
        return new SubmittedBulkGenerationJob(BulkGenerationJobDto.From(job), Replayed: false);
    }

    public async Task<BulkGenerationJobDto> GetAsync(Guid jobId, int userId, CancellationToken cancellationToken)
    {
        var job = await jobs.GetOwnedAsync(jobId, userId, cancellationToken)
            ?? throw new NotFoundException("Bulk generation job", jobId);
        return BulkGenerationJobDto.From(job);
    }

    public async Task<PagedResult<BulkGenerationJobDto>> ListAsync(int userId, BulkGenerationJobListQuery query, CancellationToken cancellationToken)
    {
        var page = await jobs.ListOwnedAsync(userId, ValidateQuery(query), cancellationToken);
        return new PagedResult<BulkGenerationJobDto>(
            [.. page.Items.Select(BulkGenerationJobDto.From)], page.Page, page.PageSize, page.TotalCount);
    }

    private SubmittedBulkGenerationJob Replay(BulkGenerationJob existing, string fingerprint)
    {
        if (!string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
        {
            throw new ConflictException(ConflictCodes.IdempotencyKeyReused,
                "This Idempotency-Key was already used with a different request payload.");
        }

        LogJobReplayed(existing.Id);
        return new SubmittedBulkGenerationJob(BulkGenerationJobDto.From(existing), Replayed: true);
    }

    private static BulkGenerationJobListCriteria ValidateQuery(BulkGenerationJobListQuery query)
    {
        var errors = new ValidationErrors();
        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? DefaultPageSize;
        BulkGenerationJobStatus? status = null;

        errors.AddIf(page is < 1 or > MaxPage, "page", $"Page must be between 1 and {MaxPage}.")
              .AddIf(pageSize is < 1 or > MaxPageSize, "pageSize", $"Page size must be between 1 and {MaxPageSize}.");

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var name = query.Status.Trim();
            if (!Enum.TryParse<BulkGenerationJobStatus>(name, ignoreCase: true, out var parsed)
                || !name.Equals(Enum.GetName(parsed), StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("status", $"Status must be one of: {string.Join(", ", Enum.GetNames<BulkGenerationJobStatus>())}.");
            }
            else
            {
                status = parsed;
            }
        }

        errors.ThrowIfAny();
        return new BulkGenerationJobListCriteria(page, pageSize, status);
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Bulk generation job {JobId} accepted ({Count} products, seed {Seed}); outbox message {MessageId} stored")]
    private partial void LogJobAccepted(Guid jobId, Guid messageId, int count, int seed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Idempotent replay of bulk generation job {JobId}")]
    private partial void LogJobReplayed(Guid jobId);
}
