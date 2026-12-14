using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Asisya.Application.Common;
using Asisya.Application.Products;
using Asisya.Infrastructure.Persistence;
using Asisya.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Asisya.IntegrationTests;

public sealed class ProductQueryTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private async Task<(HttpClient Client, int ServersId, int CloudId)> SeedAsync(int count)
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var servers = await TestData.CreateCategoryAsync(client, TestData.UniqueName("SERVIDORES"));
        var cloud = await TestData.CreateCategoryAsync(client, TestData.UniqueName("CLOUD"));
        await TestData.GenerateAsync(client, count, servers.CategoryId, cloud.CategoryId);
        return (client, servers.CategoryId, cloud.CategoryId);
    }

    [Fact]
    public async Task Pagination_reports_totals_and_returns_disjoint_pages()
    {
        var (client, serversId, _) = await SeedAsync(300);

        var page1 = await client.GetFromJsonAsync<PagedResult<ProductListItemDto>>($"/Products/?categoryId={serversId}&page=1&pageSize=40", _ct);
        var page4 = await client.GetFromJsonAsync<PagedResult<ProductListItemDto>>($"/Products/?categoryId={serversId}&page=4&pageSize=40", _ct);

        Assert.Equal(150, page1!.TotalCount);
        Assert.Equal(4, page1.TotalPages);
        Assert.Equal(40, page1.Items.Count);
        Assert.Equal(30, page4!.Items.Count);
        Assert.Empty(page1.Items.Select(i => i.ProductId).Intersect(page4.Items.Select(i => i.ProductId)));
        Assert.All(page1.Items, i => Assert.Equal(serversId, i.CategoryId));
    }

    [Fact]
    public async Task Count_and_page_use_the_same_snapshot_when_products_are_inserted_between_queries()
    {
        using var setup = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(setup);
        var categoryId = category.CategoryId;
        await TestData.GenerateAsync(setup, 1, categoryId);
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.ConfigureDbContext<AsisyaDbContext>(options =>
                options.AddInterceptors(new InsertAfterCount(() => TestData.GenerateAsync(setup, 1, categoryId))))));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = setup.DefaultRequestHeaders.Authorization;

        var path = $"/Products/?categoryId={categoryId}";
        var previous = await client.GetFromJsonAsync<PagedResult<ProductListItemDto>>(path, _ct);
        Assert.Equal(1, previous!.TotalCount);
        Assert.Single(previous.Items);
        var current = await setup.GetFromJsonAsync<PagedResult<ProductListItemDto>>(path, _ct);
        Assert.Equal(2, current!.TotalCount);
        Assert.Equal(2, current.Items.Count);
    }

    [Fact]
    public async Task Price_range_and_sorting_are_applied_in_the_database()
    {
        var (client, _, cloudId) = await SeedAsync(400);

        var result = await client.GetFromJsonAsync<PagedResult<ProductListItemDto>>(
            $"/Products/?categoryId={cloudId}&minPrice=100&maxPrice=1500&sortBy=price&sortDirection=desc&pageSize=100", _ct);

        Assert.NotEmpty(result!.Items);
        Assert.All(result.Items, i => Assert.InRange(i.UnitPrice, 100m, 1500m));
        Assert.Equal(result.Items.OrderByDescending(i => i.UnitPrice).ThenByDescending(i => i.ProductId).Select(i => i.ProductId),
            result.Items.Select(i => i.ProductId));
    }

    [Fact]
    public async Task Search_is_case_insensitive_and_literal_and_combines_with_discontinued_filter()
    {
        var (client, serversId, _) = await SeedAsync(400);

        var result = await client.GetFromJsonAsync<PagedResult<ProductListItemDto>>(
            $"/Products/?categoryId={serversId}&search=poweredge&discontinued=false&pageSize=100", _ct);

        Assert.NotEmpty(result!.Items);
        Assert.All(result.Items, i =>
        {
            Assert.Contains("PowerEdge", i.ProductName, StringComparison.Ordinal);
            Assert.False(i.Discontinued);
        });

        var wildcard = await client.GetFromJsonAsync<PagedResult<ProductListItemDto>>($"/Products/?categoryId={serversId}&search=%25", _ct);
        Assert.Equal(0, wildcard!.TotalCount);
    }

    [Fact]
    public async Task Search_rejects_a_url_encoded_null_character()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        using var response = await client.GetAsync("/Products/?search=dell%00", _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(_ct);
        Assert.Contains("search", problem!.Errors.Keys);
    }

    [Theory]
    [InlineData("pageSize=1000", "pageSize")]
    [InlineData("sortBy=password", "sortBy")]
    [InlineData("minPrice=10&maxPrice=1", "minPrice")]
    [InlineData("page=abc", "page")]
    [InlineData("pageSize=abc", "pageSize")]
    public async Task Invalid_query_parameters_return_400_with_camel_case_fields(string query, string field)
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        using var response = await client.GetAsync($"/Products/?{query}", _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(_ct);
        Assert.Equal([field], problem!.Errors.Keys);
    }

    private sealed class InsertAfterCount(Func<Task> insert) : DbCommandInterceptor
    {
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT count(*)", StringComparison.Ordinal))
            {
                await insert();
            }

            return result;
        }
    }
}
