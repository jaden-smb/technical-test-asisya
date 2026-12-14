using Microsoft.Extensions.Options;

namespace Asisya.Worker.Configuration;

internal sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 5672;

    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string VirtualHost { get; set; } = "/";

    public int HeartbeatSeconds { get; set; } = 30;

    public int ReconnectMaxDelaySeconds { get; set; } = 30;

    public int PublishTimeoutSeconds { get; set; } = 15;
}

internal sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    public ushort PrefetchCount { get; set; } = 1;

    public int MaxConcurrency { get; set; } = 1;

    public int ShutdownTimeoutSeconds { get; set; } = 30;

    public string HealthFilePath { get; set; } = Path.Combine(Path.GetTempPath(), "asisya-worker.health");
}

internal sealed class WorkerOptionsValidator : IValidateOptions<WorkerOptions>, IValidateOptions<RabbitMqOptions>
{
    public ValidateOptionsResult Validate(string? name, WorkerOptions options)
    {
        var errors = new List<string>();
        if (options.MaxConcurrency is < 1 or > 32)
        {
            errors.Add("Worker:MaxConcurrency must be between 1 and 32.");
        }

        if (options.PrefetchCount < options.MaxConcurrency)
        {
            errors.Add("Worker:PrefetchCount must be at least Worker:MaxConcurrency, otherwise the extra concurrency is never used.");
        }

        if (options.ShutdownTimeoutSeconds is < 1 or > 3600)
        {
            errors.Add("Worker:ShutdownTimeoutSeconds must be between 1 and 3600.");
        }

        if (string.IsNullOrWhiteSpace(options.HealthFilePath))
        {
            errors.Add("Worker:HealthFilePath is required.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    public ValidateOptionsResult Validate(string? name, RabbitMqOptions options)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Host))
        {
            errors.Add("RabbitMq:Host is required (RabbitMq__Host).");
        }

        if (string.IsNullOrWhiteSpace(options.Username) || string.IsNullOrEmpty(options.Password))
        {
            errors.Add("RabbitMq:Username and RabbitMq:Password are required (RabbitMq__Username, RabbitMq__Password).");
        }

        if (options.Port is < 1 or > 65_535)
        {
            errors.Add("RabbitMq:Port must be a valid TCP port.");
        }

        if (string.IsNullOrEmpty(options.VirtualHost))
        {
            errors.Add("RabbitMq:VirtualHost is required.");
        }

        if (options.HeartbeatSeconds is < 1 or > 600 || options.ReconnectMaxDelaySeconds < 1 || options.PublishTimeoutSeconds < 1)
        {
            errors.Add("RabbitMq:HeartbeatSeconds (1-600), ReconnectMaxDelaySeconds and PublishTimeoutSeconds must be positive.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
