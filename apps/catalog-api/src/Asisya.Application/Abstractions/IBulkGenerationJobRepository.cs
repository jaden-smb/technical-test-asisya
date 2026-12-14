using Asisya.Application.Common;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Domain.Products;

namespace Asisya.Application.Abstractions;

public interface IBulkGenerationJobRepository
{
    void Add(BulkGenerationJob job);

    Task<BulkGenerationJob?> FindAsync(Guid id, CancellationToken cancellationToken);

    Task ReloadAsync(BulkGenerationJob job, CancellationToken cancellationToken);

    Task<BulkGenerationJob?> GetOwnedAsync(Guid id, int userId, CancellationToken cancellationToken);

    Task<BulkGenerationJob?> FindByIdempotencyKeyAsync(int userId, string idempotencyKey, CancellationToken cancellationToken);

    Task<PagedResult<BulkGenerationJob>> ListOwnedAsync(int userId, BulkGenerationJobListCriteria criteria, CancellationToken cancellationToken);
}

public sealed record OutboxEnvelope(
    Guid MessageId, string MessageType, string Payload, string? CorrelationId, DateTimeOffset OccurredAt, DateTimeOffset? AvailableAt = null);

public interface IOutbox
{
    void Add(OutboxEnvelope message);
}

public interface IBulkGenerationJobLockProvider
{
    Task<IAsyncDisposable?> TryAcquireAsync(Guid jobId, CancellationToken cancellationToken);
}
