using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Asisya.Infrastructure.Redis;

/// <summary>
/// Owns the process-wide <see cref="IConnectionMultiplexer"/> (one multiplexed connection, as the client recommends;
/// never one per request). The client reconnects in the background, and while disconnected commands fail
/// immediately (<see cref="BacklogPolicy.FailFast"/>) instead of queueing.
/// </summary>
internal sealed partial class RedisConnection : IDisposable, IAsyncDisposable
{
    private readonly Func<Task<IConnectionMultiplexer>> _connect;
    private readonly ILogger<RedisConnection> _logger;
    private readonly Lock _sync = new();
    private Task<IConnectionMultiplexer>? _connecting;
    private int _unavailable;
    private long _retryAfter;

    public RedisConnection(IOptions<RedisOptions> options, ILogger<RedisConnection> logger)
        : this(() => ConnectAsync(options.Value), logger)
    {
    }

    internal RedisConnection(Func<Task<IConnectionMultiplexer>> connect, ILogger<RedisConnection> logger)
    {
        _connect = connect;
        _logger = logger;
    }

    /// <summary>The database, or <c>null</c> while no connection is established.</summary>
    public async ValueTask<IDatabase?> GetDatabaseAsync()
    {
        var multiplexer = await GetMultiplexerAsync();
        return multiplexer?.IsConnected == true ? multiplexer.GetDatabase() : null;
    }

    private async ValueTask<IConnectionMultiplexer?> GetMultiplexerAsync()
    {
        Task<IConnectionMultiplexer> connecting;
        lock (_sync)
        {
            if (_connecting is null || (_connecting.IsFaulted && Environment.TickCount64 >= _retryAfter))
            {
                _connecting = ConnectAndObserveAsync();
            }

            connecting = _connecting;
        }

        try
        {
            return await connecting;
        }
        catch (Exception ex) when (RedisFailures.IsRedisFailure(ex))
        {
            return null;
        }
    }

    public async Task WarmUpAsync() => await GetMultiplexerAsync();

    public void Dispose()
    {
        if (_connecting is { IsCompletedSuccessfully: true } connecting)
        {
            connecting.Result.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connecting is { IsCompletedSuccessfully: true } connecting)
        {
            await connecting.Result.DisposeAsync();
        }
    }

    internal static ConfigurationOptions CreateConfiguration(RedisOptions options)
    {
        var configuration = new ConfigurationOptions
        {
            EndPoints = { { options.Host, options.Port } },
            Password = string.IsNullOrEmpty(options.Password) ? null : options.Password,
            ClientName = AppDomain.CurrentDomain.FriendlyName,
            AbortOnConnectFail = false,
            BacklogPolicy = BacklogPolicy.FailFast,
            ConnectTimeout = options.ConnectTimeoutMs,
            ConnectRetry = 1,
            AsyncTimeout = options.CommandTimeoutMs,
            SyncTimeout = options.CommandTimeoutMs,
            HeartbeatInterval = TimeSpan.FromMilliseconds(100),
            Ssl = options.Tls,
            ReconnectRetryPolicy = new ExponentialRetry(deltaBackOffMilliseconds: 500, maxDeltaBackOffMilliseconds: 5000),
        };
        return configuration;
    }

    private static async Task<IConnectionMultiplexer> ConnectAsync(RedisOptions options) =>
        await ConnectionMultiplexer.ConnectAsync(CreateConfiguration(options));

    private async Task<IConnectionMultiplexer> ConnectAndObserveAsync()
    {
        IConnectionMultiplexer multiplexer;
        try
        {
            multiplexer = await _connect();
        }
        catch (Exception ex) when (RedisFailures.IsRedisFailure(ex))
        {
            lock (_sync)
            {
                _retryAfter = Environment.TickCount64 + 5000;
            }

            if (Interlocked.Exchange(ref _unavailable, 1) == 0)
            {
                LogUnavailableAtStartup();
            }

            throw;
        }

        multiplexer.ConnectionFailed += (_, args) =>
        {
            if (Interlocked.Exchange(ref _unavailable, 1) == 0)
            {
                LogConnectionLost(args.FailureType);
            }
        };
        multiplexer.ConnectionRestored += (_, _) =>
        {
            if (Interlocked.Exchange(ref _unavailable, 0) == 1)
            {
                LogConnectionRestored();
            }
        };

        if (multiplexer.IsConnected)
        {
            if (Interlocked.Exchange(ref _unavailable, 0) == 1)
            {
                LogConnectionRestored();
            }
        }
        else if (Interlocked.Exchange(ref _unavailable, 1) == 0)
        {
            LogUnavailableAtStartup();
        }

        return multiplexer;
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Redis connection lost ({FailureType}); reconnecting in the background")]
    private partial void LogConnectionLost(ConnectionFailureType failureType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Redis connection restored; caching and distributed rate limiting resumed")]
    private partial void LogConnectionRestored();

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Redis is unreachable at startup; reconnecting in the background")]
    private partial void LogUnavailableAtStartup();
}

/// <summary>Connects during host startup (bounded by the connect timeout) so the first request does not pay for it.</summary>
internal sealed class RedisConnectionStarter(RedisConnection connection) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => connection.WarmUpAsync();

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Reports Redis as Degraded, never Unhealthy, so Redis outages do not remove replicas from the load balancer.
/// </summary>
internal sealed class RedisHealthCheck(RedisConnection connection) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            if (await connection.GetDatabaseAsync() is not { } database)
            {
                return HealthCheckResult.Degraded("Redis is unreachable.");
            }

            var latency = await database.PingAsync().WaitAsync(cancellationToken);
            return HealthCheckResult.Healthy("Redis is reachable.",
                new Dictionary<string, object> { ["latencyMs"] = Math.Round(latency.TotalMilliseconds, 2) });
        }
        catch (Exception ex) when (RedisFailures.IsRedisFailure(ex))
        {
            return HealthCheckResult.Degraded("Redis is not responding.");
        }
    }
}
