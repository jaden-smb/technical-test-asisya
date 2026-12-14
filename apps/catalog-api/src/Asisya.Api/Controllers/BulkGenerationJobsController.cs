using System.Globalization;
using System.Security.Claims;
using Asisya.Api.Infrastructure;
using Asisya.Application.Common;
using Asisya.Application.Products.BulkGeneration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Asisya.Api.Controllers;

[ApiController]
[EnableRateLimiting(RateLimitSettings.CatalogPolicy)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
public sealed class BulkGenerationJobsController(BulkGenerationJobService jobService) : ControllerBase
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string IdempotentReplayedHeader = "Idempotent-Replayed";

    [HttpPost("Products/bulk-jobs")]
    [EnableRateLimiting(RateLimitSettings.BulkGenerationPolicy)]
    [ProducesResponseType<BulkGenerationJobDto>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<BulkGenerationJobDto>> Submit(
        GenerateProductsRequest request,
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var correlationId = HttpContext.Items.TryGetValue(CorrelationIdMiddleware.ItemKey, out var value) ? value as string : null;
        var submitted = await jobService.SubmitAsync(CurrentUserId(), request, idempotencyKey, correlationId, cancellationToken);
        if (submitted.Replayed)
        {
            Response.Headers[IdempotentReplayedHeader] = "true";
        }

        return AcceptedAtAction(nameof(Get), new { jobId = submitted.Job.JobId }, submitted.Job);
    }

    [HttpGet("Products/bulk-jobs/{jobId:guid}")]
    [ProducesResponseType<BulkGenerationJobDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BulkGenerationJobDto>> Get(Guid jobId, CancellationToken cancellationToken) =>
        Ok(await jobService.GetAsync(jobId, CurrentUserId(), cancellationToken));

    [HttpGet("Products/bulk-jobs")]
    [ProducesResponseType<PagedResult<BulkGenerationJobDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<BulkGenerationJobDto>>> List(
        [FromQuery] BulkGenerationJobListQuery query, CancellationToken cancellationToken) =>
        Ok(await jobService.ListAsync(CurrentUserId(), query, cancellationToken));

    private int CurrentUserId() =>
        int.Parse(User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? throw new InvalidOperationException("Token has no subject."),
            NumberStyles.None, CultureInfo.InvariantCulture);
}
