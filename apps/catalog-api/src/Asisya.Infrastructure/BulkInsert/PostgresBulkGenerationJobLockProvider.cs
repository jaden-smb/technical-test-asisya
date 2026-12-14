using Asisya.Application.Abstractions;
using Asisya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Asisya.Infrastructure.BulkInsert;

internal sealed class PostgresBulkGenerationJobLockProvider(AsisyaDbContext db) : IBulkGenerationJobLockProvider
{
    internal const int LockNamespace = 0x4A4F_4253;

    public async Task<IAsyncDisposable?> TryAcquireAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var key = KeyFor(jobId);
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@namespace, @key)",
                (NpgsqlConnection)db.Database.GetDbConnection());
            command.Parameters.AddWithValue("namespace", LockNamespace);
            command.Parameters.AddWithValue("key", key);
            if (await command.ExecuteScalarAsync(cancellationToken) is true)
            {
                return new Handle(db, key);
            }
        }
        catch
        {
            await db.Database.CloseConnectionAsync();
            throw;
        }

        await db.Database.CloseConnectionAsync();
        return null;
    }

    internal static int KeyFor(Guid jobId)
    {
        Span<byte> bytes = stackalloc byte[16];
        jobId.TryWriteBytes(bytes);
        var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(bytes);
        return words[0] ^ words[1] ^ words[2] ^ words[3];
    }

    private sealed class Handle(AsisyaDbContext db, int key) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (db.Database.GetDbConnection() is NpgsqlConnection { State: System.Data.ConnectionState.Open } connection)
                {
                    await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(@namespace, @key)", connection);
                    command.Parameters.AddWithValue("namespace", LockNamespace);
                    command.Parameters.AddWithValue("key", key);
                    await command.ExecuteScalarAsync();
                }
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
            {
                // The session is broken
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
    }
}
