using System.Diagnostics;
using System.Threading.RateLimiting;
using Asisya.Infrastructure.Diagnostics;
using Asisya.Infrastructure.Redis;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Asisya.Infrastructure.RateLimiting;

public sealed class DistributedRateLimitingOptions
{
    public const string SectionName = "DistributedRateLimiting";
    public bool Enabled { get; set; }
}

public sealed partial class RedisRateLimiterFactory
{
    public static MetadataName<bool> UnavailableMetadata { get; } = MetadataName.Create<bool>("shared-quota-unavailable");

    // A window begins on its first request. Do not increment rejected requests or extend an active window.
    internal const string FixedWindowScript = """
        local count = tonumber(redis.call('GET', KEYS[1]) or '0')
        local ttl = redis.call('PTTL', KEYS[1])
        if ttl < 0 then
          redis.call('SET', KEYS[1], ARGV[1], 'PX', ARGV[3])
          return 0
        end
        if count + tonumber(ARGV[1]) > tonumber(ARGV[2]) then
          return math.max(1, ttl)
        end
        redis.call('INCRBY', KEYS[1], ARGV[1])
        return 0
        """;

    private readonly RedisConnection _redis;
    private readonly RedisKeys _keys;
    private readonly CatalogMetrics _metrics;
    private readonly ILogger<RedisRateLimiterFactory> _logger;
    private readonly FailureLogThrottle _failureLog = new();

    internal RedisRateLimiterFactory(RedisConnection redis, RedisKeys keys, CatalogMetrics metrics, ILogger<RedisRateLimiterFactory> logger)
    {
        _redis = redis;
        _keys = keys;
        _metrics = metrics;
        _logger = logger;
    }

    public RateLimitPartition<string> Partition(string policy, string identity, int limit, TimeSpan window) =>
        RateLimitPartition.Get(identity, value => new Limiter(this, policy, _keys.RateLimit(policy, value), limit, window));

    private sealed class Limiter(RedisRateLimiterFactory owner, string policy, RedisKey key, int limit, TimeSpan window) : RateLimiter
    {
        private long _lastUsed = Stopwatch.GetTimestamp();

        public override TimeSpan? IdleDuration
        {
            get
            {
                var idle = Stopwatch.GetElapsedTime(Volatile.Read(ref _lastUsed));
                return idle >= window ? idle : null;
            }
        }
        public override RateLimiterStatistics? GetStatistics() => null;

        // ASP.NET Core tries this first, then calls AcquireAsync. Never block a request thread on Redis.
        protected override RateLimitLease AttemptAcquireCore(int permitCount) => Lease.Deferred;

        protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
        {
            Volatile.Write(ref _lastUsed, Stopwatch.GetTimestamp());
            ArgumentOutOfRangeException.ThrowIfGreaterThan(permitCount, limit);

            try
            {
                if (await owner._redis.GetDatabaseAsync() is { } db)
                {
                    var retryMs = (long)await db.ScriptEvaluateAsync(FixedWindowScript, [key],
                        [permitCount, limit, (long)window.TotalMilliseconds]).WaitAsync(cancellationToken);
                    return Decide(TimeSpan.FromMilliseconds(retryMs));
                }
            }
            catch (Exception ex) when (RedisFailures.IsRedisFailure(ex))
            {
                if (owner._failureLog.TryEnter(out var suppressed))
                {
                    owner.LogUnavailable(ex.GetType().Name, suppressed);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            owner._metrics.RateLimitUnavailable(policy);
            return Lease.Unavailable;
        }

        private Lease Decide(TimeSpan retryAfter)
        {
            if (retryAfter == TimeSpan.Zero)
            {
                return Lease.Acquired;
            }

            owner._metrics.RateLimitRejected(policy);
            return new Lease(false, retryAfter);
        }
    }

    private sealed class Lease(bool acquired, TimeSpan? retryAfter = null, bool unavailable = false) : RateLimitLease
    {
        public static readonly Lease Acquired = new(true);
        public static readonly Lease Deferred = new(false);
        public static readonly Lease Unavailable = new(false, unavailable: true);
        public override bool IsAcquired => acquired;
        public override IEnumerable<string> MetadataNames =>
            unavailable ? [UnavailableMetadata.Name] : retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = metadataName == UnavailableMetadata.Name && unavailable ? true
                : metadataName == MetadataName.RetryAfter.Name ? retryAfter : null;
            return metadata is not null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Redis rate limiting failed ({ErrorType}); refusing requests whose quota cannot be checked. Suppressed {Suppressed} similar failures")]
    private partial void LogUnavailable(string errorType, int suppressed);
}
