using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Asisya.Application.Categories;
using Asisya.Application.Products.BulkGeneration;

namespace Asisya.IntegrationTests.Infrastructure;

internal static class TestData
{
    public const string PngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

    public static string UniqueName(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..30];

    public static async Task AssertConflictAsync(HttpResponseMessage response, string code, CancellationToken cancellationToken)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }

    public static async Task<CategoryDto> CreateCategoryAsync(HttpClient client, string? name = null, string? picture = null)
    {
        var response = await client.PostAsJsonAsync("/Category/", new CreateCategoryRequest(name ?? UniqueName("CAT"), "Test category", picture));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CategoryDto>())!;
    }

    public static async Task<GenerateProductsResult> GenerateAsync(HttpClient client, int count, params int[] categoryIds)
    {
        var response = await client.PostAsJsonAsync("/Product/", new GenerateProductsRequest(count, categoryIds, Seed: 2026));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<GenerateProductsResult>())!;
    }
}
