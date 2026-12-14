using System.Text.Json.Serialization;

namespace Asisya.Application.Products;

public sealed record SaveProductRequest(
    string? ProductName,
    int? CategoryId,
    string? QuantityPerUnit,
    decimal? UnitPrice,
    int? UnitsInStock,
    int? UnitsOnOrder,
    int? ReorderLevel,
    bool? Discontinued);

public sealed record UpdateProductRequest(
    [property: JsonRequired] string ProductName,
    [property: JsonRequired] int CategoryId,
    [property: JsonRequired] string? QuantityPerUnit,
    [property: JsonRequired] decimal UnitPrice,
    [property: JsonRequired] int UnitsInStock,
    [property: JsonRequired] int UnitsOnOrder,
    [property: JsonRequired] int ReorderLevel,
    [property: JsonRequired] bool Discontinued);

public sealed record ProductListItemDto(
    int ProductId,
    string ProductName,
    int CategoryId,
    string CategoryName,
    string? QuantityPerUnit,
    decimal UnitPrice,
    int UnitsInStock,
    int UnitsOnOrder,
    int ReorderLevel,
    bool Discontinued);

public sealed record ProductCategoryDto(int CategoryId, string CategoryName, string? Description, string? PictureUrl);

public sealed record VersionedProduct(ProductDetailsDto Details, uint Version);

public sealed record ProductDetailsDto(
    int ProductId,
    string ProductName,
    string? QuantityPerUnit,
    decimal UnitPrice,
    int UnitsInStock,
    int UnitsOnOrder,
    int ReorderLevel,
    bool Discontinued,
    ProductCategoryDto Category);

public sealed class ProductListQuery
{
    private static readonly Dictionary<string, ProductSortField> SortFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["id"] = ProductSortField.Id,
        ["name"] = ProductSortField.Name,
        ["price"] = ProductSortField.Price,
        ["stock"] = ProductSortField.Stock,
        ["category"] = ProductSortField.Category,
    };

    public static IReadOnlyCollection<string> SortFieldNames => SortFields.Keys;

    internal static bool TryParseSortField(string name, out ProductSortField field) =>
        SortFields.TryGetValue(name, out field);

    public int? Page { get; init; }

    public int? PageSize { get; init; }

    public int? CategoryId { get; init; }

    public string? Search { get; init; }

    public decimal? MinPrice { get; init; }

    public decimal? MaxPrice { get; init; }

    public bool? Discontinued { get; init; }

    public string? SortBy { get; init; }

    public string? SortDirection { get; init; }
}

public enum ProductSortField
{
    Id,
    Name,
    Price,
    Stock,
    Category,
}

public sealed record ProductSearchCriteria(
    int Page,
    int PageSize,
    int? CategoryId,
    string? Search,
    decimal? MinPrice,
    decimal? MaxPrice,
    bool? Discontinued,
    ProductSortField SortBy,
    bool Descending);
