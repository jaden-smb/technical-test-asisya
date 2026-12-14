using System.Net.Http.Json;
using Asisya.Application.Common;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Infrastructure.BulkInsert;
using Asisya.Infrastructure.Persistence;
using Asisya.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Asisya.IntegrationTests;

public sealed class BulkGenerationTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Generated_products_are_persisted_and_split_across_the_requested_categories()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var servers = await TestData.CreateCategoryAsync(client, TestData.UniqueName("SERVIDORES"));
        var cloud = await TestData.CreateCategoryAsync(client, TestData.UniqueName("CLOUD"));

        var result = await TestData.GenerateAsync(client, 5_000, servers.CategoryId, cloud.CategoryId);

        Assert.Equal(5_000, result.RequestedCount);
        Assert.Equal(5_000, result.InsertedCount);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AsisyaDbContext>();
        Assert.Equal(2_500, await db.Products.CountAsync(p => p.CategoryId == servers.CategoryId, _ct));
        Assert.Equal(2_500, await db.Products.CountAsync(p => p.CategoryId == cloud.CategoryId, _ct));
        Assert.True(await db.Products.Where(p => p.CategoryId == cloud.CategoryId).AllAsync(p => p.Name.Contains("vCPU"), _ct));
    }

    [Fact]
    public async Task A_contended_bulk_write_reports_a_conflict_when_the_lock_wait_exceeds_the_connection_command_timeout()
    {
        await using var bulkLock = await BulkJobTestData.HoldBulkWriteLockAsync(factory, _ct);
        var connectionString = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { CommandTimeout = 1 };
        var options = new DbContextOptionsBuilder<AsisyaDbContext>().UseNpgsql(connectionString.ConnectionString).Options;
        await using var db = new AsisyaDbContext(options);
        var writer = new NpgsqlProductBulkWriter(db);

        var conflict = await Assert.ThrowsAsync<ConflictException>(() =>
            writer.InsertAsync([], TimeSpan.FromSeconds(2), (_, _) => Task.CompletedTask, _ct));

        Assert.Equal(ConflictCodes.BulkGenerationInProgress, conflict.Code);
    }

    [Fact]
    public async Task A_concurrent_bulk_operation_is_rejected_with_409_and_rolled_back()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client);

        // Simulate another instance holding the bulk-generation lock.
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(_ct);
        await using var transaction = await connection.BeginTransactionAsync(_ct);
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", connection, transaction))
        {
            command.Parameters.AddWithValue("key", NpgsqlProductBulkWriter.AdvisoryLockKey);
            await command.ExecuteScalarAsync(_ct);
        }

        var response = await client.PostAsJsonAsync("/Product/", new GenerateProductsRequest(10, [category.CategoryId], 1), _ct);

        await TestData.AssertConflictAsync(response, "bulk_generation_in_progress", _ct);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AsisyaDbContext>();
        Assert.Equal(0, await db.Products.CountAsync(p => p.CategoryId == category.CategoryId, _ct));
    }
}
