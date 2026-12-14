using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Asisya.Application.Auth;
using Asisya.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;

namespace Asisya.IntegrationTests;

public sealed class ApiLimitsTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0, false, HttpStatusCode.BadRequest)]
    [InlineData(1, false, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(1, true, HttpStatusCode.RequestEntityTooLarge)]
    public async Task Kestrel_accepts_4_MiB_and_rejects_larger_bodies_as_problem_json(
        int excessBytes, bool chunked, HttpStatusCode expected)
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        host.UseKestrel(0);
        using var client = host.CreateClient();
        var body = new byte[4 * 1024 * 1024 + excessBytes];
        body.AsSpan().Fill((byte)' ');
        "{}"u8.CopyTo(body);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/Auth/Login") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TransferEncodingChunked = chunked;
        // Allow Kestrel to reject a declared oversized body before the client starts sending it.
        request.Headers.ExpectContinue = true;
        using var response = await client.SendAsync(request, _ct);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        if (expected == HttpStatusCode.RequestEntityTooLarge)
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(_ct);
            Assert.Equal("Content Too Large", problem!.Title);
            Assert.Equal("https://www.rfc-editor.org/rfc/rfc9110.html#section-15.5.14", problem.Type);
        }
    }

    [Fact]
    public async Task Catalog_budget_is_shared_per_user_but_independent_of_login_and_bulk_generation()
    {
        const string OtherUser = "catalog-limit-secondary";
        const string Origin = "https://catalog.example.test";
        using var primary = await factory.CreateAuthenticatedClientAsync();
        await using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("SeedUser:Username", OtherUser);
            builder.UseSetting("RateLimiting:CatalogPermitsPerMinute", "1");
            builder.UseSetting("RateLimiting:BulkGenerationPermitsPerMinute", "1");
            builder.UseSetting("Cors:AllowedOrigins:0", Origin);
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = primary.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Add("Origin", Origin);

        using var list = await client.GetAsync("/Products/", _ct);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var limited = await client.GetAsync("/Categories/", _ct);
        await AssertRateLimitedAsync(limited);
        Assert.Equal(Origin, Assert.Single(limited.Headers.GetValues("Access-Control-Allow-Origin")));
        var exposed = limited.Headers.GetValues("Access-Control-Expose-Headers")
            .SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries)).ToArray();
        Assert.Contains("Retry-After", exposed);
        Assert.Contains("Idempotent-Replayed", exposed);

        using var firstBulk = await client.PostAsJsonAsync("/Product/", new { }, _ct);
        Assert.Equal(HttpStatusCode.BadRequest, firstBulk.StatusCode);
        using var secondBulk = await client.PostAsJsonAsync("/Product/", new { }, _ct);
        await AssertRateLimitedAsync(secondBulk);

        using var other = host.CreateClient();
        using var login = await other.PostAsJsonAsync("/Auth/Login", new LoginRequest(OtherUser, ApiFactory.Password), _ct);
        login.EnsureSuccessStatusCode();
        var auth = await login.Content.ReadFromJsonAsync<LoginResponse>(_ct);
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);
        using var categories = await other.GetAsync("/Categories/", _ct);
        Assert.Equal(HttpStatusCode.OK, categories.StatusCode);
    }

    [Fact]
    public async Task Anonymous_picture_budget_is_per_IP_and_health_checks_are_exempt()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client, picture: TestData.PngBase64);
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:CatalogPermitsPerMinute", "1"));
        var firstIp = IPAddress.Parse("192.0.2.1");
        var secondIp = IPAddress.Parse("192.0.2.2");

        async Task<HttpStatusCode> GetAsync(string path, IPAddress ip)
        {
            var response = await host.Server.SendAsync(context =>
            {
                context.Request.Method = "GET";
                context.Request.Path = path;
                context.Connection.RemoteIpAddress = ip;
            }, _ct);
            return (HttpStatusCode)response.Response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await GetAsync(category.PictureUrl!, firstIp));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(category.PictureUrl!, firstIp));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(category.PictureUrl!, secondIp));
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/health/live", firstIp));
    }

    private async Task AssertRateLimitedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.InRange(response.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(_ct);
        Assert.Equal(429, problem!.Status);
    }
}
