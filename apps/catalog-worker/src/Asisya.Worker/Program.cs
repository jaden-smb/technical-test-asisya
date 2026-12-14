using Asisya.Application;
using Asisya.Infrastructure;
using Asisya.Worker.DependencyInjection;

namespace Asisya.Worker;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Services
            .AddApplication()
            .AddPersistence(builder.Configuration)
            .AddCatalogWorker(builder.Configuration);

        await builder.Build().RunAsync();
    }
}
