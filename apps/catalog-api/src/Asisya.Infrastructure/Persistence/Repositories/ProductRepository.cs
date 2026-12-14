using System.Data;
using Asisya.Application.Abstractions;
using Asisya.Application.Categories;
using Asisya.Application.Common;
using Asisya.Application.Products;
using Asisya.Domain.Products;
using Microsoft.EntityFrameworkCore;

namespace Asisya.Infrastructure.Persistence.Repositories;

internal sealed class ProductRepository(AsisyaDbContext db) : IProductRepository
{
    private const string LikeEscapeCharacter = "\\";

    public Task<Product?> FindAsync(int id, CancellationToken cancellationToken) =>
        db.Products.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    public async Task<VersionedProduct?> GetDetailsAsync(int id, CancellationToken cancellationToken)
    {
        var row = await db.Products.AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new
            {
                Product = new ProductDetailsDto(
                    p.Id, p.Name, p.QuantityPerUnit, p.UnitPrice, p.UnitsInStock, p.UnitsOnOrder, p.ReorderLevel,
                    p.Discontinued, new ProductCategoryDto(p.CategoryId, p.Category!.Name, p.Category.Description, null)),
                HasPicture = p.Category.Picture != null,
                p.Version,
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            return null;
        }

        var details = row.HasPicture
            ? row.Product with { Category = row.Product.Category with { PictureUrl = CategoryPictureUrl.For(row.Product.Category.CategoryId) } }
            : row.Product;
        return new VersionedProduct(details, row.Version);
    }

    public async Task<PagedResult<ProductListItemDto>> SearchAsync(ProductSearchCriteria criteria, CancellationToken cancellationToken)
    {
        var query = db.Products.AsNoTracking();

        if (criteria.CategoryId is { } categoryId)
        {
            query = query.Where(p => p.CategoryId == categoryId);
        }

        if (criteria.Search is { } search)
        {
            var pattern = $"%{EscapeLikePattern(search)}%";
            query = query.Where(p => EF.Functions.ILike(p.Name, pattern, LikeEscapeCharacter));
        }

        if (criteria.MinPrice is { } minPrice)
        {
            query = query.Where(p => p.UnitPrice >= minPrice);
        }

        if (criteria.MaxPrice is { } maxPrice)
        {
            query = query.Where(p => p.UnitPrice <= maxPrice);
        }

        if (criteria.Discontinued is { } discontinued)
        {
            query = query.Where(p => p.Discontinued == discontinued);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var totalCount = await query.CountAsync(cancellationToken);
        var offset = (criteria.Page - 1) * criteria.PageSize;
        if (offset >= totalCount)
        {
            await transaction.CommitAsync(cancellationToken);
            return new PagedResult<ProductListItemDto>([], criteria.Page, criteria.PageSize, totalCount);
        }

        var items = await ApplySorting(query, criteria.SortBy, criteria.Descending)
            .Skip(offset)
            .Take(criteria.PageSize)
            .Select(p => new ProductListItemDto(
                p.Id, p.Name, p.CategoryId, p.Category!.Name, p.QuantityPerUnit, p.UnitPrice,
                p.UnitsInStock, p.UnitsOnOrder, p.ReorderLevel, p.Discontinued))
            .ToListAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return new PagedResult<ProductListItemDto>(items, criteria.Page, criteria.PageSize, totalCount);
    }

    public void Add(Product product) => db.Products.Add(product);

    public void Replace(Product product) => db.Products.Update(product);

    public void Remove(Product product) => db.Products.Remove(product);

    private static IOrderedQueryable<Product> ApplySorting(IQueryable<Product> query, ProductSortField sortBy, bool descending)
    {
        var ordered = sortBy switch
        {
            ProductSortField.Name => descending ? query.OrderByDescending(p => p.Name) : query.OrderBy(p => p.Name),
            ProductSortField.Price => descending ? query.OrderByDescending(p => p.UnitPrice) : query.OrderBy(p => p.UnitPrice),
            ProductSortField.Stock => descending ? query.OrderByDescending(p => p.UnitsInStock) : query.OrderBy(p => p.UnitsInStock),
            ProductSortField.Category => descending ? query.OrderByDescending(p => p.Category!.Name) : query.OrderBy(p => p.Category!.Name),
            _ => descending ? query.OrderByDescending(p => p.Id) : query.OrderBy(p => p.Id),
        };

        return descending ? ordered.ThenByDescending(p => p.Id) : ordered.ThenBy(p => p.Id);
    }

    private static string EscapeLikePattern(string value) =>
        value.Replace(LikeEscapeCharacter, LikeEscapeCharacter + LikeEscapeCharacter, StringComparison.Ordinal)
             .Replace("%", LikeEscapeCharacter + "%", StringComparison.Ordinal)
             .Replace("_", LikeEscapeCharacter + "_", StringComparison.Ordinal);
}
