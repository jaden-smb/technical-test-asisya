using Asisya.Application.Abstractions;
using Asisya.Application.Categories;
using Asisya.Application.Common;
using Asisya.Domain.Categories;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Asisya.UnitTests.Categories;

public sealed class CategoryServiceTests
{
    private readonly ICategoryRepository _categories = Substitute.For<ICategoryRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly CategoryService _service;

    public CategoryServiceTests()
    {
        _service = new CategoryService(_categories, _unitOfWork, Substitute.For<ICatalogCache>(), NullLogger<CategoryService>.Instance);
    }

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 }, "image/png")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "image/jpeg")]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }, "image/gif")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50 }, "image/webp")]
    public async Task Create_accepts_supported_data_urls_and_uses_the_detected_picture_type(byte[] bytes, string contentType)
    {
        var dataUrl = "data:application/octet-stream;base64," + Convert.ToBase64String(bytes);
        Category? added = null;
        _categories.Add(Arg.Do<Category>(category => added = category));

        var result = await _service.CreateAsync(new CreateCategoryRequest("CLOUD", "Cloud services", dataUrl), TestContext.Current.CancellationToken);

        Assert.NotNull(added);
        Assert.Equal(contentType, added.PictureContentType);
        Assert.Equal(bytes, added.Picture);
        Assert.NotNull(result.PictureUrl);
        _categories.Received(1).Add(Arg.Any<Category>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("not-base64!!")]
    [InlineData("PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciLz4=")] // <svg .../> – scriptable, rejected
    public async Task Create_rejects_invalid_or_unsupported_pictures(string picture)
    {
        var ex = await Assert.ThrowsAsync<RequestValidationException>(() =>
            _service.CreateAsync(new CreateCategoryRequest("CLOUD", null, picture), TestContext.Current.CancellationToken));

        Assert.Contains("picture", ex.Errors.Keys);
    }

    [Fact]
    public async Task Create_rejects_pictures_over_the_size_limit_before_decoding()
    {
        var oversized = Convert.ToBase64String(new byte[Category.PictureMaxBytes + 3]);

        var ex = await Assert.ThrowsAsync<RequestValidationException>(() =>
            _service.CreateAsync(new CreateCategoryRequest("CLOUD", null, oversized), TestContext.Current.CancellationToken));

        Assert.Contains("KB", ex.Errors["picture"][0], StringComparison.Ordinal);
    }
}
