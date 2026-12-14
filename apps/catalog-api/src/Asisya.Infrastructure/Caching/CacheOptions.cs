using Asisya.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace Asisya.Infrastructure.Caching;

public sealed class CacheOptions
{
    public const string SectionName = "Cache";

    public bool Enabled { get; set; }

    public int CategoryTtlSeconds { get; set; } = 300;

    public int ProductTtlSeconds { get; set; } = 60;

    public int QueryTtlSeconds { get; set; } = 30;

    public int ExpirationJitterPercent { get; set; } = 10;

    public TimeSpan TtlFor(CacheResource resource) => TimeSpan.FromSeconds(resource switch
    {
        CacheResource.Category => CategoryTtlSeconds,
        CacheResource.Product => ProductTtlSeconds,
        CacheResource.ProductQuery => QueryTtlSeconds,
        _ => throw new ArgumentOutOfRangeException(nameof(resource), resource, null),
    });

    public TimeSpan ExpirationFor(CacheResource resource, double sample)
    {
        var ttl = TtlFor(resource);
        return ttl - (ttl * (ExpirationJitterPercent / 100.0 * sample));
    }

    internal TimeSpan GenerationTtl => TimeSpan.FromSeconds(Math.Max(CategoryTtlSeconds, Math.Max(ProductTtlSeconds, QueryTtlSeconds)));
}

internal sealed class CacheOptionsValidator : IValidateOptions<CacheOptions>
{
    private const int MaxTtlSeconds = 86_400;

    public ValidateOptionsResult Validate(string? name, CacheOptions options)
    {
        var errors = new List<string>();
        AddTtlError(errors, options.CategoryTtlSeconds, nameof(CacheOptions.CategoryTtlSeconds));
        AddTtlError(errors, options.ProductTtlSeconds, nameof(CacheOptions.ProductTtlSeconds));
        AddTtlError(errors, options.QueryTtlSeconds, nameof(CacheOptions.QueryTtlSeconds));
        if (options.ExpirationJitterPercent is < 0 or > 50)
        {
            errors.Add("Cache:ExpirationJitterPercent must be between 0 and 50.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static void AddTtlError(List<string> errors, int seconds, string setting)
    {
        if (seconds is < 1 or > MaxTtlSeconds)
        {
            errors.Add($"Cache:{setting} must be between 1 and {MaxTtlSeconds}.");
        }
    }
}
