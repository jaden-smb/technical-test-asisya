using System.Security.Cryptography;
using System.Text;
using Asisya.Application.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Asisya.Infrastructure.Redis;

/// <summary>
/// The only place that builds Redis key names. Layout, with the default prefix:
/// <code>
/// asisya:catalog:v1:{scope}:g{generation}:{item}   cached DTO (braces are Redis Cluster hash tags)
/// asisya:catalog:gen:{scope}                      generation of a scope
/// asisya:catalog:ratelimit:v1:{policy}:{hash}     fixed-window counter
/// </code>
/// The third segment (<c>v1</c>, <c>gen</c>, <c>ratelimit</c>) keeps cache entries, generations and
/// rate-limit counters from ever colliding. <c>v1</c> is the payload format version: bump it when a cached DTO changes
/// shape, so instances of different versions never read each other's entries. Generations are deliberately not
/// versioned, so an invalidation by either version reaches both during a rolling deployment. Rate-limit partitions
/// (client IPs, user ids) are hashed, so keys never contain them verbatim and always have the same length.
/// </summary>
internal sealed class RedisKeys(IOptions<RedisOptions> options)
{
    public const string PayloadFormatVersion = "v1";
    public const string RateLimitFormatVersion = "v1";

    private readonly string _namespace = options.Value.KeyPrefix + ":catalog";

    public RedisKey Generation(CacheScope scope) => $"{_namespace}:gen:{{{scope.Name}}}";

    public RedisKey Entry(CacheKey key, RedisValue generation) =>
        $"{_namespace}:{PayloadFormatVersion}:{{{key.Scope.Name}}}:g{generation}:{key.Item}";

    public RedisKey RateLimit(string policy, string partitionKey) =>
        $"{_namespace}:ratelimit:{RateLimitFormatVersion}:{policy}:{Hash(partitionKey)}";

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));
}
