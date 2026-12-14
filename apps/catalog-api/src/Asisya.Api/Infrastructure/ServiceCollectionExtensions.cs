using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Asisya.Api.Controllers;
using Asisya.Application.Products;
using Asisya.Infrastructure;
using Asisya.Infrastructure.Persistence;
using Asisya.Infrastructure.RateLimiting;
using Asisya.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Asisya.Api.Infrastructure;

internal static class ServiceCollectionExtensions
{
    public const string ReadyTag = "ready";

    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddControllers()
            .AddJsonOptions(options => options.AllowInputFormatterExceptionMessages = false)
            .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = InvalidModelStateResponse);

        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
        services.AddOpenApi(options => options
            .AddDocumentTransformer<BearerSecuritySchemeTransformer>()
            .AddOperationTransformer<ApiOperationTransformer>()
            .AddSchemaTransformer((schema, context, _) =>
            {
                if (context.JsonTypeInfo.Type == typeof(SaveProductRequest))
                {
                    schema.Description = "Product creation defaults: omitted or null stock, order and reorder quantities "
                        + "default to zero, and discontinued defaults to false. Quantity per unit is optional.";
                }

                return Task.CompletedTask;
            }));

        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            context.ProblemDetails.Instance ??= context.HttpContext.Request.Path;
            if (context.HttpContext.Items.TryGetValue(CorrelationIdMiddleware.ItemKey, out var correlationId))
            {
                context.ProblemDetails.Extensions["correlationId"] = correlationId;
            }
        });
        services.AddExceptionHandler<ApiExceptionHandler>();

        services.AddHealthChecks()
            .AddDbContextCheck<AsisyaDbContext>("database", tags: [ReadyTag])
            .AddOutboxBacklogCheck(ReadyTag);

        services.AddJwtAuthentication();
        services.AddCorsPolicy(configuration);
        services.AddTrustedProxy(configuration);
        services.AddRateLimiting(configuration);

        return services;
    }

    private static BadRequestObjectResult InvalidModelStateResponse(ActionContext context)
    {
        var factory = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();
        var problem = factory.CreateValidationProblemDetails(context.HttpContext, context.ModelState);

        var bodyParameter = problem.Errors.Keys.Any(key => key.Length == 0 || key.StartsWith('$'))
            ? context.ActionDescriptor.Parameters.FirstOrDefault(p => BindingSource.Body.Equals(p.BindingInfo?.BindingSource))
            : null;
        var errors = new Dictionary<string, string[]>(problem.Errors.Count, StringComparer.Ordinal);
        foreach (var (key, messages) in problem.Errors)
        {
            if (key == bodyParameter?.Name)
            {
                continue;
            }

            var field = NormalizeModelStateKey(key);
            errors[field] = errors.TryGetValue(field, out var previous) ? [.. previous, .. messages] : messages;
        }
        problem.Errors = errors;

        return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
    }

    private static string NormalizeModelStateKey(string key)
    {
        if (key is "" or "$")
        {
            return "body";
        }

        if (key.StartsWith("$.", StringComparison.Ordinal))
        {
            key = key[2..];
        }

        return key.Contains('.')
            ? string.Join('.', key.Split('.').Select(JsonNamingPolicy.CamelCase.ConvertName))
            : JsonNamingPolicy.CamelCase.ConvertName(key);
    }

    private static void AddJwtAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwtOptions) =>
            {
                var jwt = jwtOptions.Value;
                bearer.MapInboundClaims = false;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwt.Audience,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = JwtRegisteredClaimNames.UniqueName,
                };
            });

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    }

    private static void AddCorsPolicy(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(CorsSettings.SectionName).Get<CorsSettings>() ?? new CorsSettings();
        services.AddCors(options => options.AddPolicy(CorsSettings.PolicyName, policy => policy
            .WithOrigins(settings.AllowedOrigins)
            .WithMethods("GET", "POST", "PUT", "DELETE")
            .WithHeaders("Authorization", "Content-Type", "If-Match", BulkGenerationJobsController.IdempotencyKeyHeader,
                CorrelationIdMiddleware.HeaderName)
            .WithExposedHeaders(CorrelationIdMiddleware.HeaderName, "Location", "ETag",
                BulkGenerationJobsController.IdempotentReplayedHeader, "Retry-After")));
    }

    private static void AddTrustedProxy(this IServiceCollection services, IConfiguration configuration)
    {
        var configuredAddress = configuration["ReverseProxy:Address"];
        IPAddress? proxyAddress = null;
        if (configuredAddress is not null && !IPAddress.TryParse(configuredAddress, out proxyAddress))
        {
            throw new InvalidOperationException("ReverseProxy:Address must be a single proxy IP address.");
        }

        services.PostConfigure<ForwardedHeadersOptions>(options =>
        {
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();

            options.ForwardedHeaders = proxyAddress is null
                ? ForwardedHeaders.None
                : ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedPrefix;
            options.ForwardLimit = 1;
            if (proxyAddress is not null)
            {
                options.KnownProxies.Add(proxyAddress);
            }
        });
    }

    private static void AddRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(RateLimitSettings.SectionName).Get<RateLimitSettings>() ?? new RateLimitSettings();
        RequirePositivePermits(settings.LoginPermitsPerMinute, nameof(RateLimitSettings.LoginPermitsPerMinute));
        RequirePositivePermits(settings.BulkGenerationPermitsPerMinute, nameof(RateLimitSettings.BulkGenerationPermitsPerMinute));
        RequirePositivePermits(settings.CatalogPermitsPerMinute, nameof(RateLimitSettings.CatalogPermitsPerMinute));
        if (settings.WindowSeconds is < 1 or > 3600)
        {
            throw new InvalidOperationException("RateLimiting:WindowSeconds must be between 1 and 3600.");
        }

        var window = TimeSpan.FromSeconds(settings.WindowSeconds);
        var catalogWindow = TimeSpan.FromMinutes(1);

        static RateLimitPartition<string> Partition(HttpContext context, string policy, string identity, int permits, TimeSpan window) =>
            context.RequestServices.GetService<RedisRateLimiterFactory>() is { } distributed
                ? distributed.Partition(policy, identity, permits, window)
                : RateLimitPartition.GetFixedWindowLimiter(identity, _ => FixedWindow(permits, window));

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                var unavailable = context.Lease.TryGetMetadata(RedisRateLimiterFactory.UnavailableMetadata, out var backendUnavailable)
                    && backendUnavailable;
                var status = unavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status429TooManyRequests;
                context.HttpContext.Response.StatusCode = status;
                var problemDetails = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
                await problemDetails.TryWriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context.HttpContext,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = status,
                        Title = unavailable ? "Rate limiter unavailable" : "Too many requests",
                        Detail = unavailable ? "The shared request quota could not be checked. Retry later." : "Rate limit exceeded. Retry later.",
                    },
                });
            };

            options.AddPolicy(RateLimitSettings.LoginPolicy, context =>
                Partition(context, RateLimitSettings.LoginPolicy, ClientIp(context), settings.LoginPermitsPerMinute, window));

            options.AddPolicy(RateLimitSettings.BulkGenerationPolicy, context =>
                Partition(context, RateLimitSettings.BulkGenerationPolicy,
                    context.User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? "anonymous", settings.BulkGenerationPermitsPerMinute, window));

            options.AddPolicy(RateLimitSettings.CatalogPolicy, context =>
            {
                var subject = context.User.FindFirstValue(JwtRegisteredClaimNames.Sub);
                var identity = subject is null ? $"ip:{ClientIp(context)}" : $"user:{subject}";
                return Partition(context, RateLimitSettings.CatalogPolicy, identity, settings.CatalogPermitsPerMinute, catalogWindow);
            });
        });
    }

    private static string ClientIp(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        return (address?.IsIPv4MappedToIPv6 == true ? address.MapToIPv4() : address)?.ToString() ?? "unknown";
    }

    private static void RequirePositivePermits(int permits, string settingName)
    {
        if (permits <= 0)
        {
            throw new InvalidOperationException($"{RateLimitSettings.SectionName}:{settingName} must be positive.");
        }
    }

    private static FixedWindowRateLimiterOptions FixedWindow(int permits, TimeSpan window) => new()
    {
        PermitLimit = permits,
        Window = window,
        QueueLimit = 0,
    };
}
