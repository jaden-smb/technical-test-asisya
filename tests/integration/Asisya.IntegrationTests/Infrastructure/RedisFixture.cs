using System.Globalization;
using Asisya.Infrastructure.Redis;
using DotNet.Testcontainers.Builders;
using Microsoft.AspNetCore.Hosting;
using Testcontainers.Redis;

[assembly: AssemblyFixture(typeof(Asisya.IntegrationTests.Infrastructure.RedisFixture))]

namespace Asisya.IntegrationTests.Infrastructure;

public sealed class RedisFixture : IAsyncLifetime
{
    private readonly string _password = Guid.NewGuid().ToString("N");

    public RedisFixture() => Container = new RedisBuilder("redis:8.10.5-alpine")
        .WithCommand("redis-server", "--requirepass", _password, "--save", "", "--appendonly", "no")
        .WithEnvironment("REDISCLI_AUTH", _password)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("sh", "-ec", "redis-cli ping | grep -qx PONG"))
        .Build();

    internal RedisContainer Container { get; }

    internal RedisOptions Options(string prefix) => new()
    {
        Host = Container.Hostname,
        Port = Container.GetMappedPublicPort(RedisBuilder.RedisPort),
        Password = _password,
        KeyPrefix = prefix,
        ConnectTimeoutMs = 500,
        CommandTimeoutMs = 300,
    };

    internal Dictionary<string, string?> Settings(string prefix)
    {
        var options = Options(prefix);
        return new()
        {
            ["Redis:Host"] = options.Host,
            ["Redis:Port"] = options.Port.ToString(CultureInfo.InvariantCulture),
            ["Redis:Password"] = options.Password,
            ["Redis:KeyPrefix"] = options.KeyPrefix,
            ["Redis:ConnectTimeoutMs"] = options.ConnectTimeoutMs.ToString(CultureInfo.InvariantCulture),
            ["Redis:CommandTimeoutMs"] = options.CommandTimeoutMs.ToString(CultureInfo.InvariantCulture),
            ["Cache:Enabled"] = "true",
            ["Cache:ExpirationJitterPercent"] = "0",
        };
    }

    internal void Configure(IWebHostBuilder builder, string prefix)
    {
        foreach (var (key, value) in Settings(prefix))
        {
            builder.UseSetting(key, value);
        }
    }

    public async ValueTask InitializeAsync() => await Container.StartAsync();
    public async ValueTask DisposeAsync() => await Container.DisposeAsync();
}
