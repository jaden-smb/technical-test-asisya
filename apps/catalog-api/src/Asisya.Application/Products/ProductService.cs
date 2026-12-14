using Asisya.Application.Abstractions;
using Asisya.Application.Caching;
using Asisya.Application.Categories;
using Asisya.Application.Common;
using Asisya.Domain.Products;
using Microsoft.Extensions.Logging;

namespace Asisya.Application.Products;

public sealed partial class ProductService(
    IProductRepository products,
    ICategoryRepository categories,
    IUnitOfWork unitOfWork,
    ICatalogCache cache,
    ILogger<ProductService> logger)
{
    public Task<PagedResult<ProductListItemDto>> SearchAsync(ProductListQuery query, CancellationToken cancellationToken)
    {
        var criteria = ProductRequestValidator.ValidateQuery(query);
        return CatalogCacheKeys.ProductQuery(criteria) is { } key
            ? cache.GetOrCreateAsync(key, token => products.SearchAsync(criteria, token), cancellationToken)
            : products.SearchAsync(criteria, cancellationToken);
    }

    public async Task<VersionedProduct> GetAsync(int id, CancellationToken cancellationToken) =>
        await cache.GetOrCreateAsync(CatalogCacheKeys.ProductDetails(id), token => products.GetDetailsAsync(id, token), cancellationToken)
        ?? throw new NotFoundException("Product", id);

    public async Task<VersionedProduct> CreateAsync(SaveProductRequest request, CancellationToken cancellationToken)
    {
        var data = ProductRequestValidator.ValidateSave(request);
        var category = await GetCategoryAsync(data.CategoryId, cancellationToken);

        var product = Product.Create(data);
        products.Add(product);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        LogProductChanged(product.Id, "created");
        await cache.InvalidateAsync([CatalogCacheKeys.ProductQueries]);

        return ToVersionedProduct(product, category);
    }

    public async Task<VersionedProduct> UpdateAsync(
        int id, UpdateProductRequest request, Predicate<uint> matchesVersion, CancellationToken cancellationToken)
    {
        var data = ProductRequestValidator.ValidateUpdate(request);
        var product = await products.FindAsync(id, cancellationToken) ?? throw new NotFoundException("Product", id);
        if (!matchesVersion(product.Version))
        {
            throw new PreconditionFailedException();
        }

        var category = await GetCategoryAsync(data.CategoryId, cancellationToken);
        product.Update(data);
        products.Replace(product);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (WriteConcurrencyException ex)
        {
            throw new PreconditionFailedException(ex);
        }

        LogProductChanged(id, "updated");
        await cache.InvalidateAsync([CatalogCacheKeys.Product(id), CatalogCacheKeys.ProductQueries]);
        return ToVersionedProduct(product, category);
    }

    public async Task DeleteAsync(int id, CancellationToken cancellationToken)
    {
        var product = await products.FindAsync(id, cancellationToken) ?? throw new NotFoundException("Product", id);
        products.Remove(product);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        LogProductChanged(id, "deleted");
        await cache.InvalidateAsync([CatalogCacheKeys.Product(id), CatalogCacheKeys.ProductQueries]);
    }

    private async Task<CategoryDto> GetCategoryAsync(int categoryId, CancellationToken cancellationToken) =>
        await categories.GetAsync(categoryId, cancellationToken)
        ?? throw new RequestValidationException(new Dictionary<string, string[]>
        {
            ["categoryId"] = [$"Category {categoryId} does not exist."],
        });

    private static VersionedProduct ToVersionedProduct(Product product, CategoryDto category) =>
        new(new ProductDetailsDto(
            product.Id, product.Name, product.QuantityPerUnit, product.UnitPrice, product.UnitsInStock, product.UnitsOnOrder,
            product.ReorderLevel, product.Discontinued,
            new ProductCategoryDto(category.CategoryId, category.CategoryName, category.Description, category.PictureUrl)),
            product.Version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Product {ProductId} {Action}")]
    private partial void LogProductChanged(int productId, string action);
}
