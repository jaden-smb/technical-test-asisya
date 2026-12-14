using Asisya.Domain.Categories;
using Asisya.Domain.Common;

namespace Asisya.UnitTests.Domain;

public sealed class CategoryTests
{
    [Fact]
    public void Create_normalises_optional_fields()
    {
        var category = Category.Create(" CLOUD ", "   ", null, null);

        Assert.Equal("CLOUD", category.Name);
        Assert.Null(category.Description);
        Assert.Null(category.Picture);
        Assert.Null(category.PictureContentType);
    }

    [Fact]
    public void Create_requires_a_content_type_and_respects_the_picture_limit()
    {
        var missingType = Assert.Throws<DomainException>(() => Category.Create("CLOUD", null, [1, 2, 3], null));
        Assert.Equal(nameof(Category.Picture), missingType.PropertyName);

        var picture = new byte[Category.PictureMaxBytes + 1];
        Assert.Throws<DomainException>(() => Category.Create("CLOUD", null, picture, "image/png"));
    }
}
