namespace Asisya.Api.Infrastructure;

public sealed class CorsSettings
{
    public const string SectionName = "Cors";
    public const string PolicyName = "Frontend";
    public string[] AllowedOrigins { get; set; } = [];
}

public sealed class RateLimitSettings
{
    public const string SectionName = "RateLimiting";
    public const string LoginPolicy = "login";
    public const string BulkGenerationPolicy = "bulk-generation";
    public const string CatalogPolicy = "catalog";

    public int LoginPermitsPerMinute { get; set; } = 20;
    public int BulkGenerationPermitsPerMinute { get; set; } = 5;
    public int CatalogPermitsPerMinute { get; set; } = 120;
    public int WindowSeconds { get; set; } = 60;
}
