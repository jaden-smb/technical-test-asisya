using Asisya.Application.Common;
using Asisya.Domain.Products;

namespace Asisya.Application.Products;

internal static class ProductRequestValidator
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxPage = 1_000_000;
    public const int MaxSearchLength = 100;

    public static ProductData ValidateSave(SaveProductRequest request) =>
        ValidateWrite(request.ProductName, request.CategoryId, request.QuantityPerUnit, request.UnitPrice,
            request.UnitsInStock ?? 0, request.UnitsOnOrder ?? 0, request.ReorderLevel ?? 0, request.Discontinued ?? false);

    public static ProductData ValidateUpdate(UpdateProductRequest request) =>
        ValidateWrite(request.ProductName, request.CategoryId, request.QuantityPerUnit, request.UnitPrice,
            request.UnitsInStock, request.UnitsOnOrder, request.ReorderLevel, request.Discontinued);

    private static ProductData ValidateWrite(
        string? productName, int? categoryId, string? quantityPerUnit, decimal? unitPrice,
        int unitsInStock, int unitsOnOrder, int reorderLevel, bool discontinued)
    {
        var errors = new ValidationErrors();
        var name = productName?.Trim() ?? string.Empty;

        errors.AddIf(name.Length == 0, "productName", "Product name is required.")
              .AddNullCharacterError(name, "productName")
              .AddNullCharacterError(quantityPerUnit, "quantityPerUnit")
              .AddIf(name.Length > Product.NameMaxLength, "productName",
                  $"Product name must be at most {Product.NameMaxLength} characters.")
              .AddIf(categoryId is null or <= 0, "categoryId", "A valid category is required.")
              .AddIf(quantityPerUnit?.Trim().Length > Product.QuantityPerUnitMaxLength, "quantityPerUnit",
                  $"Quantity per unit must be at most {Product.QuantityPerUnitMaxLength} characters.")
              .AddIf(unitPrice is null, "unitPrice", "Unit price is required.")
              .AddIf(unitPrice < 0, "unitPrice", "Unit price cannot be negative.")
              .AddIf(unitPrice > Product.MaxUnitPrice, "unitPrice",
                  $"Unit price cannot exceed {Product.MaxUnitPrice}.")
              .AddIf(unitPrice is { } price && decimal.Round(price, Product.PriceScale) != price, "unitPrice",
                  $"Unit price supports at most {Product.PriceScale} decimal places.")
              .AddIf(unitsInStock < 0, "unitsInStock", "Units in stock cannot be negative.")
              .AddIf(unitsOnOrder < 0, "unitsOnOrder", "Units on order cannot be negative.")
              .AddIf(reorderLevel < 0, "reorderLevel", "Reorder level cannot be negative.");

        errors.ThrowIfAny();

        return new ProductData(name, categoryId!.Value, quantityPerUnit, unitPrice!.Value,
            unitsInStock, unitsOnOrder, reorderLevel, discontinued);
    }

    public static ProductSearchCriteria ValidateQuery(ProductListQuery query)
    {
        var errors = new ValidationErrors();
        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? DefaultPageSize;
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var sortBy = ProductSortField.Id;
        var descending = false;

        errors.AddIf(page is < 1 or > MaxPage, "page", $"Page must be between 1 and {MaxPage}.")
              .AddIf(pageSize is < 1 or > MaxPageSize, "pageSize", $"Page size must be between 1 and {MaxPageSize}.")
              .AddIf(query.CategoryId <= 0, "categoryId", "Category id must be a positive integer.")
              .AddNullCharacterError(search, "search")
              .AddIf(search?.Length > MaxSearchLength, "search", $"Search must be at most {MaxSearchLength} characters.")
              .AddIf(query.MinPrice < 0, "minPrice", "Minimum price cannot be negative.")
              .AddIf(query.MaxPrice < 0, "maxPrice", "Maximum price cannot be negative.")
              .AddIf(query.MinPrice > query.MaxPrice, "minPrice", "Minimum price cannot exceed maximum price.");

        if (!string.IsNullOrWhiteSpace(query.SortBy) && !ProductListQuery.TryParseSortField(query.SortBy.Trim(), out sortBy))
        {
            errors.Add("sortBy", $"Sort field must be one of: {string.Join(", ", ProductListQuery.SortFieldNames)}.");
        }

        if (!string.IsNullOrWhiteSpace(query.SortDirection))
        {
            var direction = query.SortDirection.Trim();
            descending = direction.Equals("desc", StringComparison.OrdinalIgnoreCase);
            errors.AddIf(!descending && !direction.Equals("asc", StringComparison.OrdinalIgnoreCase),
                "sortDirection", "Sort direction must be 'asc' or 'desc'.");
        }

        errors.ThrowIfAny();

        return new ProductSearchCriteria(
            page, pageSize, query.CategoryId, search, query.MinPrice, query.MaxPrice, query.Discontinued, sortBy, descending);
    }
}
