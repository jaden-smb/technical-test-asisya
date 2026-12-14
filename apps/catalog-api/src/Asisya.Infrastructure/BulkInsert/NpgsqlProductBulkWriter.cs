using System.Data;
using Asisya.Application.Abstractions;
using Asisya.Application.Common;
using Asisya.Domain.Products;
using Asisya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Asisya.Infrastructure.BulkInsert;

internal sealed class NpgsqlProductBulkWriter(AsisyaDbContext db) : IProductBulkWriter
{
    internal const long AdvisoryLockKey = 0x4153_4953_5941_0001;

    public Task<long> InsertAsync(IEnumerable<Product> products, CancellationToken cancellationToken) =>
        InsertCoreAsync(products, lockWaitTimeout: null, beforeCommit: null, cancellationToken);

    public Task<long> InsertAsync(
        IEnumerable<Product> products,
        TimeSpan lockWaitTimeout,
        Func<long, CancellationToken, Task> beforeCommit,
        CancellationToken cancellationToken) =>
        InsertCoreAsync(products, lockWaitTimeout, beforeCommit, cancellationToken);

    private async Task<long> InsertCoreAsync(
        IEnumerable<Product> products,
        TimeSpan? lockWaitTimeout,
        Func<long, CancellationToken, Task>? beforeCommit,
        CancellationToken cancellationToken)
    {
        var copyCommand = BuildCopyCommand(db.Model.FindEntityType(typeof(Product))!);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();

        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await AcquireBulkWriteLockAsync(connection, (NpgsqlTransaction)transaction.GetDbTransaction(), lockWaitTimeout, cancellationToken);

            ulong written;
            await using (var importer = await connection.BeginBinaryImportAsync(copyCommand, cancellationToken))
            {
                foreach (var product in products)
                {
                    await importer.StartRowAsync(cancellationToken);
                    await importer.WriteAsync(product.Name, NpgsqlDbType.Varchar, cancellationToken);
                    await importer.WriteAsync(product.CategoryId, NpgsqlDbType.Integer, cancellationToken);
                    if (product.QuantityPerUnit is null)
                    {
                        await importer.WriteNullAsync(cancellationToken);
                    }
                    else
                    {
                        await importer.WriteAsync(product.QuantityPerUnit, NpgsqlDbType.Varchar, cancellationToken);
                    }

                    await importer.WriteAsync(product.UnitPrice, NpgsqlDbType.Numeric, cancellationToken);
                    await importer.WriteAsync(product.UnitsInStock, NpgsqlDbType.Integer, cancellationToken);
                    await importer.WriteAsync(product.UnitsOnOrder, NpgsqlDbType.Integer, cancellationToken);
                    await importer.WriteAsync(product.ReorderLevel, NpgsqlDbType.Integer, cancellationToken);
                    await importer.WriteAsync(product.Discontinued, NpgsqlDbType.Boolean, cancellationToken);
                }

                written = await importer.CompleteAsync(cancellationToken);
            }

            if (beforeCommit is not null)
            {
                await beforeCommit((long)written, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return (long)written;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task AcquireBulkWriteLockAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, TimeSpan? lockWaitTimeout, CancellationToken cancellationToken)
    {
        if (lockWaitTimeout is null)
        {
            await using var tryLock = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(@key)", connection, transaction);
            tryLock.Parameters.AddWithValue("key", AdvisoryLockKey);
            if (await tryLock.ExecuteScalarAsync(cancellationToken) is not true)
            {
                throw BulkGenerationInProgress();
            }

            return;
        }

        await using var waitLock = new NpgsqlCommand(
            """
            SELECT set_config('lock_timeout', @timeout, true);
            SELECT pg_advisory_xact_lock(@key);
            SET LOCAL lock_timeout TO DEFAULT;
            """,
            connection,
            transaction)
        {
            CommandTimeout = (int)Math.Ceiling(lockWaitTimeout.Value.TotalSeconds) + 5
        };
        waitLock.Parameters.AddWithValue("timeout", $"{(long)Math.Ceiling(lockWaitTimeout.Value.TotalMilliseconds)}ms");
        waitLock.Parameters.AddWithValue("key", AdvisoryLockKey);
        try
        {
            await waitLock.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw BulkGenerationInProgress();
        }
    }

    private static ConflictException BulkGenerationInProgress() =>
        new(ConflictCodes.BulkGenerationInProgress, "Another bulk product generation is in progress. Retry when it finishes.");

    private static string BuildCopyCommand(IEntityType entity)
    {
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        string Column(string property) => entity.FindProperty(property)!.GetColumnName(table)!;

        string[] columns =
        [
            Column(nameof(Product.Name)), Column(nameof(Product.CategoryId)), Column(nameof(Product.QuantityPerUnit)),
            Column(nameof(Product.UnitPrice)), Column(nameof(Product.UnitsInStock)), Column(nameof(Product.UnitsOnOrder)),
            Column(nameof(Product.ReorderLevel)), Column(nameof(Product.Discontinued)),
        ];

        return $"COPY {table.Name} ({string.Join(", ", columns)}) FROM STDIN (FORMAT BINARY)";
    }
}
