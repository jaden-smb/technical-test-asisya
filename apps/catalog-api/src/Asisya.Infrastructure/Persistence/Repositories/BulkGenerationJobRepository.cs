using Asisya.Application.Abstractions;
using Asisya.Application.Common;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Domain.Products;
using Microsoft.EntityFrameworkCore;

namespace Asisya.Infrastructure.Persistence.Repositories;

internal sealed class BulkGenerationJobRepository(AsisyaDbContext db) : IBulkGenerationJobRepository
{
    public void Add(BulkGenerationJob job) => db.BulkGenerationJobs.Add(job);

    public Task<BulkGenerationJob?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.BulkGenerationJobs.FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

    public Task ReloadAsync(BulkGenerationJob job, CancellationToken cancellationToken) =>
        db.Entry(job).ReloadAsync(cancellationToken);

    public Task<BulkGenerationJob?> GetOwnedAsync(Guid id, int userId, CancellationToken cancellationToken) =>
        db.BulkGenerationJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id && j.RequestedByUserId == userId, cancellationToken);

    public Task<BulkGenerationJob?> FindByIdempotencyKeyAsync(int userId, string idempotencyKey, CancellationToken cancellationToken) =>
        db.BulkGenerationJobs.AsNoTracking()
            .FirstOrDefaultAsync(j => j.RequestedByUserId == userId && j.IdempotencyKey == idempotencyKey, cancellationToken);

    public async Task<PagedResult<BulkGenerationJob>> ListOwnedAsync(
        int userId, BulkGenerationJobListCriteria criteria, CancellationToken cancellationToken)
    {
        var query = db.BulkGenerationJobs.AsNoTracking().Where(j => j.RequestedByUserId == userId);
        if (criteria.Status is { } status)
        {
            query = query.Where(j => j.Status == status);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(j => j.CreatedAt)
            .ThenByDescending(j => j.Id)
            .Skip((criteria.Page - 1) * criteria.PageSize)
            .Take(criteria.PageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<BulkGenerationJob>(items, criteria.Page, criteria.PageSize, totalCount);
    }
}
