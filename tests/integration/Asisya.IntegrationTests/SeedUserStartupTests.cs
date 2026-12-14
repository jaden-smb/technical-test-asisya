using Asisya.Application.Abstractions;
using Asisya.Infrastructure.Persistence;
using Asisya.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Asisya.IntegrationTests;

public sealed class SeedUserStartupTests(ApiFactory factory)
{
    [Fact]
    public async Task Concurrent_startups_seed_only_one_user()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var username = $"seed-race-{Guid.NewGuid():N}";
        const string FirstPassword = "Seed-Race-Password-1";
        const string SecondPassword = "Seed-Race-Password-2";

        // Start the shared host first to migrate the database. Each competing host runs its own initializer.
        var services = factory.Services;
        using var rendezvous = new Barrier(2);
        var hasher = new RendezvousPasswordHasher(
            services.GetRequiredService<IPasswordHasher>(), rendezvous, cancellationToken);
        await using var firstHost = factory.WithWebHostBuilder(builder => ConfigureHost(builder, FirstPassword));
        await using var secondHost = factory.WithWebHostBuilder(builder => ConfigureHost(builder, SecondPassword));

        await Task.WhenAll(
            Task.Run(() => firstHost.Services, cancellationToken),
            Task.Run(() => secondHost.Services, cancellationToken));

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AsisyaDbContext>();
        var passwordHash = Assert.Single(await db.Users
            .Where(user => user.Username == username)
            .Select(user => user.PasswordHash)
            .ToListAsync(cancellationToken));
        Assert.Single(new[] { FirstPassword, SecondPassword }, password => hasher.Verify(passwordHash, password));

        void ConfigureHost(IWebHostBuilder builder, string password)
        {
            builder.UseSetting("Database:ApplyMigrationsOnStartup", "false");
            builder.UseSetting("SeedUser:Username", username);
            builder.UseSetting("SeedUser:Password", password);
            builder.ConfigureTestServices(testServices => testServices.AddSingleton<IPasswordHasher>(hasher));
        }
    }

    private sealed class RendezvousPasswordHasher(
        IPasswordHasher inner, Barrier rendezvous, CancellationToken cancellationToken) : IPasswordHasher
    {
        public string Hash(string password)
        {
            // Startup hashes only after finding no user. Neither attempt can insert until both lookups finish.
            if (!rendezvous.SignalAndWait(TimeSpan.FromSeconds(15), cancellationToken))
            {
                throw new TimeoutException("Both startup attempts did not reach seed password hashing.");
            }

            return inner.Hash(password);
        }

        public bool Verify(string passwordHash, string providedPassword) => inner.Verify(passwordHash, providedPassword);
    }
}
