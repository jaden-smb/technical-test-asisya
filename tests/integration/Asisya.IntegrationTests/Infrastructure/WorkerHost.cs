using System.Globalization;
using Asisya.Application;
using Asisya.Infrastructure;
using Asisya.Worker.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Asisya.IntegrationTests.Infrastructure;

internal sealed class WorkerHost : IAsyncDisposable
{
    private readonly IHost _host;
    private bool _stopped;

    private WorkerHost(IHost host) => _host = host;

    public IServiceProvider Services => _host.Services;

    public static async Task<WorkerHost> StartAsync(
        string databaseConnectionString,
        string brokerHost,
        int brokerPort,
        IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = databaseConnectionString,
            ["RabbitMq:Host"] = brokerHost,
            ["RabbitMq:Port"] = brokerPort.ToString(CultureInfo.InvariantCulture),
            ["RabbitMq:Username"] = RabbitMqFixture.Username,
            ["RabbitMq:Password"] = RabbitMqFixture.Password,
            ["RabbitMq:HeartbeatSeconds"] = "5",
            ["RabbitMq:ReconnectMaxDelaySeconds"] = "1",
            ["RabbitMq:PublishTimeoutSeconds"] = "5",
            ["Worker:RetryDelaysSeconds:0"] = "1",
            ["Worker:ShutdownTimeoutSeconds"] = "10",
            ["Worker:HealthFilePath"] = Path.Combine(Path.GetTempPath(), $"asisya-worker-test-{Guid.NewGuid():N}.health"),
            ["BulkGeneration:MaxProductsPerRequest"] = "5000",
            ["BulkGenerationJobs:MaxRetryAttempts"] = "3",
            ["BulkGenerationJobs:ProductLockWaitSeconds"] = "1",
            ["Outbox:PollIntervalSeconds"] = "0.1",
            ["Outbox:RetryBaseDelaySeconds"] = "0.5",
            ["Outbox:RetryMaxDelaySeconds"] = "1",
            ["Outbox:ClaimLeaseSeconds"] = "5",
        };
        foreach (var (key, value) in overrides ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.AddSimpleConsole(options => options.SingleLine = true).SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddApplication().AddPersistence(builder.Configuration).AddCatalogWorker(builder.Configuration);

        var host = builder.Build();
        await host.StartAsync();
        return new WorkerHost(host);
    }

    public async Task StopAsync()
    {
        if (!_stopped)
        {
            _stopped = true;
            await _host.StopAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _host.Dispose();
    }
}
