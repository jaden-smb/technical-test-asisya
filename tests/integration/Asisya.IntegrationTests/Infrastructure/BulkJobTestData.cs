using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Asisya.Application.Abstractions;
using Asisya.Application.Auth;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Domain.Products;
using Asisya.Domain.Users;
using Asisya.Infrastructure.BulkInsert;
using Asisya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Asisya.IntegrationTests.Infrastructure;

internal static class BulkJobTestData
{
    public const string JobsPath = "/Products/bulk-jobs";

    public static async Task<HttpResponseMessage> SubmitAsync(
        HttpClient client, int count, int[] categoryIds, int? seed = null, string? idempotencyKey = null, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, JobsPath)
        {
            Content = JsonContent.Create(new GenerateProductsRequest(count, categoryIds, seed)),
        };
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request, cancellationToken);
    }

    public static async Task<BulkGenerationJobDto> SubmitAcceptedAsync(
        HttpClient client, int count, int[] categoryIds, CancellationToken cancellationToken)
    {
        var response = await SubmitAsync(client, count, categoryIds, seed: 2026, cancellationToken: cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BulkGenerationJobDto>(cancellationToken))!;
    }

    public static async Task<BulkGenerationJobDto> WaitForAsync(
        HttpClient client, Guid jobId, Func<BulkGenerationJobDto, bool> condition, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        BulkGenerationJobDto? job = null;
        await Eventually.SucceedsAsync(async () =>
        {
            job = await client.GetFromJsonAsync<BulkGenerationJobDto>($"{JobsPath}/{jobId}", cancellationToken);
            return condition(job!);
        }, cancellationToken, timeout);
        return job!;
    }

    public static Task<BulkGenerationJobDto> WaitForStatusAsync(
        HttpClient client, Guid jobId, BulkGenerationJobStatus status, CancellationToken cancellationToken, TimeSpan? timeout = null) =>
        WaitForAsync(client, jobId, job => job.Status == status, cancellationToken, timeout);

    public static async Task<int> CountProductsAsync(ApiFactory factory, int categoryId, CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AsisyaDbContext>().Products.CountAsync(p => p.CategoryId == categoryId, cancellationToken);
    }

    public static async Task<long> ScalarAsync(ApiFactory factory, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static async Task ExecuteAsync(ApiFactory factory, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task<IAsyncDisposable> HoldBulkWriteLockAsync(ApiFactory factory, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", connection, transaction))
        {
            command.Parameters.AddWithValue("key", NpgsqlProductBulkWriter.AdvisoryLockKey);
            await command.ExecuteScalarAsync(cancellationToken);
        }

        return new LockHandle(connection, transaction);
    }

    public static async Task<HttpClient> CreateClientForNewUserAsync(ApiFactory factory, CancellationToken cancellationToken)
    {
        var username = TestData.UniqueName("user").ToLowerInvariant();
        const string Password = "Another-User-Password-1";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var db = scope.ServiceProvider.GetRequiredService<AsisyaDbContext>();
            db.Users.Add(User.Create(username, hasher.Hash(Password), DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(cancellationToken);
        }

        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/Auth/Login", new LoginRequest(username, Password), cancellationToken);
        login.EnsureSuccessStatusCode();
        var token = await login.Content.ReadFromJsonAsync<LoginResponse>(cancellationToken);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    private sealed class LockHandle(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        private bool _released;

        public async ValueTask DisposeAsync()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
