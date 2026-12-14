using System.Net;
using System.Net.Http.Json;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Infrastructure.Redis;
using Asisya.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Asisya.IntegrationTests;

public sealed class RedisRateLimitingTests(ApiFactory factory, RedisFixture redis)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly string _prefix = Guid.NewGuid().ToString("N");

    private WebApplicationFactory<Program> CreateReplica(Action<IWebHostBuilder>? configure = null) => factory.WithWebHostBuilder(builder =>
    {
        redis.Configure(builder, _prefix);
        builder.UseSetting("Cache:Enabled", "false");
        builder.UseSetting("DistributedRateLimiting:Enabled", "true");
        builder.UseSetting("RateLimiting:LoginPermitsPerMinute", "7");
        builder.UseSetting("RateLimiting:BulkGenerationPermitsPerMinute", "1");
        builder.UseSetting("RateLimiting:CatalogPermitsPerMinute", "2");
        configure?.Invoke(builder);
    });

    [Fact]
    public async Task Two_replicas_share_exactly_one_login_budget_under_concurrency()
    {
        await using var replica1 = CreateReplica();
        await using var replica2 = CreateReplica();
        using var first = replica1.CreateClient();
        using var second = replica2.CreateClient();
        var responses = await Task.WhenAll(Enumerable.Range(0, 36)
            .Select(i => (i % 2 == 0 ? first : second).PostAsJsonAsync("/Auth/Login", new { }, _ct)));
        try
        {
            Assert.Equal(7, responses.Count(response => response.StatusCode == HttpStatusCode.BadRequest));
            foreach (var denied in responses.Where(response => response.StatusCode != HttpStatusCode.BadRequest))
            {
                await AssertThrottledAsync(denied);
            }
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task Rate_limit_key_expires_without_extending_a_rejected_window()
    {
        await using var replica = CreateReplica(builder =>
        {
            builder.UseSetting("RateLimiting:WindowSeconds", "2");
            builder.UseSetting("RateLimiting:LoginPermitsPerMinute", "1");
        });
        using var client = replica.CreateClient();
        using var first = await client.PostAsJsonAsync("/Auth/Login", new { }, _ct);
        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
        using var denied = await client.PostAsJsonAsync("/Auth/Login", new { }, _ct);
        await AssertThrottledAsync(denied);
        using var connection = await ConnectionMultiplexer.ConnectAsync(RedisConnection.CreateConfiguration(redis.Options(_prefix)));
        var db = connection.GetDatabase();
        var key = new RedisKeys(Options.Create(redis.Options(_prefix))).RateLimit("login", "unknown");
        Assert.Equal((RedisValue)1, await db.StringGetAsync(key));
        await Eventually.SucceedsAsync(async () => !await db.KeyExistsAsync(key), _ct, TimeSpan.FromSeconds(4));
        using var next = await client.PostAsJsonAsync("/Auth/Login", new { }, _ct);
        Assert.Equal(HttpStatusCode.BadRequest, next.StatusCode);
    }

    [Fact]
    public async Task Sync_and_async_submissions_use_the_same_user_budget_across_replicas()
    {
        await using var replica1 = CreateReplica();
        await using var replica2 = CreateReplica();
        using var auth = await factory.CreateAuthenticatedClientAsync();
        using var first = replica1.CreateClient();
        using var second = replica2.CreateClient();
        first.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;
        second.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;
        using var invalid = await first.PostAsJsonAsync("/Product/", new GenerateProductsRequest(0, [], null), _ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var denied = await BulkJobTestData.SubmitAsync(second, 0, [], cancellationToken: _ct);
        await AssertThrottledAsync(denied);
    }

    [Fact]
    public async Task Three_replicas_share_one_catalog_budget_per_user_across_endpoints()
    {
        await using var replica1 = CreateReplica();
        await using var replica2 = CreateReplica();
        await using var replica3 = CreateReplica();
        using var auth = await factory.CreateAuthenticatedClientAsync();
        using var first = replica1.CreateClient();
        using var second = replica2.CreateClient();
        using var third = replica3.CreateClient();
        first.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;
        second.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;
        third.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;

        using var products = await first.GetAsync("/Products/", _ct);
        using var categories = await second.GetAsync("/Categories/", _ct);
        Assert.Equal(HttpStatusCode.OK, products.StatusCode);
        Assert.Equal(HttpStatusCode.OK, categories.StatusCode);
        using var denied = await third.GetAsync("/Products/", _ct);
        await AssertThrottledAsync(denied);

        using var otherUser = await BulkJobTestData.CreateClientForNewUserAsync(factory, _ct);
        third.DefaultRequestHeaders.Authorization = otherUser.DefaultRequestHeaders.Authorization;
        using var allowed = await third.GetAsync("/Categories/", _ct);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Anonymous_pictures_share_a_budget_by_normalized_client_IP()
    {
        static void SetPermit(IWebHostBuilder builder) => builder.UseSetting("RateLimiting:CatalogPermitsPerMinute", "1");
        await using var replica1 = CreateReplica(SetPermit);
        await using var replica2 = CreateReplica(SetPermit);
        using var admin = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(admin, picture: TestData.PngBase64);
        var ip = IPAddress.Parse("192.0.2.1");

        async Task<int> GetPictureAsync(WebApplicationFactory<Program> replica, IPAddress address)
        {
            var result = await replica.Server.SendAsync(context =>
            {
                context.Request.Method = "GET";
                context.Request.Path = category.PictureUrl!;
                context.Connection.RemoteIpAddress = address;
            }, _ct);
            return result.Response.StatusCode;
        }

        Assert.Equal(200, await GetPictureAsync(replica1, ip));
        Assert.Equal(429, await GetPictureAsync(replica2, ip.MapToIPv6()));
        Assert.Equal(200, await GetPictureAsync(replica2, IPAddress.Parse("192.0.2.2")));
    }

    [Fact]
    public async Task Redis_outage_fails_closed_on_every_replica_without_resetting_shared_budgets()
    {
        static void SetLoginPermit(IWebHostBuilder builder) => builder.UseSetting("RateLimiting:LoginPermitsPerMinute", "1");
        await using var replica1 = CreateReplica(SetLoginPermit);
        await using var replica2 = CreateReplica(SetLoginPermit);
        using var auth = await factory.CreateAuthenticatedClientAsync();
        using var first = replica1.CreateClient();
        using var second = replica2.CreateClient();
        first.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;
        second.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;
        using var login = await first.PostAsJsonAsync("/Auth/Login", new { }, _ct);
        Assert.Equal(HttpStatusCode.BadRequest, login.StatusCode);
        using var bulk = await BulkJobTestData.SubmitAsync(first, 0, [], cancellationToken: _ct);
        Assert.Equal(HttpStatusCode.BadRequest, bulk.StatusCode);
        using var catalog = await first.GetAsync("/Products/", _ct);
        using var categories = await second.GetAsync("/Categories/", _ct);
        Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
        Assert.Equal(HttpStatusCode.OK, categories.StatusCode);

        await redis.Container.PauseAsync(_ct);
        try
        {
            Assert.Equal("Degraded", await first.GetStringAsync("/health/ready", _ct));
            await AssertUnavailableAsync(first.PostAsJsonAsync("/Auth/Login", new { }, _ct));
            await AssertUnavailableAsync(second.PostAsJsonAsync("/Auth/Login", new { }, _ct));
            await AssertUnavailableAsync(first.PostAsJsonAsync("/Product/", new GenerateProductsRequest(0, [], null), _ct));
            await AssertUnavailableAsync(BulkJobTestData.SubmitAsync(second, 0, [], cancellationToken: _ct));
            await AssertUnavailableAsync(first.GetAsync("/Products/", _ct));
            await AssertUnavailableAsync(second.GetAsync("/Categories/", _ct));
        }
        finally
        {
            await redis.Container.UnpauseAsync(CancellationToken.None);
        }

        await Eventually.SucceedsAsync(async () => await first.GetStringAsync("/health/ready", _ct) == "Healthy"
            && await second.GetStringAsync("/health/ready", _ct) == "Healthy", _ct, TimeSpan.FromSeconds(10));
        using var loginAfter = await second.PostAsJsonAsync("/Auth/Login", new { }, _ct);
        await AssertThrottledAsync(loginAfter);
        using var bulkAfter = await BulkJobTestData.SubmitAsync(second, 0, [], cancellationToken: _ct);
        await AssertThrottledAsync(bulkAfter);
        using var catalogAfter = await second.GetAsync("/Categories/", _ct);
        await AssertThrottledAsync(catalogAfter);
        using var otherUser = await BulkJobTestData.CreateClientForNewUserAsync(factory, _ct);
        second.DefaultRequestHeaders.Authorization = otherUser.DefaultRequestHeaders.Authorization;
        using var allowed = await second.GetAsync("/Products/", _ct);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Redis_unavailable_at_startup_does_not_enable_local_login_permits()
    {
        await using var replica = CreateReplica(builder => builder.UseSetting("Redis:Password", "not-the-generated-password"));
        using var client = replica.CreateClient();
        await AssertUnavailableAsync(client.PostAsJsonAsync("/Auth/Login", new { }, _ct));
    }

    private async Task AssertUnavailableAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(503, (await response.Content.ReadFromJsonAsync<ProblemDetails>(_ct))!.Status);
        Assert.Null(response.Headers.RetryAfter);
    }

    private async Task AssertThrottledAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(429, (await response.Content.ReadFromJsonAsync<ProblemDetails>(_ct))!.Status);
        Assert.True(response.Headers.RetryAfter?.Delta > TimeSpan.Zero);
    }
}
