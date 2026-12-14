using System.Text.Json;
using Asisya.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;

namespace Asisya.IntegrationTests;

public sealed class OpenApiTests(ApiFactory factory)
{
    [Fact]
    public async Task Document_matches_the_public_api_contract()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("OpenApi:Enabled", "true"));
        using var client = host.CreateClient();
        using var stream = await client.GetStreamAsync("/openapi/v1.json", cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var paths = root.GetProperty("paths");
        var login = paths.GetProperty("/Auth/Login").GetProperty("post");
        var picture = paths.GetProperty("/Categories/{id}/picture").GetProperty("get");
        var products = paths.GetProperty("/Products");
        var list = products.GetProperty("get");
        var create = products.GetProperty("post");
        var product = paths.GetProperty("/Products/{id}");
        var update = product.GetProperty("put");
        var ifMatch = Assert.Single(update.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "If-Match");
        Assert.Equal("header", ifMatch.GetProperty("in").GetString());
        Assert.True(ifMatch.GetProperty("required").GetBoolean());
        AssertEtag(product.GetProperty("get"), "200");
        AssertEtag(create, "201");
        AssertEtag(update, "200");
        AssertConflict(update);
        AssertConflict(product.GetProperty("delete"));
        AssertProblem(create, "413");
        foreach (var rateLimited in new[] { list, picture })
        {
            AssertProblem(rateLimited, "429");
            AssertProblem(rateLimited, "503");
        }

        Assert.False(root.TryGetProperty("security", out _));
        Assert.False(login.TryGetProperty("security", out _));
        Assert.False(picture.TryGetProperty("security", out _));
        Assert.True(list.GetProperty("security")[0].TryGetProperty("Bearer", out _));
        Assert.Equal("bearer", root.GetProperty("components").GetProperty("securitySchemes")
            .GetProperty("Bearer").GetProperty("scheme").GetString());

        var pictureContent = picture.GetProperty("responses").GetProperty("200").GetProperty("content");
        Assert.Equal(["image/gif", "image/jpeg", "image/png", "image/webp"],
            pictureContent.EnumerateObject().Select(media => media.Name).Order(StringComparer.Ordinal));
        Assert.All(pictureContent.EnumerateObject(), media =>
            Assert.Equal("binary", ResolveSchema(root, media.Value.GetProperty("schema")).GetProperty("format").GetString()));

        var query = list.GetProperty("parameters").EnumerateArray()
            .ToDictionary(parameter => parameter.GetProperty("name").GetString()!, StringComparer.Ordinal);
        Assert.Equal(["category", "id", "name", "price", "stock"], query["sortBy"].GetProperty("schema").GetProperty("enum")
            .EnumerateArray().Select(value => value.GetString()).Order(StringComparer.Ordinal));
        AssertNumeric(query["pageSize"].GetProperty("schema"), "integer");
        AssertNumeric(query["minPrice"].GetProperty("schema"), "number");

        var request = ResolveSchema(root, create.GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema"));
        var requestProperties = request.GetProperty("properties");
        AssertNumeric(requestProperties.GetProperty("unitsInStock"), "integer");
        AssertNumeric(requestProperties.GetProperty("unitPrice"), "number");

        var responseSchema = ResolveSchema(root, create.GetProperty("responses").GetProperty("201").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema"));
        AssertNumeric(responseSchema.GetProperty("properties").GetProperty("productId"), "integer");
    }

    private static void AssertConflict(JsonElement operation)
    {
        var schema = AssertProblem(operation, "409").GetProperty("schema");
        Assert.Contains(schema.GetProperty("required").EnumerateArray(), field => field.GetString() == "code");
        Assert.Equal("string", schema.GetProperty("properties").GetProperty("code").GetProperty("type").GetString());
    }

    private static JsonElement AssertProblem(JsonElement operation, string status)
    {
        var content = operation.GetProperty("responses").GetProperty(status).GetProperty("content");
        Assert.Equal(["application/problem+json"], content.EnumerateObject().Select(media => media.Name));
        return content.GetProperty("application/problem+json");
    }

    private static void AssertEtag(JsonElement operation, string status) =>
        Assert.Equal("string", operation.GetProperty("responses").GetProperty(status).GetProperty("headers")
            .GetProperty("ETag").GetProperty("schema").GetProperty("type").GetString());

    private static JsonElement ResolveSchema(JsonElement document, JsonElement schema) =>
        schema.TryGetProperty("$ref", out var reference)
            ? document.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/')[^1])
            : schema;

    private static void AssertNumeric(JsonElement schema, string numericType)
    {
        var type = schema.GetProperty("type");
        if (type.ValueKind == JsonValueKind.Array)
        {
            var types = type.EnumerateArray().Select(item => item.GetString()).ToArray();
            Assert.Contains(numericType, types);
            Assert.All(types, item => Assert.True(item == numericType || item == "null", $"Unexpected schema type: {item}"));
        }
        else
        {
            Assert.Equal(numericType, type.GetString());
        }
    }
}
