namespace Asisya.Application.Abstractions;

public interface ICatalogCache
{
    Task<T> GetOrCreateAsync<T>(CacheKey key, Func<CancellationToken, Task<T>> factory, CancellationToken cancellationToken)
        where T : class?;

    Task InvalidateAsync(IReadOnlyCollection<CacheScope> scopes);
}

public enum CacheResource
{
    Category,
    Product,
    ProductQuery,
}

public readonly record struct CacheScope(string Name);

public readonly record struct CacheKey(CacheResource Resource, CacheScope Scope, string Item);
