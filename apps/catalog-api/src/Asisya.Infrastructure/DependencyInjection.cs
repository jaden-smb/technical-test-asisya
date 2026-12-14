using Asisya.Application.Abstractions;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Infrastructure.BulkInsert;
using Asisya.Infrastructure.Caching;
using Asisya.Infrastructure.Diagnostics;
using Asisya.Infrastructure.Outbox;
using Asisya.Infrastructure.Persistence;
using Asisya.Infrastructure.Persistence.Repositories;
using Asisya.Infrastructure.RateLimiting;
using Asisya.Infrastructure.Redis;
using Asisya.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Asisya.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Database";

    /// <summary>Everything the API needs: persistence plus authentication services and startup initialisation.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPersistence(configuration);
        services.AddOptions<DistributedRateLimitingOptions>()
            .Bind(configuration.GetSection(DistributedRateLimitingOptions.SectionName)).ValidateOnStart();
        if (configuration.GetValue<bool>("DistributedRateLimiting:Enabled"))
        {
            services.AddRedis(configuration);
            services.AddSingleton(sp => new RedisRateLimiterFactory(sp.GetRequiredService<RedisConnection>(),
                sp.GetRequiredService<RedisKeys>(), sp.GetRequiredService<CatalogMetrics>(),
                sp.GetRequiredService<ILogger<RedisRateLimiterFactory>>()));
        }

        services.AddScoped<DatabaseInitializer>();

        services.AddSingleton<IPasswordHasher, IdentityPasswordHasher>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();

        services.AddSingleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>();
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateOnStart();
        services.AddOptions<DatabaseOptions>().Bind(configuration.GetSection(DatabaseOptions.SectionName));
        services.AddOptions<SeedUserOptions>().Bind(configuration.GetSection(SeedUserOptions.SectionName));

        return services;
    }

    /// <summary>
    /// Database access, bulk writing, jobs and the outbox. Used alone by the worker, which needs no JWT secrets and
    /// never migrates or seeds the database.
    /// </summary>
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string '{ConnectionStringName}' is not configured. Set ConnectionStrings__{ConnectionStringName}.");
        }

        services.AddDbContext<AsisyaDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<AsisyaDbContext>());
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IProductBulkWriter, NpgsqlProductBulkWriter>();
        services.AddScoped<IBulkGenerationJobRepository, BulkGenerationJobRepository>();
        services.AddScoped<IBulkGenerationJobLockProvider, PostgresBulkGenerationJobLockProvider>();
        services.AddScoped<IOutbox, EfOutbox>();
        services.AddScoped<OutboxStore>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddMetrics();
        services.TryAddSingleton<CatalogMetrics>();
        services.AddSingleton<IValidateOptions<CacheOptions>, CacheOptionsValidator>();
        services.AddOptions<CacheOptions>().Bind(configuration.GetSection(CacheOptions.SectionName)).ValidateOnStart();
        if (configuration.GetValue<bool>("Cache:Enabled"))
        {
            services.AddRedis(configuration);
            services.AddSingleton<ICatalogCache, RedisCatalogCache>();
        }
        else
        {
            services.AddSingleton<ICatalogCache, DisabledCatalogCache>();
        }

        services.AddOptions<BulkGenerationOptions>()
            .Bind(configuration.GetSection(BulkGenerationOptions.SectionName))
            .Validate(o => o.MaxProductsPerRequest > 0 && o.MaxCategoriesPerRequest > 0, "BulkGeneration limits must be positive.")
            .ValidateOnStart();
        services.AddOptions<BulkGenerationJobOptions>()
            .Bind(configuration.GetSection(BulkGenerationJobOptions.SectionName))
            .Validate(o => o.MaxRetryAttempts is >= 0 and <= 20, "BulkGenerationJobs:MaxRetryAttempts must be between 0 and 20.")
            .Validate(o => o.ProductLockWaitSeconds is >= 1 and <= 3600, "BulkGenerationJobs:ProductLockWaitSeconds must be between 1 and 3600.")
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OutboxOptions>, OutboxOptionsValidator>();
        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxOptions.SectionName)).ValidateOnStart();

        return services;
    }

    private static void AddRedis(this IServiceCollection services, IConfiguration configuration)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(RedisConnection)))
        {
            return;
        }

        services.AddSingleton<IValidateOptions<RedisOptions>, RedisOptionsValidator>();
        services.AddOptions<RedisOptions>().Bind(configuration.GetSection(RedisOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<RedisConnection>();
        services.AddSingleton<RedisKeys>();
        services.AddHostedService<RedisConnectionStarter>();
        services.AddHealthChecks().AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded, ["ready"]);
    }

    /// <summary>Adds the outbox backlog check; it can only degrade, never fail, the host's health.</summary>
    public static IHealthChecksBuilder AddOutboxBacklogCheck(this IHealthChecksBuilder builder, params string[] tags) =>
        builder.AddCheck<OutboxBacklogHealthCheck>("outbox", HealthStatus.Degraded, tags);
}
