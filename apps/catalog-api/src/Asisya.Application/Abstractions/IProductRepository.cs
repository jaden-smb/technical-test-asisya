using Asisya.Application.Common;
using Asisya.Application.Products;
using Asisya.Domain.Products;

namespace Asisya.Application.Abstractions;

public interface IProductRepository
{
    Task<Product?> FindAsync(int id, CancellationToken cancellationToken);

    Task<VersionedProduct?> GetDetailsAsync(int id, CancellationToken cancellationToken);

    Task<PagedResult<ProductListItemDto>> SearchAsync(ProductSearchCriteria criteria, CancellationToken cancellationToken);

    void Add(Product product);

    void Replace(Product product);

    void Remove(Product product);
}
