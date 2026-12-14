using System.Diagnostics.CodeAnalysis;
using Asisya.Application.Abstractions;
using Asisya.Application.Categories;
using Asisya.Domain.Categories;
using Microsoft.EntityFrameworkCore;

namespace Asisya.Infrastructure.Persistence.Repositories;

internal sealed class CategoryRepository(AsisyaDbContext db) : ICategoryRepository
{
    [SuppressMessage("Performance", "CA1862",
        Justification = "Expression is translated to SQL by EF Core; string.Equals(StringComparison) is not translatable.")]
    public Task<bool> NameExistsAsync(string name, CancellationToken cancellationToken)
    {
        var lowered = name.ToLowerInvariant();
        return db.Categories.AnyAsync(c => c.Name.ToLower() == lowered, cancellationToken);
    }

    public Task<bool> ExistsAsync(int id, CancellationToken cancellationToken) =>
        db.Categories.AnyAsync(c => c.Id == id, cancellationToken);

    public async Task<IReadOnlyList<CategoryReference>> GetReferencesAsync(
        IReadOnlyCollection<int> ids, CancellationToken cancellationToken) =>
        await db.Categories.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new CategoryReference(c.Id, c.Name))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CategoryDto>> ListAsync(CancellationToken cancellationToken) =>
        await ProjectDetails(db.Categories.AsNoTracking().OrderBy(c => c.Name)).ToListAsync(cancellationToken);

    public Task<CategoryDto?> GetAsync(int id, CancellationToken cancellationToken) =>
        ProjectDetails(db.Categories.AsNoTracking().Where(c => c.Id == id)).FirstOrDefaultAsync(cancellationToken);

    private static IQueryable<CategoryDto> ProjectDetails(IQueryable<Category> categories) =>
        categories.Select(c => new CategoryDto(c.Id, c.Name, c.Description,
            (c.Picture != null) ? CategoryPictureUrl.For(c.Id) : null));

    public Task<CategoryPicture?> GetPictureAsync(int id, CancellationToken cancellationToken) =>
        db.Categories.AsNoTracking()
            .Where(c => c.Id == id && c.Picture != null)
            .Select(c => new CategoryPicture(c.Picture!, c.PictureContentType!))
            .FirstOrDefaultAsync(cancellationToken);

    public void Add(Category category) => db.Categories.Add(category);
}
