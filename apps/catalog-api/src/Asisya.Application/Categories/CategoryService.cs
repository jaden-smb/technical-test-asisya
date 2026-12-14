using Asisya.Application.Abstractions;
using Asisya.Application.Caching;
using Asisya.Application.Common;
using Asisya.Domain.Categories;
using Microsoft.Extensions.Logging;

namespace Asisya.Application.Categories;

public sealed partial class CategoryService(
    ICategoryRepository categories,
    IUnitOfWork unitOfWork,
    ICatalogCache cache,
    ILogger<CategoryService> logger)
{
    public async Task<CategoryDto> CreateAsync(CreateCategoryRequest request, CancellationToken cancellationToken)
    {
        var (name, picture, contentType) = Validate(request);

        if (await categories.NameExistsAsync(name, cancellationToken))
        {
            throw new ConflictException(ConflictCodes.DuplicateName, $"A category named '{name}' already exists.");
        }

        var category = Category.Create(name, request.Description, picture, contentType);
        categories.Add(category);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        LogCategoryCreated(category.Id, category.Name);
        await cache.InvalidateAsync([CatalogCacheKeys.Categories]);

        return ToDto(category);
    }

    public Task<IReadOnlyList<CategoryDto>> ListAsync(CancellationToken cancellationToken) =>
        cache.GetOrCreateAsync(CatalogCacheKeys.CategoryList, categories.ListAsync, cancellationToken);

    public async Task<CategoryDto> GetAsync(int id, CancellationToken cancellationToken) =>
        await cache.GetOrCreateAsync(CatalogCacheKeys.Category(id), token => categories.GetAsync(id, token), cancellationToken)
        ?? throw new NotFoundException("Category", id);

    public async Task<CategoryPicture> GetPictureAsync(int id, CancellationToken cancellationToken) =>
        await categories.GetPictureAsync(id, cancellationToken)
        ?? throw new NotFoundException("Category picture", id);

    internal static CategoryDto ToDto(Category category) => new(
        category.Id,
        category.Name,
        category.Description,
        category.Picture is null ? null : CategoryPictureUrl.For(category.Id));

    private static (string Name, byte[]? Picture, string? ContentType) Validate(CreateCategoryRequest request)
    {
        var errors = new ValidationErrors();
        var name = request.CategoryName?.Trim() ?? string.Empty;

        errors.AddIf(name.Length == 0, "categoryName", "Category name is required.")
              .AddNullCharacterError(name, "categoryName")
              .AddNullCharacterError(request.Description, "description")
              .AddIf(name.Length > Category.NameMaxLength, "categoryName",
                  $"Category name must be at most {Category.NameMaxLength} characters.")
              .AddIf(request.Description?.Trim().Length > Category.DescriptionMaxLength, "description",
                  $"Description must be at most {Category.DescriptionMaxLength} characters.");

        byte[]? picture = null;
        string? contentType = null;
        if (!string.IsNullOrWhiteSpace(request.Picture))
        {
            var payload = StripDataUrlPrefix(request.Picture);

            if (payload.Length > MaxEncodedPictureLength)
            {
                errors.Add("picture", $"Picture must be at most {Category.PictureMaxBytes / 1024} KB.");
            }
            else if (!TryDecodeBase64(payload, out picture))
            {
                errors.Add("picture", "Picture must be a valid Base64 string.");
            }
            else
            {
                contentType = ImageFormatDetector.DetectContentType(picture);
                errors.AddIf(contentType is null, "picture", "Picture must be a PNG, JPEG, GIF or WebP image.");
            }
        }

        errors.ThrowIfAny();
        return (name, picture, contentType);
    }

    private const int MaxEncodedPictureLength = (Category.PictureMaxBytes + 2) / 3 * 4;

    private static string StripDataUrlPrefix(string value)
    {
        var payload = value.Trim();
        var comma = payload.IndexOf(',', StringComparison.Ordinal);
        return payload.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0
            ? payload[(comma + 1)..]
            : payload;
    }

    private static bool TryDecodeBase64(string payload, out byte[]? bytes)
    {
        var buffer = new byte[payload.Length * 3 / 4];
        if (Convert.TryFromBase64String(payload, buffer, out var written) && written > 0)
        {
            bytes = buffer[..written];
            return true;
        }

        bytes = null;
        return false;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Category {CategoryId} '{CategoryName}' created")]
    private partial void LogCategoryCreated(int categoryId, string categoryName);
}
