using StackExchange.Redis;

namespace Asisya.Infrastructure.Redis;

internal static class RedisFailures
{
    /// <summary>
    /// Failures of the optional Redis dependency (connection, timeout, server errors such as OOM under
    /// <c>noeviction</c>), which callers degrade around. Anything else is a bug and propagates.
    /// </summary>
    public static bool IsRedisFailure(Exception exception) => exception is RedisException or TimeoutException;
}

/// <summary>
/// Lets one failure log through per interval and counts the rest, so a Redis outage under load produces a warning
/// every 30 seconds (with the number suppressed) instead of one per request.
/// </summary>
internal sealed class FailureLogThrottle(TimeSpan interval)
{
    private readonly long _intervalMs = (long)interval.TotalMilliseconds;
    private long _nextAllowedAt;
    private int _suppressed;

    public FailureLogThrottle()
        : this(TimeSpan.FromSeconds(30))
    {
    }

    public bool TryEnter(out int suppressed)
    {
        var now = Environment.TickCount64;
        var next = Interlocked.Read(ref _nextAllowedAt);
        if (now >= next && Interlocked.CompareExchange(ref _nextAllowedAt, now + _intervalMs, next) == next)
        {
            suppressed = Interlocked.Exchange(ref _suppressed, 0);
            return true;
        }

        Interlocked.Increment(ref _suppressed);
        suppressed = 0;
        return false;
    }
}
