using System.Data.Common;
using Asisya.Application.Common;
using Asisya.Domain.Common;
using Asisya.Domain.Products;

namespace Asisya.Application.Products.BulkGeneration;

public sealed record BulkGenerationFailure(bool IsPermanent, string Reason)
{
    public static BulkGenerationFailure From(Exception exception) => exception switch
    {
        RequestValidationException validation => new(true,
            Limit("Invalid generation parameters: " + string.Join(" ", validation.Errors.SelectMany(e => e.Value)))),
        DomainException domain => new(true, Limit("Invalid generation parameters: " + domain.Message)),
        ConflictException { Code: ConflictCodes.BulkGenerationInProgress } => new(false,
            "Another bulk generation held the product write lock for too long."),
        WriteConcurrencyException => new(false, "The job was modified concurrently."),
        DbException or TimeoutException or IOException => new(false, "Temporary database or network error."),
        _ => new(false, "Unexpected processing error."),
    };

    private static string Limit(string reason) =>
        reason.Length <= BulkGenerationJob.FailureReasonMaxLength ? reason : reason[..BulkGenerationJob.FailureReasonMaxLength];
}
