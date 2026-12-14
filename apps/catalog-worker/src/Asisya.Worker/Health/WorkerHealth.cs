using System.Text.Json;
using Asisya.Infrastructure.Outbox;
using Asisya.Worker.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Asisya.Worker.Health;

internal sealed class WorkerStatus(TimeProvider timeProvider)
{
    private readonly Lock _sync = new();
    private bool _consumerConnected;
    private readonly DateTimeOffset _startedAt = timeProvider.GetUtcNow();
    private DateTimeOffset? _lastOutboxSuccess;

    public bool ConsumerConnected
    {
        get
        {
            lock (_sync)
            {
                return _consumerConnected;
            }
        }
    }

    public void SetConsumerConnected(bool connected)
    {
        lock (_sync)
        {
            _consumerConnected = connected;
        }
    }

    public void OutboxCycleSucceeded()
    {
        lock (_sync)
        {
            _lastOutboxSuccess = timeProvider.GetUtcNow();
        }
    }

    public TimeSpan OutboxStaleness()
    {
        lock (_sync)
        {
            return timeProvider.GetUtcNow() - (_lastOutboxSuccess ?? _startedAt);
        }
    }
}

internal sealed class BrokerHealthCheck(WorkerStatus status, IOptions<OutboxOptions> outboxOptions) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!status.ConsumerConnected)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("RabbitMQ consumer is not connected."));
        }

        var staleness = status.OutboxStaleness();
        var limit = TimeSpan.FromSeconds(Math.Max(30, outboxOptions.Value.PollIntervalSeconds * 5));
        return Task.FromResult(staleness > limit
            ? HealthCheckResult.Degraded($"Outbox dispatcher has not completed a cycle for {(int)staleness.TotalSeconds} s.")
            : HealthCheckResult.Healthy("Consuming and dispatching."));
    }
}

internal sealed partial class HealthFilePublisher(IOptions<WorkerOptions> options, ILogger<HealthFilePublisher> logger) : IHealthCheckPublisher
{
    private HealthStatus? _lastStatus;

    public async Task PublishAsync(HealthReport report, CancellationToken cancellationToken)
    {
        var path = options.Value.HealthFilePath;
        if (report.Status == HealthStatus.Unhealthy)
        {
            File.Delete(path);
        }
        else
        {
            var content = JsonSerializer.Serialize(new
            {
                status = report.Status.ToString(),
                checkedAt = DateTimeOffset.UtcNow,
                entries = report.Entries.ToDictionary(e => e.Key, e => e.Value.Status.ToString()),
            });
            await File.WriteAllTextAsync(path, content, cancellationToken);
        }

        if (_lastStatus != report.Status)
        {
            _lastStatus = report.Status;
            var details = string.Join("; ", report.Entries.Select(e => $"{e.Key}={e.Value.Status} {e.Value.Description}"));
            LogStatusChanged(report.Status, details);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Worker health is {HealthStatus}: {Details}")]
    private partial void LogStatusChanged(HealthStatus healthStatus, string details);
}
