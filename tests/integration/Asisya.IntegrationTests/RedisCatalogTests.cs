using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Asisya.Application.Abstractions;
using Asisya.Application.Caching;
using Asisya.Application.Categories;
using Asisya.Application.Common;
using Asisya.Application.Products;
using Asisya.Infrastructure.Persistence;
using Asisya.Infrastructure.Redis;
using Asisya.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Asisya.IntegrationTests;

public sealed class RedisCatalogTests(ApiFactory factory, RedisFixture redis)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly string _prefix = Guid.NewGuid().ToString("N");
    private readonly ReadCounts _counts = new();

    private WebApplicationFactory<Program> CreateHost(Action<IWebHostBuilder>? configure = null) => factory.WithWebHostBuilder(builder =>
    {
        redis.Configure(builder, _prefix);
        builder.ConfigureServices(services => services.ConfigureDbContext<AsisyaDbContext>(o => o.AddInterceptors(_counts)));
        configure?.Invoke(builder);
    });

    private async Task<HttpClient> AuthenticateAsync(WebApplicationFactory<Program> host)
    {
        using var auth = await factory.CreateAuthenticatedClientAsync();
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;
        return client;
    }

    [Fact]
    public async Task Category_lists_and_details_skip_sql_and_creation_changes_the_list_but_conflict_does_not()
    {
        await using var host = CreateHost();
        using var client = await AuthenticateAsync(host);
        var before = await ListAsync(client);
        var sql = _counts.Categories;
        Assert.Equal(before, await ListAsync(client));
        Assert.Equal(sql, _counts.Categories);

        var created = await TestData.CreateCategoryAsync(client, picture: TestData.PngBase64);
        Assert.Contains(await ListAsync(client), category => category.CategoryId == created.CategoryId);
        var path = $"/Categories/{created.CategoryId}";
        Assert.Equal(created, await client.GetFromJsonAsync<CategoryDto>(path, _ct));
        sql = _counts.Categories;
        Assert.Equal(created, await client.GetFromJsonAsync<CategoryDto>(path, _ct));
        Assert.Equal(sql, _counts.Categories);
        using var connection = await ConnectionMultiplexer.ConnectAsync(RedisConnection.CreateConfiguration(redis.Options(_prefix)));
        var db = connection.GetDatabase();
        var keys = new RedisKeys(Options.Create(redis.Options(_prefix)));
        var generation = await db.StringGetAsync(keys.Generation(CatalogCacheKeys.Categories));
        var payload = await db.StringGetAsync(keys.Entry(CatalogCacheKeys.Category(created.CategoryId), generation));
        Assert.False(payload.IsNull);
        Assert.DoesNotContain(TestData.PngBase64, payload.ToString(), StringComparison.Ordinal);
        using var duplicate = await client.PostAsJsonAsync("/Category", new CreateCategoryRequest(created.CategoryName, null, null), _ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(generation, await db.StringGetAsync(keys.Generation(CatalogCacheKeys.Categories)));
    }

    [Fact]
    public async Task Product_details_cache_etag_and_invalidate_on_update_and_delete()
    {
        await using var host = CreateHost();
        using var client = await AuthenticateAsync(host);
        var category = await TestData.CreateCategoryAsync(client);
        var request = new UpdateProductRequest("Original", category.CategoryId, "each", 100, 7, 0, 1, false);
        using var created = await client.PostAsJsonAsync("/Products/", request, _ct);
        created.EnsureSuccessStatusCode();
        using var first = await client.GetAsync(created.Headers.Location, _ct);
        first.EnsureSuccessStatusCode();
        var sql = _counts.Products;
        using var hit = await client.GetAsync(created.Headers.Location, _ct);
        Assert.Equal(first.Headers.ETag, hit.Headers.ETag);
        Assert.Equal(await first.Content.ReadAsStringAsync(_ct), await hit.Content.ReadAsStringAsync(_ct));
        Assert.Equal(sql, _counts.Products);

        using var update = new HttpRequestMessage(HttpMethod.Put, created.Headers.Location)
        {
            Content = JsonContent.Create(request with { ProductName = "Updated" }),
        };
        update.Headers.IfMatch.Add(first.Headers.ETag!);
        using var updated = await client.SendAsync(update, _ct);
        updated.EnsureSuccessStatusCode();
        using var reload = await client.GetAsync(created.Headers.Location, _ct);
        Assert.Equal(updated.Headers.ETag, reload.Headers.ETag);
        Assert.NotEqual(first.Headers.ETag, reload.Headers.ETag);
        Assert.Equal("Updated", (await reload.Content.ReadFromJsonAsync<ProductDetailsDto>(_ct))!.ProductName);
        using var removed = await client.DeleteAsync(created.Headers.Location, _ct);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var missing = await client.GetAsync(created.Headers.Location, _ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Expired_and_incompatible_payloads_reload_from_sql_without_a_stampede()
    {
        await using var host = CreateHost(builder => builder.UseSetting("Cache:CategoryTtlSeconds", "2"));
        using var client = await AuthenticateAsync(host);
        var expected = await ListAsync(client);
        using var connection = await ConnectionMultiplexer.ConnectAsync(RedisConnection.CreateConfiguration(redis.Options(_prefix)));
        var db = connection.GetDatabase();
        var keys = new RedisKeys(Options.Create(redis.Options(_prefix)));
        var generation = await db.StringGetAsync(keys.Generation(CatalogCacheKeys.Categories));
        var entry = keys.Entry(CatalogCacheKeys.CategoryList, generation);
        Assert.InRange((await db.KeyTimeToLiveAsync(entry))!.Value, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        await db.StringSetAsync(entry, "[{}]", TimeSpan.FromSeconds(2));
        Assert.Equal(expected, await ListAsync(client));
        Assert.Equal(2, _counts.Categories);

        await Eventually.SucceedsAsync(async () => !await db.KeyExistsAsync(entry), _ct, TimeSpan.FromSeconds(5));
        var sql = _counts.Categories;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _counts.QueryGate = gate.Task;
        var pending = Enumerable.Range(0, 24).Select(_ => ListAsync(client)).ToArray();
        try
        {
            await Eventually.SucceedsAsync(() => Task.FromResult(_counts.Categories > sql), _ct);
        }
        finally
        {
            gate.SetResult();
        }

        foreach (var list in await Task.WhenAll(pending))
        {
            Assert.Equal(expected, list);
        }
        Assert.Equal(sql + 1, _counts.Categories);
    }

    [Fact]
    public async Task An_in_flight_old_load_cannot_repopulate_a_committed_category_generation()
    {
        await using var host = CreateHost();
        using var client = await AuthenticateAsync(host);
        var cache = host.Services.GetRequiredService<ICatalogCache>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshot = cache.GetOrCreateAsync<IReadOnlyList<CategoryDto>>(CatalogCacheKeys.CategoryList, async token =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(token);
            return [];
        }, _ct);
        CategoryDto created;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), _ct);
            created = await TestData.CreateCategoryAsync(client);
        }
        finally
        {
            release.SetResult();
            await snapshot;
        }

        Assert.Contains(await ListAsync(client), category => category.CategoryId == created.CategoryId);
    }

    [Fact]
    public async Task Sync_copy_invalidates_browse_counts_without_caching_filtered_queries()
    {
        await using var host = CreateHost();
        using var client = await AuthenticateAsync(host);
        var category = await TestData.CreateCategoryAsync(client);
        var before = await BrowseAsync(client);
        var sql = _counts.Products;
        Assert.Equal(before, await BrowseAsync(client));
        Assert.Equal(sql, _counts.Products);
        await TestData.GenerateAsync(client, 29, category.CategoryId);
        Assert.Equal(before + 29, await BrowseAsync(client));

        var path = $"/Products/?categoryId={category.CategoryId}&search=server";
        await client.GetFromJsonAsync<PagedResult<ProductListItemDto>>(path, _ct);
        sql = _counts.Products;
        await client.GetFromJsonAsync<PagedResult<ProductListItemDto>>(path, _ct);
        Assert.True(_counts.Products > sql);
    }

    [Fact]
    public async Task Paused_cache_only_redis_preserves_catalog_reads_and_sync_writes_then_recovers()
    {
        await using var host = CreateHost();
        using var client = await AuthenticateAsync(host);
        var category = await TestData.CreateCategoryAsync(client);
        await ListAsync(client);

        await redis.Container.PauseAsync(_ct);
        try
        {
            Assert.Equal("Degraded", await client.GetStringAsync("/health/ready", _ct));
            var sql = _counts.Categories;
            Assert.Contains(await ListAsync(client), item => item.CategoryId == category.CategoryId);
            Assert.Equal(sql + 1, _counts.Categories);
            await TestData.GenerateAsync(client, 3, category.CategoryId);
        }
        finally
        {
            await redis.Container.UnpauseAsync(CancellationToken.None);
        }

        await Eventually.SucceedsAsync(async () => await client.GetStringAsync("/health/ready", _ct) == "Healthy", _ct);
        await ListAsync(client);
        var recovered = _counts.Categories;
        await ListAsync(client);
        Assert.Equal(recovered, _counts.Categories);
    }

    [Fact]
    public async Task Startup_with_rejected_redis_credentials_still_serves_postgresql()
    {
        await using var host = CreateHost(builder => builder.UseSetting("Redis:Password", "not-the-generated-password"));
        using var client = await AuthenticateAsync(host);
        Assert.Equal("Degraded", await client.GetStringAsync("/health/ready", _ct));
        await ListAsync(client);
        await ListAsync(client);
        Assert.Equal(2, _counts.Categories);
    }

    private async Task<CategoryDto[]> ListAsync(HttpClient client) => (await client.GetFromJsonAsync<CategoryDto[]>("/Categories/", _ct))!;
    private async Task<int> BrowseAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<PagedResult<ProductListItemDto>>("/Products/", _ct))!.TotalCount;

    private sealed class ReadCounts : DbCommandInterceptor
    {
        private int _categories;
        private int _products;
        public int Categories => Volatile.Read(ref _categories);
        public int Products => Volatile.Read(ref _products);
        public Task QueryGate { get; set; } = Task.CompletedTask;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM categories", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _categories);
                await QueryGate.WaitAsync(cancellationToken);
            }
            if (command.CommandText.Contains("FROM products", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _products);
            }
            return result;
        }
    }
}
