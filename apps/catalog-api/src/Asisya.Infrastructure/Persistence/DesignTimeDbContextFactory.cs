using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Asisya.Infrastructure.Persistence;

internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AsisyaDbContext>
{
    public AsisyaDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Database")
            ?? "Host=localhost;Database=asisya;Username=asisya";
        return new AsisyaDbContext(new DbContextOptionsBuilder<AsisyaDbContext>().UseNpgsql(connectionString).Options);
    }
}
