using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Asisya.Application.Products;
using Asisya.Infrastructure.Persistence;
using Asisya.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Asisya.IntegrationTests;

public sealed class ProductEndpointsTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private static SaveProductRequest NewProduct(int categoryId) =>
        new("Dell PowerEdge R760 Xeon Gold 256GB", categoryId, "1 unit", 12499.90m, 8, 2, 3, false);

    [Fact]
    public async Task Create_then_get_returns_details_with_category_picture_url()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client, picture: TestData.PngBase64);

        var create = await client.PostAsJsonAsync("/Products/", NewProduct(category.CategoryId), _ct);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<ProductDetailsDto>(_ct);

        var details = await client.GetFromJsonAsync<ProductDetailsDto>(create.Headers.Location, _ct);

        Assert.Equal(created!.ProductId, details!.ProductId);
        Assert.Equal(12499.90m, details.UnitPrice);
        Assert.Equal(category.CategoryName, details.Category.CategoryName);
        Assert.Equal($"/Categories/{category.CategoryId}/picture", details.Category.PictureUrl);

        var picture = await factory.CreateClient().GetAsync(details.Category.PictureUrl, _ct);
        Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
    }

    [Theory]
    [InlineData("172.30.88.2", "https", "/api")]
    [InlineData("172.30.88.3", "http", "")]
    public async Task Create_uses_forwarded_scheme_and_prefix_only_from_the_trusted_proxy(
        string peer, string scheme, string prefix)
    {
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("ReverseProxy:Address", "172.30.88.2"));
        using var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client);
        var product = NewProduct(category.CategoryId);
        using var content = JsonContent.Create(product);
        using var body = new MemoryStream(await content.ReadAsByteArrayAsync(_ct));

        var result = await host.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
            context.Request.Method = "POST";
            context.Request.Scheme = "http";
            context.Request.Headers.Host = "localhost:8088";
            context.Request.Path = "/Products/";
            context.Request.Headers["X-Forwarded-For"] = "192.0.2.1";
            context.Request.Headers["X-Forwarded-Proto"] = "https";
            context.Request.Headers["X-Forwarded-Prefix"] = "/api";
            context.Request.Headers.Authorization = client.DefaultRequestHeaders.Authorization!.ToString();
            context.Request.ContentType = content.Headers.ContentType!.ToString();
            context.Request.Body = body;
            context.Request.ContentLength = body.Length;
        }, _ct);

        Assert.Equal((int)HttpStatusCode.Created, result.Response.StatusCode);
        var location = new Uri(result.Response.Headers.Location.ToString());
        Assert.Equal($"{scheme}://localhost:8088", location.GetLeftPart(UriPartial.Authority));
        Assert.StartsWith($"{prefix}/Products/", location.AbsolutePath, StringComparison.Ordinal);
        var details = await client.GetFromJsonAsync<ProductDetailsDto>(location.AbsolutePath[prefix.Length..], _ct);
        Assert.Equal(product.ProductName, details!.ProductName);
        Assert.Equal(category.CategoryId, details.Category.CategoryId);
    }

    [Fact]
    public async Task Create_returns_a_relationship_conflict_when_the_category_is_deleted_before_save()
    {
        using var setupClient = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(setupClient);
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.ConfigureDbContext<AsisyaDbContext>(options =>
                options.AddInterceptors(new DeleteCategoryBeforeSave(category.CategoryId)))));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = setupClient.DefaultRequestHeaders.Authorization;

        using var response = await client.PostAsJsonAsync("/Products/", NewProduct(category.CategoryId), _ct);

        await TestData.AssertConflictAsync(response, "relationship_conflict", _ct);
    }

    [Fact]
    public async Task Create_with_unknown_category_returns_400()
    {
        var client = await factory.CreateAuthenticatedClientAsync();

        var response = await client.PostAsJsonAsync("/Products/", NewProduct(int.MaxValue), _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("categoryId", await response.Content.ReadAsStringAsync(_ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"unitPrice":"abc"}""", "unitPrice")]
    [InlineData("""{"UnitPrice":"abc"}""", "unitPrice")]
    [InlineData("[]", "body")]
    [InlineData("", "body")]
    public async Task Invalid_json_body_returns_safe_problem_details(string json, string field)
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        using var request = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/Products/", request, _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync(_ct);
        Assert.DoesNotContain("SaveProductRequest", body, StringComparison.Ordinal);
        Assert.DoesNotContain("LineNumber", body, StringComparison.Ordinal);

        var problem = JsonSerializer.Deserialize<ValidationProblemDetails>(body, JsonSerializerOptions.Web);
        Assert.Equal([field], problem!.Errors.Keys);
        Assert.Equal("/Products/", problem.Instance);
        Assert.Equal(response.Headers.GetValues("X-Correlation-ID").Single(),
            Assert.IsType<JsonElement>(problem.Extensions["correlationId"]).GetString());
        Assert.True(problem.Extensions.ContainsKey("traceId"));
    }

    [Fact]
    public async Task Create_rejects_invalid_values_with_field_errors()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client);

        var response = await client.PostAsJsonAsync("/Products/", NewProduct(category.CategoryId) with { UnitPrice = -1, UnitsInStock = -5 }, _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(_ct);
        Assert.Equal(["unitPrice", "unitsInStock"], problem!.Errors.Keys.Order());
    }

    [Fact]
    public async Task Create_rejects_null_characters_in_product_text()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client);
        var request = NewProduct(category.CategoryId) with { ProductName = "Server\0", QuantityPerUnit = "1\0unit" };
        using var response = await client.PostAsJsonAsync("/Products/", request, _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(_ct);
        Assert.Equal(["productName", "quantityPerUnit"], problem!.Errors.Keys.Order());
    }

    [Fact]
    public async Task Update_replaces_fields_and_can_move_the_product_to_another_category()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var servers = await TestData.CreateCategoryAsync(client);
        var cloud = await TestData.CreateCategoryAsync(client);
        using var created = await client.PostAsJsonAsync("/Products/", NewProduct(servers.CategoryId) with { Discontinued = true }, _ct);
        created.EnsureSuccessStatusCode();

        var update = new UpdateProductRequest("AWS Managed Kubernetes", cloud.CategoryId, null, 99.5m, 0, 0, 0, false);
        using var response = await PutProductAsync(client, created.Headers.Location, update, created.Headers.ETag!.ToString());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var details = await client.GetFromJsonAsync<ProductDetailsDto>(created.Headers.Location, _ct);
        Assert.Equal("AWS Managed Kubernetes", details!.ProductName);
        Assert.Equal(99.5m, details.UnitPrice);
        Assert.Null(details.QuantityPerUnit);
        Assert.Equal(0, details.UnitsInStock);
        Assert.Equal(0, details.UnitsOnOrder);
        Assert.Equal(0, details.ReorderLevel);
        Assert.False(details.Discontinued);
        Assert.Equal(cloud.CategoryId, details.Category.CategoryId);
    }

    [Fact]
    public async Task Update_rejects_incomplete_replacement_without_changing_the_product()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client);
        using var create = await client.PostAsJsonAsync("/Products/", NewProduct(category.CategoryId), _ct);
        create.EnsureSuccessStatusCode();
        var created = await create.Content.ReadFromJsonAsync<ProductDetailsDto>(_ct);

        var update = JsonSerializer.SerializeToNode(
            new UpdateProductRequest("Replacement", category.CategoryId, null, 1m, 0, 0, 0, true),
            JsonSerializerOptions.Web)!.AsObject();
        string[] requiredFields = ["productName", "categoryId", "quantityPerUnit", "unitPrice",
            "unitsInStock", "unitsOnOrder", "reorderLevel", "discontinued"];
        foreach (var field in requiredFields)
        {
            var value = update[field];
            update.Remove(field);
            await AssertRejectedAsync();
            update[field] = value;
        }

        update["unitsInStock"] = null;
        await AssertRejectedAsync();

        async Task AssertRejectedAsync()
        {
            using var response = await PutProductAsync(client, create.Headers.Location, update, create.Headers.ETag!.ToString());
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

            var persisted = await client.GetFromJsonAsync<ProductDetailsDto>(create.Headers.Location, _ct);
            Assert.Equal(created, persisted);
        }
    }

    [Fact]
    public async Task Update_of_missing_product_returns_404()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client);

        var update = new UpdateProductRequest("Missing product", category.CategoryId, null, 1m, 0, 0, 0, false);
        using var response = await PutProductAsync(client, new Uri($"/Products/{int.MaxValue}", UriKind.Relative), update, "\"unknown\"");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Second_editor_cannot_overwrite_the_first_edit()
    {
        using var first = await factory.CreateAuthenticatedClientAsync();
        using var second = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(first);
        using var create = await first.PostAsJsonAsync("/Products/", NewProduct(category.CategoryId), _ct);
        create.EnsureSuccessStatusCode();

        using var read = await second.GetAsync(create.Headers.Location, _ct);
        var originalTag = read.Headers.ETag!;
        Assert.False(originalTag.IsWeak);
        Assert.Equal(create.Headers.ETag, originalTag);
        var firstEdit = new UpdateProductRequest("First edit", category.CategoryId, null, 10m, 4, 2, 3, false);
        using var saved = await PutProductAsync(first, create.Headers.Location, firstEdit, $"\"other\", {originalTag}");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.NotNull(saved.Headers.ETag);
        Assert.NotEqual(originalTag, saved.Headers.ETag);

        using var stale = await PutProductAsync(second, create.Headers.Location,
            firstEdit with { ProductName = "Second edit", UnitsInStock = 0 }, originalTag.ToString());
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("application/problem+json", stale.Content.Headers.ContentType?.MediaType);

        using var current = await second.GetAsync(create.Headers.Location, _ct);
        Assert.Equal(saved.Headers.ETag, current.Headers.ETag);
        var details = await current.Content.ReadFromJsonAsync<ProductDetailsDto>(_ct);
        Assert.Equal("First edit", details!.ProductName);
        Assert.Equal(4, details.UnitsInStock);

        using var retried = await PutProductAsync(second, create.Headers.Location,
            firstEdit with { UnitsInStock = 5 }, current.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
    }

    [Fact]
    public async Task Update_requires_an_explicit_strong_validator()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client);
        using var create = await client.PostAsJsonAsync("/Products/", NewProduct(category.CategoryId), _ct);
        create.EnsureSuccessStatusCode();

        var update = new UpdateProductRequest("Replacement", category.CategoryId, null, 1m, 0, 0, 0, false);
        await AssertRejectedAsync(null, HttpStatusCode.PreconditionRequired);
        await AssertRejectedAsync("*", HttpStatusCode.BadRequest);
        await AssertRejectedAsync("unquoted", HttpStatusCode.BadRequest);
        await AssertRejectedAsync($"W/{create.Headers.ETag}", HttpStatusCode.PreconditionFailed);

        async Task AssertRejectedAsync(string? ifMatch, HttpStatusCode expected)
        {
            using var response = await PutProductAsync(client, create.Headers.Location, update, ifMatch);
            Assert.Equal(expected, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var current = await client.GetAsync(create.Headers.Location, _ct);
            Assert.Equal(create.Headers.ETag, current.Headers.ETag);
        }
    }

    [Fact]
    public async Task Delete_removes_the_product()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client);
        var created = await (await client.PostAsJsonAsync("/Products/", NewProduct(category.CategoryId), _ct))
            .Content.ReadFromJsonAsync<ProductDetailsDto>(_ct);

        var delete = await client.DeleteAsync($"/Products/{created!.ProductId}", _ct);
        var get = await client.GetAsync($"/Products/{created.ProductId}", _ct);
        var deleteAgain = await client.DeleteAsync($"/Products/{created.ProductId}", _ct);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deleteAgain.StatusCode);
    }

    [Theory]
    [InlineData("PUT", true, HttpStatusCode.PreconditionFailed)]
    [InlineData("PUT", false, HttpStatusCode.PreconditionFailed)]
    [InlineData("DELETE", true, HttpStatusCode.Conflict)]
    public async Task Change_between_load_and_save_rejects_the_write(string method, bool delete, HttpStatusCode expected)
    {
        using var setupClient = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(setupClient);
        var product = NewProduct(category.CategoryId);
        var created = await setupClient.PostAsJsonAsync("/Products/", product, _ct);
        created.EnsureSuccessStatusCode();
        var details = await created.Content.ReadFromJsonAsync<ProductDetailsDto>(_ct);

        await using var host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.ConfigureDbContext<AsisyaDbContext>(options =>
                options.AddInterceptors(new ChangeBeforeSave(details!.ProductId, delete)))));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = setupClient.DefaultRequestHeaders.Authorization;
        using var request = new HttpRequestMessage(new HttpMethod(method), created.Headers.Location);
        if (method == "PUT")
        {
            request.Headers.IfMatch.Add(created.Headers.ETag!);
            // The replacement is identical to the original; even a no-op must check the row version.
            request.Content = JsonContent.Create(product);
        }

        using var response = await client.SendAsync(request, _ct);
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.Conflict)
        {
            await TestData.AssertConflictAsync(response, "concurrent_write", _ct);
        }

        if (!delete)
        {
            var winner = await setupClient.GetFromJsonAsync<ProductDetailsDto>(created.Headers.Location, _ct);
            Assert.Equal(7, winner!.UnitsInStock);
        }
    }

    private async Task<HttpResponseMessage> PutProductAsync(HttpClient client, Uri? location, object body, string? ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, location) { Content = JsonContent.Create(body) };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, _ct);
    }

    private sealed class DeleteCategoryBeforeSave(int categoryId) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await ((AsisyaDbContext)eventData.Context!).Categories
                .Where(category => category.Id == categoryId)
                .ExecuteDeleteAsync(cancellationToken);
            return result;
        }
    }

    private sealed class ChangeBeforeSave(int productId, bool delete) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            // Write to the row after it was loaded, without changing the tracked entity.
            var row = ((AsisyaDbContext)eventData.Context!).Products.Where(product => product.Id == productId);
            if (delete)
            {
                await row.ExecuteDeleteAsync(cancellationToken);
            }
            else
            {
                await row.ExecuteUpdateAsync(set => set.SetProperty(product => product.UnitsInStock, 7), cancellationToken);
            }
            return result;
        }
    }
}
