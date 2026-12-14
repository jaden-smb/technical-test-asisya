using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Asisya.Infrastructure.Outbox;

public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public double PollIntervalSeconds { get; set; } = 2;

    public int BatchSize { get; set; } = 20;

    public int ClaimLeaseSeconds { get; set; } = 60;

    public double RetryBaseDelaySeconds { get; set; } = 2;

    public double RetryMaxDelaySeconds { get; set; } = 60;

    public int RetentionHours { get; set; } = 168;

    public int MaxPendingAgeSeconds { get; set; } = 300;

    public TimeSpan RetryDelay(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(RetryMaxDelaySeconds, RetryBaseDelaySeconds * Math.Pow(2, Math.Max(0, attempt - 1))));
}

internal sealed class OutboxOptionsValidator : IValidateOptions<OutboxOptions>
{
    public ValidateOptionsResult Validate(string? name, OutboxOptions options)
    {
        var errors = new List<string>();
        if (options.PollIntervalSeconds is <= 0 or > 300)
        {
            errors.Add("Outbox:PollIntervalSeconds must be greater than 0 and at most 300.");
        }

        if (options.BatchSize is < 1 or > 1000)
        {
            errors.Add("Outbox:BatchSize must be between 1 and 1000.");
        }

        if (options.ClaimLeaseSeconds < 5)
        {
            errors.Add("Outbox:ClaimLeaseSeconds must be at least 5.");
        }

        if (options.RetryBaseDelaySeconds <= 0 || options.RetryMaxDelaySeconds < options.RetryBaseDelaySeconds)
        {
            errors.Add("Outbox:RetryBaseDelaySeconds must be positive and not exceed Outbox:RetryMaxDelaySeconds.");
        }

        if (options.RetentionHours < 1)
        {
            errors.Add("Outbox:RetentionHours must be at least 1.");
        }

        if (options.MaxPendingAgeSeconds < 1)
        {
            errors.Add("Outbox:MaxPendingAgeSeconds must be at least 1.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

internal sealed class OutboxBacklogHealthCheck(OutboxStore store, IOptions<OutboxOptions> options, TimeProvider timeProvider) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var backlog = await store.GetBacklogAsync(cancellationToken);
        var age = backlog.OldestPendingAt is { } oldest ? timeProvider.GetUtcNow() - oldest : TimeSpan.Zero;
        var data = new Dictionary<string, object>
        {
            ["pendingCount"] = backlog.PendingCount,
            ["oldestPendingAgeSeconds"] = (long)age.TotalSeconds,
        };

        return age.TotalSeconds > options.Value.MaxPendingAgeSeconds
            ? HealthCheckResult.Degraded("Outbox messages are waiting to be published (message broker or worker unavailable).", data: data)
            : HealthCheckResult.Healthy("Outbox is being dispatched.", data);
    }
}
