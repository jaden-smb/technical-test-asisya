using System.Net.Sockets;
using Asisya.Application.Abstractions;
using Asisya.Application.Auth;
using Asisya.Domain.Users;
using Asisya.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Asisya.Infrastructure.Persistence;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";
    public bool ApplyMigrationsOnStartup { get; set; }
}

public sealed class SeedUserOptions
{
    public const string SectionName = "SeedUser";
    public const int MinimumPasswordLength = 12;

    public string? Username { get; set; }

    public string? Password { get; set; }
}

public sealed partial class DatabaseInitializer(
    AsisyaDbContext db,
    IUserRepository users,
    IPasswordHasher passwordHasher,
    IOptions<DatabaseOptions> databaseOptions,
    IOptions<SeedUserOptions> seedUserOptions,
    TimeProvider timeProvider,
    ILogger<DatabaseInitializer> logger)
{
    private const int MaxConnectAttempts = 10;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (databaseOptions.Value.ApplyMigrationsOnStartup)
        {
            await MigrateWithRetryAsync(cancellationToken);
        }

        await SeedUserAsync(cancellationToken);
    }

    private async Task MigrateWithRetryAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                LogApplyingMigrations(attempt);

                await db.Database.MigrateAsync(cancellationToken);
                LogMigrationsApplied();
                return;
            }
            catch (Exception ex) when (IsTransientConnectionError(ex) && attempt < MaxConnectAttempts)
            {
                LogDatabaseUnavailable(ex, attempt, MaxConnectAttempts);
                await Task.Delay(RetryDelay, cancellationToken);
            }
        }
    }

    private async Task SeedUserAsync(CancellationToken cancellationToken)
    {
        var seed = seedUserOptions.Value;
        if (string.IsNullOrWhiteSpace(seed.Username) || string.IsNullOrEmpty(seed.Password))
        {
            return;
        }

        if (seed.Password.Length is < SeedUserOptions.MinimumPasswordLength or > AuthService.PasswordMaxLength)
        {
            throw new InvalidOperationException(
                $"SeedUser:Password must be between {SeedUserOptions.MinimumPasswordLength} and {AuthService.PasswordMaxLength} characters.");
        }

        var username = User.NormalizeUsername(seed.Username);
        if (await users.FindByUsernameAsync(username, cancellationToken) is not null)
        {
            return;
        }

        var user = User.Create(username, passwordHasher.Hash(seed.Password), timeProvider.GetUtcNow());
        users.Add(user);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: UserConfiguration.UsernameIndexName,
        })
        {
            db.Entry(user).State = EntityState.Detached;
            return;
        }

        LogUserSeeded(username);
    }

    private static bool IsTransientConnectionError(Exception ex) =>
        ex is NpgsqlException { IsTransient: true } or SocketException || ex.InnerException is SocketException;

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying database migrations (attempt {Attempt})")]
    private partial void LogApplyingMigrations(int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database migrations are up to date")]
    private partial void LogMigrationsApplied();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Database unavailable (attempt {Attempt}/{MaxAttempts}); retrying")]
    private partial void LogDatabaseUnavailable(Exception ex, int attempt, int maxAttempts);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded user '{Username}' from configuration")]
    private partial void LogUserSeeded(string username);
}
