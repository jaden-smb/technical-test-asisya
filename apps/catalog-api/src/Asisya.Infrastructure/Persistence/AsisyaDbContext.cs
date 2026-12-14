using Asisya.Application.Abstractions;
using Asisya.Application.Common;
using Asisya.Domain.Categories;
using Asisya.Domain.Products;
using Asisya.Domain.Users;
using Asisya.Infrastructure.Outbox;
using Asisya.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Asisya.Infrastructure.Persistence;

public sealed class AsisyaDbContext(DbContextOptions<AsisyaDbContext> options) : DbContext(options), IUnitOfWork
{
    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<User> Users => Set<User>();

    public DbSet<BulkGenerationJob> BulkGenerationJobs => Set<BulkGenerationJob>();

    internal DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    async Task IUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new WriteConcurrencyException(ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } violation)
        {
            var code = violation.ConstraintName switch
            {
                "ux_categories_category_name_lower" => ConflictCodes.DuplicateName,
                BulkGenerationJobConfiguration.IdempotencyKeyIndexName => ConflictCodes.IdempotencyKeyTaken,
                _ => ConflictCodes.DuplicateValue,
            };
            throw new ConflictException(code, "The resource conflicts with an existing one (duplicate value).");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            throw new ConflictException(ConflictCodes.RelationshipConflict, "The operation violates a relationship with another resource.");
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("pg_trgm");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AsisyaDbContext).Assembly);
    }
}
