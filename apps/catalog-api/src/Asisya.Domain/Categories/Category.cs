using Asisya.Domain.Common;

namespace Asisya.Domain.Categories;

public sealed class Category
{
    public const int NameMaxLength = 50;
    public const int DescriptionMaxLength = 500;
    public const int PictureMaxBytes = 2 * 1024 * 1024;

    private Category()
    {
        Name = string.Empty;
    }

    public int Id { get; private set; }

    public string Name { get; private set; }

    public string? Description { get; private set; }

    public byte[]? Picture { get; private set; }

    public string? PictureContentType { get; private set; }

    public static Category Create(string name, string? description, byte[]? picture, string? pictureContentType)
    {
        var category = new Category
        {
            Name = Guard.RequiredText(name, NameMaxLength, nameof(Name)),
            Description = Guard.OptionalText(description, DescriptionMaxLength, nameof(Description)),
        };
        category.SetPicture(picture, pictureContentType);
        return category;
    }

    private void SetPicture(byte[]? picture, string? contentType)
    {
        if (picture is null || picture.Length == 0)
        {
            Picture = null;
            PictureContentType = null;
            return;
        }

        if (picture.Length > PictureMaxBytes)
        {
            throw new DomainException(nameof(Picture), $"Picture must be at most {PictureMaxBytes / 1024} KB.");
        }

        if (string.IsNullOrWhiteSpace(contentType))
        {
            throw new DomainException(nameof(Picture), "Picture content type is required when a picture is provided.");
        }

        Picture = picture;
        PictureContentType = contentType;
    }
}
