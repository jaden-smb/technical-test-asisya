using Asisya.Application.Common;
using Asisya.Domain.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Asisya.Api.Infrastructure;

internal sealed partial class ApiExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            LogRequestAborted(httpContext.Request.Path);
            return true;
        }

        ProblemDetails problem = exception switch
        {
            RequestValidationException ex => Validation(ex.Errors),
            DomainException ex => Validation(new Dictionary<string, string[]> { [ToCamelCase(ex.PropertyName)] = [ex.Message] }),
            NotFoundException ex => Problem(StatusCodes.Status404NotFound, "Resource not found", ex.Message),
            ConflictException ex => Conflict(ex.Code, ex.Message),
            WriteConcurrencyException ex => Conflict(ConflictCodes.ConcurrentWrite, ex.Message),
            PreconditionFailedException ex => Problem(StatusCodes.Status412PreconditionFailed, "Precondition failed", ex.Message),
            AuthenticationFailedException ex => Problem(StatusCodes.Status401Unauthorized, "Authentication failed", ex.Message),
            BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => new ProblemDetails
            {
                Status = StatusCodes.Status413PayloadTooLarge,
                Type = "https://www.rfc-editor.org/rfc/rfc9110.html#section-15.5.14",
                Title = "Content Too Large",
                Detail = "Request bodies must not exceed 4 MiB.",
            },
            BadHttpRequestException ex => Problem(ex.StatusCode, "Bad request", "The request could not be processed."),
            _ => Problem(StatusCodes.Status500InternalServerError, "Internal server error", "An unexpected error occurred."),
        };

        if (problem.Status == StatusCodes.Status500InternalServerError)
        {
            LogUnhandledException(exception, httpContext.Request.Method, httpContext.Request.Path);
        }

        httpContext.Response.StatusCode = problem.Status!.Value;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        });
    }

    private static ValidationProblemDetails Validation(IReadOnlyDictionary<string, string[]> errors) =>
        new(errors.ToDictionary(e => e.Key, e => e.Value))
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "One or more validation errors occurred.",
        };

    private static ProblemDetails Conflict(string code, string detail)
    {
        var problem = Problem(StatusCodes.Status409Conflict, "Conflict", detail);
        problem.Extensions["code"] = code;
        return problem;
    }

    private static ProblemDetails Problem(int status, string title, string detail) =>
        new() { Status = status, Title = title, Detail = detail };

    private static string ToCamelCase(string value) =>
        string.IsNullOrEmpty(value) ? value : char.ToLowerInvariant(value[0]) + value[1..];

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception processing {Method} {Path}")]
    private partial void LogUnhandledException(Exception exception, string method, PathString path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {Path} aborted by the client")]
    private partial void LogRequestAborted(PathString path);
}
