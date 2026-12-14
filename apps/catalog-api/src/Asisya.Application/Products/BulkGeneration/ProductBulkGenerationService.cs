using System.Diagnostics;
using Asisya.Application.Abstractions;
using Asisya.Application.Caching;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Asisya.Application.Products.BulkGeneration;

public sealed partial class ProductBulkGenerationService(
    ICategoryRepository categories,
    IProductBulkWriter writer,
    IOptions<BulkGenerationOptions> options,
    ICatalogCache cache,
    ILogger<ProductBulkGenerationService> logger)
{
    private readonly BulkGenerationOptions _options = options.Value;

    public async Task<GenerateProductsResult> GenerateAsync(GenerateProductsRequest request, CancellationToken cancellationToken)
    {
        var (count, categoryIds) = BulkGenerationRequestValidator.Validate(request, _options);
        var ordered = await BulkGenerationRequestValidator.ResolveCategoriesAsync(categories, categoryIds, cancellationToken);
        var seed = request.Seed ?? Random.Shared.Next();

        LogStarted(count, categoryIds, seed);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var inserted = await writer.InsertAsync(ProductDataGenerator.Generate(count, ordered, seed), cancellationToken);
            stopwatch.Stop();

            await cache.InvalidateAsync([CatalogCacheKeys.ProductQueries]);

            var rowsPerSecond = stopwatch.Elapsed.TotalSeconds > 0 ? inserted / stopwatch.Elapsed.TotalSeconds : inserted;
            LogCompleted(inserted, stopwatch.ElapsedMilliseconds, rowsPerSecond);

            return new GenerateProductsResult(count, inserted, ordered, seed, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            LogCancelled(count, stopwatch.ElapsedMilliseconds);
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Bulk product generation started: {Count} products, categories {CategoryIds}, seed {Seed}")]
    private partial void LogStarted(int count, int[] categoryIds, int seed);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Bulk product generation completed: {Inserted} rows in {ElapsedMs} ms ({RowsPerSecond:F0} rows/s)")]
    private partial void LogCompleted(long inserted, long elapsedMs, double rowsPerSecond);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Bulk product generation of {Count} products cancelled after {ElapsedMs} ms; transaction rolled back")]
    private partial void LogCancelled(int count, long elapsedMs);
}
