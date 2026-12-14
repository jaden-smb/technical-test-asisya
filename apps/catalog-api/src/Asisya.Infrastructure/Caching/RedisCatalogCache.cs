using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Asisya.Application.Abstractions;
using Asisya.Infrastructure.Diagnostics;
using Asisya.Infrastructure.Redis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Asisya.Infrastructure.Caching;

internal sealed partial class RedisCatalogCache(
    RedisConnection redis,
    RedisKeys keys,
    IOptions<CacheOptions> cacheOptions,
    CatalogMetrics metrics,
    ILogger<RedisCatalogCache> logger) : ICatalogCache
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private const string InitializeGeneration = """
        return redis.call('SET', KEYS[1], ARGV[1], 'PX', ARGV[2], 'NX', 'GET') or ARGV[1]
        """;

    private const string PopulateCurrentGeneration = """
        if redis.call('GET', KEYS[1]) == ARGV[1] then
          redis.call('SET', KEYS[2], ARGV[2], 'PX', ARGV[3])
          return 1
        end
        return 0
        """;

    private readonly CacheOptions _options = cacheOptions.Value;
    private readonly ConcurrentDictionary<RedisKey, Task> _inFlight = new();
    private readonly FailureLogThrottle _failureLog = new();

    public async Task<T> GetOrCreateAsync<T>(CacheKey key, Func<CancellationToken, Task<T>> factory, CancellationToken cancellationToken)
        where T : class?
    {
        var generationKey = keys.Generation(key.Scope);
        IDatabase? database;
        RedisValue generation = default;
        var timer = Stopwatch.GetTimestamp();
        try
        {
            database = await redis.GetDatabaseAsync();
            if (database is not null)
            {
                generation = await database.StringGetAsync(generationKey).WaitAsync(cancellationToken);
                if (generation.IsNull)
                {
                    generation = (RedisValue)await database.ScriptEvaluateAsync(InitializeGeneration,
                        [generationKey], [NewGeneration(), (long)_options.GenerationTtl.TotalMilliseconds]).WaitAsync(cancellationToken);
                }
            }
        }
        catch (Exception ex) when (RedisFailures.IsRedisFailure(ex))
        {
            ReportFailure("generation", ex.GetType().Name);
            database = null;
        }
        finally
        {
            metrics.Duration("generation", Stopwatch.GetElapsedTime(timer));
        }

        if (database is null)
        {
            metrics.Fallback(key.Resource);
            return await factory(cancellationToken);
        }

        var entryKey = keys.Entry(key, generation);
        var flight = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = _inFlight.GetOrAdd(entryKey, flight.Task);
        if (active != flight.Task)
        {
            metrics.Coalesced(key.Resource);
            try
            {
                return await ((Task<T>)active).WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return await factory(cancellationToken);
            }
        }

        try
        {
            var value = await ReadOrLoadAsync(database, generationKey, generation, entryKey, key.Resource, factory, cancellationToken);
            flight.SetResult(value);
            return value;
        }
        finally
        {
            _inFlight.TryRemove(entryKey, out _);
            flight.TrySetCanceled(CancellationToken.None);
        }
    }

    public async Task InvalidateAsync(IReadOnlyCollection<CacheScope> scopes)
    {
        var timer = Stopwatch.GetTimestamp();
        try
        {
            if (await redis.GetDatabaseAsync() is not { } database)
            {
                ReportFailure("invalidate", "Disconnected");
                return;
            }

            var generation = NewGeneration();
            await Task.WhenAll(scopes.Select(scope => database.StringSetAsync(keys.Generation(scope), generation, _options.GenerationTtl)));
            metrics.Invalidated(scopes.Count);
        }
        catch (Exception ex) when (RedisFailures.IsRedisFailure(ex))
        {
            ReportFailure("invalidate", ex.GetType().Name);
        }
        finally
        {
            metrics.Duration("invalidate", Stopwatch.GetElapsedTime(timer));
        }
    }

    private async Task<T> ReadOrLoadAsync<T>(IDatabase database, RedisKey generationKey, RedisValue generation,
        RedisKey entryKey, CacheResource resource, Func<CancellationToken, Task<T>> factory, CancellationToken token) where T : class?
    {
        var started = Stopwatch.GetTimestamp();
        var readFailed = false;
        try
        {
            var payload = await database.StringGetAsync(entryKey).WaitAsync(token);
            if (!payload.IsNull)
            {
                try
                {
                    if (JsonSerializer.Deserialize<T>(((ReadOnlyMemory<byte>)payload).Span, SerializerOptions) is { } cached)
                    {
                        metrics.Hit(resource);
                        return cached;
                    }

                    ReportFailure("deserialize", "NullPayload");
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException)
                {
                    ReportFailure("deserialize", ex.GetType().Name);
                }
            }
        }
        catch (Exception ex) when (RedisFailures.IsRedisFailure(ex))
        {
            ReportFailure("get", ex.GetType().Name);
            metrics.Fallback(resource);
            readFailed = true;
        }
        finally
        {
            metrics.Duration("get", Stopwatch.GetElapsedTime(started));
        }

        if (!readFailed)
        {
            metrics.Miss(resource);
        }

        var loadStarted = Stopwatch.GetTimestamp();
        var value = await factory(token);
        if (!readFailed && value is not null)
        {
            var timer = Stopwatch.GetTimestamp();
            try
            {
                var payload = JsonSerializer.SerializeToUtf8Bytes(value, SerializerOptions);
                var remaining = _options.ExpirationFor(resource, Random.Shared.NextDouble()) - Stopwatch.GetElapsedTime(loadStarted);
                if (remaining.TotalMilliseconds >= 1)
                {
                    var result = await database.ScriptEvaluateAsync(PopulateCurrentGeneration, [generationKey, entryKey],
                        [generation, payload, (long)remaining.TotalMilliseconds]).WaitAsync(token);
                    if ((long)result == 1)
                    {
                        metrics.Populated(resource);
                    }
                }
            }
            catch (Exception ex) when (RedisFailures.IsRedisFailure(ex) || ex is JsonException or NotSupportedException)
            {
                ReportFailure("set", ex.GetType().Name);
            }
            finally
            {
                metrics.Duration("set", Stopwatch.GetElapsedTime(timer));
            }
        }

        return value;
    }

    private static string NewGeneration() => Guid.NewGuid().ToString("N");

    private void ReportFailure(string operation, string errorType)
    {
        metrics.Error(operation);
        if (_failureLog.TryEnter(out var suppressed))
        {
            LogFailure(operation, errorType, suppressed);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Redis cache {Operation} failed ({ErrorType}); reads can use PostgreSQL and stale entries expire. Suppressed {Suppressed} similar failures")]
    private partial void LogFailure(string operation, string errorType, int suppressed);
}

internal sealed class DisabledCatalogCache(CatalogMetrics metrics) : ICatalogCache
{
    public Task<T> GetOrCreateAsync<T>(CacheKey key, Func<CancellationToken, Task<T>> factory, CancellationToken cancellationToken)
        where T : class?
    {
        metrics.Bypass(key.Resource);
        return factory(cancellationToken);
    }

    public Task InvalidateAsync(IReadOnlyCollection<CacheScope> scopes) => Task.CompletedTask;
}
