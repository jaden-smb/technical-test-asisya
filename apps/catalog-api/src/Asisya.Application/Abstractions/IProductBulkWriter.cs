using Asisya.Domain.Products;

namespace Asisya.Application.Abstractions;

public interface IProductBulkWriter
{
    Task<long> InsertAsync(IEnumerable<Product> products, CancellationToken cancellationToken);

    Task<long> InsertAsync(
        IEnumerable<Product> products,
        TimeSpan lockWaitTimeout,
        Func<long, CancellationToken, Task> beforeCommit,
        CancellationToken cancellationToken);
}
