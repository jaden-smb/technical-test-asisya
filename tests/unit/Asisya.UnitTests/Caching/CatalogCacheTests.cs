using Asisya.Application.Abstractions;
using Asisya.Application.Caching;
using Asisya.Application.Products;
using Asisya.Infrastructure.Caching;
using Asisya.Infrastructure.Diagnostics;
using Asisya.Infrastructure.Redis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using StackExchange.Redis;

namespace Asisya.UnitTests.Caching;

public sealed class CatalogCacheTests
{
    [Fact]
    public void Equivalent_browse_queries_share_a_key_but_different_results_do_not()
    {
        static CacheKey? Key(ProductListQuery query) => CatalogCacheKeys.ProductQuery(ProductRequestValidator.ValidateQuery(query));
        var defaults = Key(new ProductListQuery());
        Assert.NotNull(defaults);
        Assert.Equal(defaults, Key(new ProductListQuery { Search = "  ", Page = 1, PageSize = 25, SortBy = " ID ", SortDirection = " ASC " }));
        Assert.NotEqual(defaults, Key(new ProductListQuery { Page = 2 }));
        Assert.NotEqual(defaults, Key(new ProductListQuery { SortDirection = "desc" }));
        Assert.Null(Key(new ProductListQuery { Search = "server" }));
        Assert.Null(Key(new ProductListQuery { CategoryId = 1 }));
        Assert.Null(Key(new ProductListQuery { MinPrice = 0 }));
        Assert.Null(Key(new ProductListQuery { Discontinued = false }));
        Assert.Null(Key(new ProductListQuery { Page = 4 }));
        Assert.Null(Key(new ProductListQuery { PageSize = 11 }));
    }

    [Fact]
    public void Redis_keys_isolate_resources_deployments_and_budgets_without_exposing_addresses()
    {
        var staging = new RedisKeys(Options.Create(new RedisOptions { KeyPrefix = "staging" }));
        var production = new RedisKeys(Options.Create(new RedisOptions { KeyPrefix = "production" }));
        var product = CatalogCacheKeys.ProductDetails(42);
        Assert.NotEqual(staging.Entry(product, "abc"), staging.Entry(CatalogCacheKeys.Category(42), "abc"));
        Assert.NotEqual(staging.Entry(product, "abc"), production.Entry(product, "abc"));

        const string Address = "192.0.2.25";
        var login = staging.RateLimit("login", Address);
        Assert.DoesNotContain(Address, login.ToString(), StringComparison.Ordinal);
        Assert.NotEqual(login, staging.RateLimit("bulk-generation", Address));
        Assert.NotEqual(login, production.RateLimit("login", Address));
    }

    [Theory]
    [InlineData(CacheResource.Category, 300)]
    [InlineData(CacheResource.Product, 60)]
    [InlineData(CacheResource.ProductQuery, 30)]
    public void Jitter_only_shortens_the_absolute_ttl(CacheResource resource, int seconds)
    {
        var options = new CacheOptions { ExpirationJitterPercent = 10 };
        Assert.Equal(TimeSpan.FromSeconds(seconds), options.ExpirationFor(resource, 0));
        Assert.Equal(TimeSpan.FromSeconds(seconds * 0.95), options.ExpirationFor(resource, 0.5));
    }

    [Fact]
    public async Task Disabled_cache_never_reuses_an_earlier_read()
    {
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var cache = new DisabledCatalogCache(ActivatorUtilities.CreateInstance<CatalogMetrics>(services));
        var token = TestContext.Current.CancellationToken;
        var key = CatalogCacheKeys.Category(1);
        var first = await cache.GetOrCreateAsync(key, _ => Task.FromResult("original"), token);
        var second = await cache.GetOrCreateAsync(key, _ => Task.FromResult("changed"), token);
        Assert.Equal("original", first);
        Assert.Equal("changed", second);
    }

    [Fact]
    public async Task Redis_failure_falls_back_without_logging_exception_text()
    {
        const string Secret = "secret-in-driver-error";
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var redisOptions = Options.Create(new RedisOptions { Password = Secret });
        var db = Substitute.For<IDatabase>();
        db.StringGetAsync(Arg.Any<RedisKey>()).Returns(Task.FromException<RedisValue>(new TimeoutException(Secret)));
        var multiplexer = Substitute.For<IConnectionMultiplexer>();
        multiplexer.IsConnected.Returns(true);
        multiplexer.GetDatabase().Returns(db);
        await using var connection = new RedisConnection(() => Task.FromResult(multiplexer), NullLogger<RedisConnection>.Instance);
        var logger = new RecordedLogger<RedisCatalogCache>();
        var cache = new RedisCatalogCache(connection, new RedisKeys(redisOptions), Options.Create(new CacheOptions()),
            ActivatorUtilities.CreateInstance<CatalogMetrics>(services), logger);

        var result = await cache.GetOrCreateAsync(CatalogCacheKeys.Category(1), _ => Task.FromResult("db value"),
            TestContext.Current.CancellationToken);
        Assert.Equal("db value", result);
        var log = Assert.Single(logger.Warnings);
        Assert.Contains(nameof(TimeoutException), log.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, log.Message, StringComparison.Ordinal);
        Assert.Null(log.Exception);
    }

    private sealed class RecordedLogger<T> : ILogger<T>
    {
        public List<(string Message, Exception? Exception)> Warnings { get; } = [];
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Warnings.Add((formatter(state, exception), exception));
    }
}
