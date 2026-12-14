using Asisya.Application.Auth;
using Asisya.Application.Categories;
using Asisya.Application.Products;
using Asisya.Application.Products.BulkGeneration;
using Microsoft.Extensions.DependencyInjection;

namespace Asisya.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<CategoryService>();
        services.AddScoped<ProductService>();
        services.AddScoped<ProductBulkGenerationService>();
        services.AddScoped<BulkGenerationJobService>();
        services.AddScoped<BulkGenerationJobProcessor>();
        services.AddScoped<AuthService>();
        return services;
    }
}
