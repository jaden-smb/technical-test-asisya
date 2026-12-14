using Asisya.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace Asisya.IntegrationTests;

public sealed class StartupOptionsTests(ApiFactory factory)
{
    [Fact]
    public async Task Jwt_expiration_above_the_supported_range_fails_at_startup()
    {
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Jwt:ExpirationMinutes", "1441"));

        var error = Assert.Throws<OptionsValidationException>(() =>
        {
            using var client = host.CreateClient();
        });

        Assert.Equal("Jwt:ExpirationMinutes must be between 1 and 1440.", error.Message);
    }

    [Theory]
    [InlineData("RateLimiting:LoginPermitsPerMinute")]
    [InlineData("RateLimiting:BulkGenerationPermitsPerMinute")]
    [InlineData("RateLimiting:CatalogPermitsPerMinute")]
    public async Task Zero_rate_limit_fails_at_startup_with_the_full_config_key(string key)
    {
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting(key, "0"));

        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            using var client = host.CreateClient();
        });

        Assert.Equal($"{key} must be positive.", error.Message);
    }
}
