using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Asisya.Application.Auth;
using Asisya.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;

namespace Asisya.IntegrationTests;

public sealed class AuthenticationTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Login_with_valid_credentials_returns_a_bearer_token()
    {
        var response = await factory.CreateClient().PostAsJsonAsync(
            "/Auth/Login", new LoginRequest(ApiFactory.Username, ApiFactory.Password), _ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>(_ct);
        Assert.Equal("Bearer", login!.TokenType);
        Assert.Equal(3, login.AccessToken.Split('.').Length);
        Assert.True(login.ExpiresAt > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Login_with_invalid_password_returns_401_problem_without_details()
    {
        var response = await factory.CreateClient().PostAsJsonAsync(
            "/Auth/Login", new LoginRequest(ApiFactory.Username, "wrong-password"), _ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(_ct);
        Assert.Equal("Invalid username or password.", problem!.Detail);
    }

    [Fact]
    public async Task Login_with_a_null_character_in_the_username_returns_400()
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/Auth/Login", new LoginRequest($"{ApiFactory.Username}\0", ApiFactory.Password), _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(_ct);
        Assert.Contains("username", problem!.Errors.Keys);
    }

    [Theory]
    [InlineData("172.30.88.2", "::ffff:172.30.88.2", HttpStatusCode.BadRequest)]
    [InlineData("172.30.88.2", "172.30.88.3", HttpStatusCode.TooManyRequests)]
    [InlineData(null, "127.0.0.1", HttpStatusCode.TooManyRequests)]
    public async Task Login_only_uses_the_forwarded_client_ip_from_the_configured_proxy(
        string? trustedProxy, string peer, HttpStatusCode differentClientStatus)
    {
        await using var host = factory.WithWebHostBuilder(builder =>
        {
            if (trustedProxy is not null)
            {
                builder.UseSetting("ReverseProxy:Address", trustedProxy);
            }
            builder.UseSetting("RateLimiting:LoginPermitsPerMinute", "1");
        });
        var peerAddress = IPAddress.Parse(peer);

        async Task<HttpStatusCode> LoginAsync(string forwardedFor)
        {
            var result = await host.Server.SendAsync(context =>
            {
                context.Connection.RemoteIpAddress = peerAddress;
                context.Request.Method = "POST";
                context.Request.ContentType = "application/json";
                context.Request.Body = new MemoryStream("{}"u8.ToArray());
                context.Request.ContentLength = context.Request.Body.Length;
                context.Request.Path = "/Auth/Login";
                context.Request.Headers["X-Forwarded-For"] = forwardedFor;
            }, _ct);
            return (HttpStatusCode)result.Response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.BadRequest, await LoginAsync("192.0.2.1, 198.51.100.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync("192.0.2.2, 198.51.100.1"));
        Assert.Equal(differentClientStatus, await LoginAsync("192.0.2.2, 198.51.100.2"));
    }

    [Theory]
    [InlineData("GET", "/Products/")]
    [InlineData("GET", "/Categories/")]
    [InlineData("GET", "/Categories/1")]
    [InlineData("POST", "/Product/")]
    [InlineData("POST", "/Category/")]
    [InlineData("DELETE", "/Products/1")]
    public async Task Protected_endpoints_reject_anonymous_requests(string method, string url)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url) { Content = JsonContent.Create(new { }) };

        var response = await factory.CreateClient().SendAsync(request, _ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
    }

    [Fact]
    public async Task Tokens_signed_with_another_key_are_rejected()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var token = client.DefaultRequestHeaders.Authorization!.Parameter!;
        var tampered = token[..^4] + (token[^4..] == "AAAA" ? "BBBB" : "AAAA");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tampered);

        var response = await client.GetAsync("/Products/", _ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Health_endpoints_are_anonymous_and_readiness_checks_the_database()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", _ct)).StatusCode);
        var ready = await client.GetAsync("/health/ready", _ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("Healthy", await ready.Content.ReadAsStringAsync(_ct));
    }
}
