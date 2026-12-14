namespace Asisya.Application.Categories;

public sealed record CreateCategoryRequest(string? CategoryName, string? Description, string? Picture);

public sealed record CategoryDto(int CategoryId, string CategoryName, string? Description, string? PictureUrl);

public sealed record CategoryReference(int CategoryId, string CategoryName);

public sealed record CategoryPicture(byte[] Content, string ContentType);

public static class CategoryPictureUrl
{
    public static string For(int categoryId) => $"/Categories/{categoryId}/picture";
}
