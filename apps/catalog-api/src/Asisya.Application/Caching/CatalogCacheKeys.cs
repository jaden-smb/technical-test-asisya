using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Asisya.Application.Abstractions;
using Asisya.Application.Products;

namespace Asisya.Application.Caching;

public static class CatalogCacheKeys
{
    public const int MaxCachedQueryPage = 3;

    public static CacheScope Categories { get; } = new("categories");

    public static CacheScope ProductQueries { get; } = new("products:query");

    public static CacheKey CategoryList { get; } = new(CacheResource.Category, Categories, "list");

    public static CacheScope Product(int productId) =>
        new(string.Create(CultureInfo.InvariantCulture, $"products:{productId}"));

    public static CacheKey Category(int categoryId) =>
        new(CacheResource.Category, Categories, categoryId.ToString(CultureInfo.InvariantCulture));

    public static CacheKey ProductDetails(int productId) => new(CacheResource.Product, Product(productId), "details");

    public static CacheKey? ProductQuery(ProductSearchCriteria criteria)
    {
        if (criteria.Search is not null || criteria.MinPrice is not null || criteria.MaxPrice is not null
            || criteria.CategoryId is not null || criteria.Discontinued is not null
            || criteria.Page > MaxCachedQueryPage || criteria.PageSize is not (10 or 25 or 50 or 100))
        {
            return null;
        }

        var canonical = string.Create(CultureInfo.InvariantCulture,
            $"v1|sort={criteria.SortBy}|desc={criteria.Descending}|page={criteria.Page}|size={criteria.PageSize}");
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)).AsSpan(0, 16));
        return new CacheKey(CacheResource.ProductQuery, ProductQueries, hash);
    }
}
