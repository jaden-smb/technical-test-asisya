using Asisya.Api.Infrastructure;
using Asisya.Application.Common;
using Asisya.Application.Products;
using Asisya.Application.Products.BulkGeneration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Net.Http.Headers;

namespace Asisya.Api.Controllers;

[ApiController]
[EnableRateLimiting(RateLimitSettings.CatalogPolicy)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
public sealed class ProductsController(ProductService productService, ProductBulkGenerationService bulkService) : ControllerBase
{
    [HttpPost("Product")]
    [EnableRateLimiting(RateLimitSettings.BulkGenerationPolicy)]
    [ProducesResponseType<GenerateProductsResult>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<GenerateProductsResult>> Generate(GenerateProductsRequest request, CancellationToken cancellationToken)
    {
        var result = await bulkService.GenerateAsync(request, cancellationToken);
        return Created((string?)null, result);
    }

    [HttpGet("Products")]
    [ProducesResponseType<PagedResult<ProductListItemDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PagedResult<ProductListItemDto>>> List(
        [FromQuery] ProductListQuery query, CancellationToken cancellationToken) =>
        Ok(await productService.SearchAsync(query, cancellationToken));

    [HttpGet("Products/{id:int}")]
    [ProducesResponseType<ProductDetailsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ProductDetailsDto>> Get(int id, CancellationToken cancellationToken)
    {
        var product = await productService.GetAsync(id, cancellationToken);
        Response.GetTypedHeaders().ETag = ProductTag(id, product.Version);
        return Ok(product.Details);
    }

    [HttpPost("Products")]
    [ProducesResponseType<ProductDetailsDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<ProductDetailsDto>> Create(SaveProductRequest request, CancellationToken cancellationToken)
    {
        var product = await productService.CreateAsync(request, cancellationToken);
        Response.GetTypedHeaders().ETag = ProductTag(product.Details.ProductId, product.Version);
        return CreatedAtAction(nameof(Get), new { id = product.Details.ProductId }, product.Details);
    }

    [HttpPut("Products/{id:int}")]
    [ProducesResponseType<ProductDetailsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired)]
    public async Task<ActionResult<ProductDetailsDto>> Update(
        int id, UpdateProductRequest request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken)
    {
        if (ifMatch is null)
        {
            return Problem(statusCode: StatusCodes.Status428PreconditionRequired, detail: "Send the product ETag in If-Match.");
        }

        if (!EntityTagHeaderValue.TryParseStrictList([ifMatch], out var tags) || tags.Count == 0 ||
            tags.Contains(EntityTagHeaderValue.Any))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "If-Match must contain explicit product ETags.");
        }

        bool MatchesVersion(uint version)
        {
            var current = ProductTag(id, version);
            return tags.Any(tag => tag.Compare(current, useStrongComparison: true));
        }

        var product = await productService.UpdateAsync(id, request, MatchesVersion, cancellationToken);
        Response.GetTypedHeaders().ETag = ProductTag(id, product.Version);
        return Ok(product.Details);
    }

    private static EntityTagHeaderValue ProductTag(int id, uint version) => new($"\"{id:x}-{version:x}\"");

    [HttpDelete("Products/{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        await productService.DeleteAsync(id, cancellationToken);
        return NoContent();
    }
}
