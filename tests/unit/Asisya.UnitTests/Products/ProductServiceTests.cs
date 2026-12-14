using Asisya.Application.Abstractions;
using Asisya.Application.Categories;
using Asisya.Application.Common;
using Asisya.Application.Products;
using Asisya.Domain.Products;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Asisya.UnitTests.Products;

public sealed class ProductServiceTests
{
    private readonly IProductRepository _products = Substitute.For<IProductRepository>();
    private readonly ICategoryRepository _categories = Substitute.For<ICategoryRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly ProductService _service;

    public ProductServiceTests()
    {
        _service = new ProductService(_products, _categories, _unitOfWork, Substitute.For<ICatalogCache>(), NullLogger<ProductService>.Instance);
    }

    private static SaveProductRequest ValidRequest(int categoryId = 1) =>
        new("HPE ProLiant DL380", categoryId, "1 unit", 4500m, null, null, null, null);

    [Fact]
    public async Task Create_with_unknown_category_fails_validation_and_persists_nothing()
    {
        _categories.GetAsync(99, Arg.Any<CancellationToken>()).Returns((CategoryDto?)null);

        var ex = await Assert.ThrowsAsync<RequestValidationException>(() =>
            _service.CreateAsync(ValidRequest(99), TestContext.Current.CancellationToken));

        Assert.Contains("categoryId", ex.Errors.Keys);
        _products.DidNotReceive().Add(Arg.Any<Product>());
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Create_persists_a_product_with_defaults_for_omitted_fields()
    {
        _categories.GetAsync(1, Arg.Any<CancellationToken>()).Returns(new CategoryDto(1, "SERVIDORES", null, null));
        Product? added = null;
        _products.Add(Arg.Do<Product>(product => added = product));

        await _service.CreateAsync(ValidRequest(), TestContext.Current.CancellationToken);

        Assert.NotNull(added);
        Assert.Equal("HPE ProLiant DL380", added.Name);
        Assert.Equal(4500m, added.UnitPrice);
        Assert.Equal(1, added.CategoryId);
        Assert.Equal(0, added.UnitsInStock);
        Assert.Equal(0, added.UnitsOnOrder);
        Assert.Equal(0, added.ReorderLevel);
        Assert.False(added.Discontinued);
        _products.Received(1).Add(Arg.Any<Product>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Create_reports_every_invalid_field_before_looking_up_the_category()
    {
        var request = new SaveProductRequest(" ", null, null, -1m, -1, -1, -1, null);

        var ex = await Assert.ThrowsAsync<RequestValidationException>(() =>
            _service.CreateAsync(request, TestContext.Current.CancellationToken));

        Assert.Equal(
            ["categoryId", "productName", "reorderLevel", "unitPrice", "unitsInStock", "unitsOnOrder"],
            ex.Errors.Keys.Order());
        await _categories.DidNotReceive().GetAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Search_reports_invalid_paging_sort_and_price_fields_together()
    {
        var query = new ProductListQuery { Page = 0, PageSize = 101, SortBy = "unknown", SortDirection = "sideways", MinPrice = -5m };

        var ex = await Assert.ThrowsAsync<RequestValidationException>(() =>
            _service.SearchAsync(query, TestContext.Current.CancellationToken));

        Assert.Equal(["minPrice", "page", "pageSize", "sortBy", "sortDirection"], ex.Errors.Keys.Order());
    }
}
