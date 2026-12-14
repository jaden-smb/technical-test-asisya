using Asisya.Application.Categories;

namespace Asisya.Application.Products.BulkGeneration;

public sealed record GenerateProductsRequest(int? Count, int[]? CategoryIds, int? Seed);

public sealed record GenerateProductsResult(
    int RequestedCount,
    long InsertedCount,
    IReadOnlyList<CategoryReference> Categories,
    int Seed,
    long ElapsedMilliseconds);

public sealed class BulkGenerationOptions
{
    public const string SectionName = "BulkGeneration";

    public int MaxProductsPerRequest { get; set; } = 100_000;

    public int MaxCategoriesPerRequest { get; set; } = 20;
}
