using System.Net;
using System.Net.Http.Json;
using Asisya.Application.Categories;
using Asisya.Infrastructure.Persistence;
using Asisya.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Asisya.IntegrationTests;

public sealed class CategoryEndpointsTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(null)]
    [InlineData(TestData.PngBase64)]
    public async Task Created_categories_are_readable_and_pictures_are_public(string? picture)
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        var name = TestData.UniqueName("SERVIDORES");

        using var response = await client.PostAsJsonAsync("/Category/", new CreateCategoryRequest(name, "Rack servers", picture), _ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        var created = await response.Content.ReadFromJsonAsync<CategoryDto>(_ct);
        Assert.Equal(name, created!.CategoryName);
        Assert.Equal(picture is null ? null : $"/Categories/{created.CategoryId}/picture", created.PictureUrl);
        Assert.Equal(created, await client.GetFromJsonAsync<CategoryDto>(response.Headers.Location, _ct));

        var list = await client.GetFromJsonAsync<List<CategoryDto>>("/Categories/", _ct);
        Assert.Contains(list!, c => c == created);

        if (picture is not null)
        {
            using var publicClient = factory.CreateClient();
            using var image = await publicClient.GetAsync(created.PictureUrl, _ct);
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            Assert.Equal("image/png", image.Content.Headers.ContentType!.MediaType);
            Assert.Equal(Convert.FromBase64String(picture), await image.Content.ReadAsByteArrayAsync(_ct));
            Assert.Equal("nosniff", image.Headers.GetValues("X-Content-Type-Options").Single());
        }
    }

    [Fact]
    public async Task Get_of_missing_category_returns_404()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        using var response = await client.GetAsync($"/Categories/{int.MaxValue}", _ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Duplicate_names_are_rejected_case_insensitively_with_409()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var name = TestData.UniqueName("CLOUD");
        await TestData.CreateCategoryAsync(client, name);

        var response = await client.PostAsJsonAsync("/Category/", new CreateCategoryRequest(name.ToLowerInvariant(), null, null), _ct);

        await TestData.AssertConflictAsync(response, "duplicate_name", _ct);
    }

    [Fact]
    public async Task A_name_taken_after_the_duplicate_check_has_the_same_conflict_code()
    {
        var name = TestData.UniqueName("RACE");
        using var setupClient = await factory.CreateAuthenticatedClientAsync();
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.ConfigureDbContext<AsisyaDbContext>(options =>
                options.AddInterceptors(new InsertCategoryBeforeSave(name.ToLowerInvariant())))));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = setupClient.DefaultRequestHeaders.Authorization;

        using var response = await client.PostAsJsonAsync("/Category/", new CreateCategoryRequest(name, null, null), _ct);

        await TestData.AssertConflictAsync(response, "duplicate_name", _ct);
    }

    private sealed class InsertCategoryBeforeSave(string name) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await eventData.Context!.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO categories (category_name) VALUES ({name})", cancellationToken);
            return result;
        }
    }

    [Fact]
    public async Task Invalid_payload_returns_400_validation_problem()
    {
        var client = await factory.CreateAuthenticatedClientAsync();

        var response = await client.PostAsJsonAsync("/Category/", new CreateCategoryRequest("", null, "not-an-image"), _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        var body = await response.Content.ReadAsStringAsync(_ct);
        Assert.Contains("categoryName", body, StringComparison.Ordinal);
        Assert.Contains("picture", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_rejects_null_characters_in_category_text()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        using var response = await client.PostAsJsonAsync(
            "/Category/", new CreateCategoryRequest("Cloud\0", "Rack\0servers", null), _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(_ct);
        Assert.Equal(["categoryName", "description"], problem!.Errors.Keys.Order());
    }
}
