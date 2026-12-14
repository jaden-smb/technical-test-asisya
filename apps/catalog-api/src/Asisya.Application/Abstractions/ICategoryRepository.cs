using Asisya.Application.Categories;
using Asisya.Domain.Categories;

namespace Asisya.Application.Abstractions;

public interface ICategoryRepository
{
    Task<bool> NameExistsAsync(string name, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(int id, CancellationToken cancellationToken);

    Task<IReadOnlyList<CategoryReference>> GetReferencesAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken);

    Task<IReadOnlyList<CategoryDto>> ListAsync(CancellationToken cancellationToken);

    Task<CategoryDto?> GetAsync(int id, CancellationToken cancellationToken);

    Task<CategoryPicture?> GetPictureAsync(int id, CancellationToken cancellationToken);

    void Add(Category category);
}
