using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Asisya.Infrastructure.Redis;

/// <summary>Connection to the Redis instance shared by the data cache and the distributed rate limiter.</summary>
public sealed class RedisOptions
{
    public const string SectionName = "Redis";

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 6379;

    public string? Password { get; set; }

    public bool Tls { get; set; }

    /// <summary>
    /// First segment of every key. Separates environments or deployments that share one Redis instance; the
    /// application namespace and format version follow it (<c>{prefix}:catalog:v1:…</c>).
    /// </summary>
    public string KeyPrefix { get; set; } = "asisya";

    public int ConnectTimeoutMs { get; set; } = 2000;

    /// <summary>Upper bound of one Redis command; a slower Redis is treated as unavailable for that request.</summary>
    public int CommandTimeoutMs { get; set; } = 500;
}

internal sealed partial class RedisOptionsValidator : IValidateOptions<RedisOptions>
{
    public ValidateOptionsResult Validate(string? name, RedisOptions options)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Host))
        {
            errors.Add("Redis:Host is required while Cache:Enabled or DistributedRateLimiting:Enabled is true (Redis__Host).");
        }

        if (options.Port is < 1 or > 65_535)
        {
            errors.Add("Redis:Port must be a valid TCP port.");
        }

        if (!SafeKeyPrefix().IsMatch(options.KeyPrefix))
        {
            errors.Add("Redis:KeyPrefix must be 1 to 32 characters: letters, digits, '.', '_' or '-'.");
        }

        if (options.ConnectTimeoutMs is < 100 or > 30_000)
        {
            errors.Add("Redis:ConnectTimeoutMs must be between 100 and 30000.");
        }

        if (options.CommandTimeoutMs is < 50 or > 10_000)
        {
            errors.Add("Redis:CommandTimeoutMs must be between 50 and 10000.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,32}$")]
    private static partial Regex SafeKeyPrefix();
}
