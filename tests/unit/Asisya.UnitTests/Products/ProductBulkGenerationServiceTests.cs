using Asisya.Application.Abstractions;
using Asisya.Application.Categories;
using Asisya.Application.Common;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Domain.Products;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Asisya.UnitTests.Products;

public sealed class ProductBulkGenerationServiceTests
{
    private readonly ICategoryRepository _categories = Substitute.For<ICategoryRepository>();
    private readonly IProductBulkWriter _writer = Substitute.For<IProductBulkWriter>();
    private readonly ProductBulkGenerationService _service;

    public ProductBulkGenerationServiceTests()
    {
        var options = Options.Create(new BulkGenerationOptions { MaxProductsPerRequest = 101, MaxCategoriesPerRequest = 2 });
        _service = new ProductBulkGenerationService(_categories, _writer, options, Substitute.For<ICatalogCache>(),
            NullLogger<ProductBulkGenerationService>.Instance);
    }

    [Theory]
    [InlineData(null, new int[0])]
    [InlineData(0, new[] { 0 })]
    [InlineData(102, new[] { 1, 2, 3 })]
    public async Task Rejects_invalid_counts_and_category_sets_before_writing(int? count, int[] categoryIds)
    {
        var ex = await Assert.ThrowsAsync<RequestValidationException>(() =>
            _service.GenerateAsync(new GenerateProductsRequest(count, categoryIds, null), TestContext.Current.CancellationToken));

        Assert.Equal(["categoryIds", "count"], ex.Errors.Keys.Order());
        await _writer.DidNotReceive().InsertAsync(Arg.Any<IEnumerable<Product>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Validates_category_existence_before_writing()
    {
        _categories.GetReferencesAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns([new CategoryReference(1, "SERVIDORES")]);

        var ex = await Assert.ThrowsAsync<RequestValidationException>(() =>
            _service.GenerateAsync(new GenerateProductsRequest(10, [1, 2], null), TestContext.Current.CancellationToken));

        Assert.Contains("2", ex.Errors["categoryIds"][0], StringComparison.Ordinal);
        await _writer.DidNotReceive().InsertAsync(Arg.Any<IEnumerable<Product>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Streams_the_requested_number_of_products_across_categories()
    {
        _categories.GetReferencesAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns([new CategoryReference(2, "CLOUD"), new CategoryReference(1, "SERVIDORES")]);
        List<Product>? written = null;
        _writer.InsertAsync(Arg.Do<IEnumerable<Product>>(p => written = p.ToList()), Arg.Any<CancellationToken>())
            .Returns(_ => written!.Count);

        var result = await _service.GenerateAsync(new GenerateProductsRequest(101, [1, 2, 1], 42), TestContext.Current.CancellationToken);

        Assert.NotNull(written);
        Assert.Equal(101, written.Count);
        Assert.Equal(101, result.InsertedCount);
        Assert.Equal(42, result.Seed);
        Assert.Equal([1, 2], result.Categories.Select(c => c.CategoryId)); // duplicates removed, request order kept
        Assert.Equal(51, written.Count(p => p.CategoryId == 1));
        Assert.Equal(50, written.Count(p => p.CategoryId == 2));
    }
}
