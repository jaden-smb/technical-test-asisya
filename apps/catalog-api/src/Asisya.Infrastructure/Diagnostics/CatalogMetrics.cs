using System.Diagnostics.Metrics;
using Asisya.Application.Abstractions;

namespace Asisya.Infrastructure.Diagnostics;

public sealed class CatalogMetrics
{
    public const string MeterName = "Asisya.Catalog";

    private readonly Counter<long> _hits;
    private readonly Counter<long> _misses;
    private readonly Counter<long> _populations;
    private readonly Counter<long> _coalesced;
    private readonly Counter<long> _bypasses;
    private readonly Counter<long> _errors;
    private readonly Counter<long> _fallbacks;
    private readonly Counter<long> _invalidations;
    private readonly Histogram<double> _duration;
    private readonly Counter<long> _rateLimitRejections;
    private readonly Counter<long> _rateLimitUnavailable;

    public CatalogMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _hits = meter.CreateCounter<long>("catalog.cache.hits", description: "Reads served from Redis.");
        _misses = meter.CreateCounter<long>("catalog.cache.misses", description: "Reads not found in Redis, loaded from PostgreSQL.");
        _populations = meter.CreateCounter<long>("catalog.cache.populations", description: "Successful DTO cache fills.");
        _coalesced = meter.CreateCounter<long>("catalog.cache.coalesced", description: "Reads that joined an in-process cache operation.");
        _bypasses = meter.CreateCounter<long>("catalog.cache.bypasses", description: "Reads served from PostgreSQL because caching is disabled.");
        _errors = meter.CreateCounter<long>("catalog.cache.errors", description: "Failed Redis operations of the data cache.");
        _fallbacks = meter.CreateCounter<long>("catalog.cache.fallbacks", description: "Reads served from PostgreSQL because Redis failed or was unreachable.");
        _invalidations = meter.CreateCounter<long>("catalog.cache.invalidations", description: "Cache scopes invalidated after committed writes.");
        _duration = meter.CreateHistogram<double>("catalog.cache.operation.duration", unit: "ms", description: "Duration of Redis cache operations.");
        _rateLimitRejections = meter.CreateCounter<long>("catalog.ratelimit.rejections", description: "Requests rejected with 429.");
        _rateLimitUnavailable = meter.CreateCounter<long>("catalog.ratelimit.unavailable", description: "Requests rejected with 503 because the shared quota could not be checked.");
    }

    public void Hit(CacheResource resource) => _hits.Add(1, Resource(resource));

    public void Miss(CacheResource resource) => _misses.Add(1, Resource(resource));

    public void Populated(CacheResource resource) => _populations.Add(1, Resource(resource));

    public void Coalesced(CacheResource resource) => _coalesced.Add(1, Resource(resource));

    public void Bypass(CacheResource resource) => _bypasses.Add(1, Resource(resource));

    public void Fallback(CacheResource resource) => _fallbacks.Add(1, Resource(resource));

    public void Error(string operation) => _errors.Add(1, new KeyValuePair<string, object?>("operation", operation));

    public void Invalidated(int scopes) => _invalidations.Add(scopes);

    public void Duration(string operation, TimeSpan elapsed) =>
        _duration.Record(elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("operation", operation));

    public void RateLimitRejected(string policy) => _rateLimitRejections.Add(1, new KeyValuePair<string, object?>("policy", policy));

    public void RateLimitUnavailable(string policy) => _rateLimitUnavailable.Add(1, new KeyValuePair<string, object?>("policy", policy));

    private static KeyValuePair<string, object?> Resource(CacheResource resource) => new("resource", resource switch
    {
        CacheResource.Category => "category",
        CacheResource.Product => "product",
        CacheResource.ProductQuery => "product_query",
        _ => "other",
    });
}
