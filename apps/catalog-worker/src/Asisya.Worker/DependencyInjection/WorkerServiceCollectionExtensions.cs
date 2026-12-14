using Asisya.Application.Products.BulkGeneration;
using Asisya.Infrastructure.Persistence;
using Asisya.Worker.Configuration;
using Asisya.Worker.Consumers;
using Asisya.Worker.Health;
using Asisya.Worker.HostedServices;
using Asisya.Worker.Messaging;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Asisya.Worker.DependencyInjection;

internal static class WorkerServiceCollectionExtensions
{
    public static IServiceCollection AddCatalogWorker(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<WorkerOptionsValidator>();
        services.AddSingleton<IValidateOptions<WorkerOptions>>(sp => sp.GetRequiredService<WorkerOptionsValidator>());
        services.AddSingleton<IValidateOptions<RabbitMqOptions>>(sp => sp.GetRequiredService<WorkerOptionsValidator>());
        var workerSection = configuration.GetSection(WorkerOptions.SectionName);
        services.AddOptions<WorkerOptions>().Bind(workerSection).ValidateOnStart();
        services.AddOptions<BulkGenerationRetryOptions>()
            .Configure(options =>
            {
                if (workerSection.GetSection(nameof(options.RetryDelaysSeconds)).Get<int[]>() is { Length: > 0 } delays)
                {
                    options.RetryDelaysSeconds = delays;
                }
            })
            .Validate(options => options.RetryDelaysSeconds.All(delay => delay is >= 1 and <= 86_400),
                "Worker:RetryDelaysSeconds must contain delays between 1 and 86400 seconds.")
            .ValidateOnStart();
        services.AddOptions<RabbitMqOptions>().Bind(configuration.GetSection(RabbitMqOptions.SectionName)).ValidateOnStart();
        services.AddOptions<HostOptions>().Configure<IOptions<WorkerOptions>>((host, worker) =>
            host.ShutdownTimeout = TimeSpan.FromSeconds(worker.Value.ShutdownTimeoutSeconds));

        services.AddSingleton<RabbitMqConnectionFactory>();
        services.AddSingleton<RabbitMqPublisher>();
        services.AddSingleton<BulkGenerationMessageHandler>();
        services.AddSingleton<WorkerStatus>();

        services.AddHostedService<OutboxDispatcherService>();
        services.AddHostedService<BulkGenerationConsumerService>();
        services.AddHostedService<BulkGenerationRecoveryService>();

        services.AddHealthChecks()
            .AddDbContextCheck<AsisyaDbContext>("database")
            .AddCheck<BrokerHealthCheck>("rabbitmq");
        services.AddSingleton<IHealthCheckPublisher, HealthFilePublisher>();
        services.Configure<HealthCheckPublisherOptions>(options =>
        {
            options.Delay = TimeSpan.FromSeconds(5);
            options.Period = TimeSpan.FromSeconds(10);
        });

        return services;
    }
}
