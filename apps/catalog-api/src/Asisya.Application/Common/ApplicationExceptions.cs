namespace Asisya.Application.Common;

public sealed class RequestValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("One or more validation errors occurred.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

public sealed class NotFoundException(string resource, object key)
    : Exception($"{resource} '{key}' was not found.");

public sealed class ConflictException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public static class ConflictCodes
{
    public const string DuplicateName = "duplicate_name";
    public const string BulkGenerationInProgress = "bulk_generation_in_progress";
    public const string ConcurrentWrite = "concurrent_write";
    public const string DuplicateValue = "duplicate_value";
    public const string RelationshipConflict = "relationship_conflict";
    public const string IdempotencyKeyReused = "idempotency_key_reused";
    public const string IdempotencyKeyTaken = "idempotency_key_taken";
}

public sealed class WriteConcurrencyException(Exception innerException)
    : Exception("The resource was changed or deleted by another request.", innerException);

public sealed class PreconditionFailedException(Exception? innerException = null)
    : Exception("The product changed since it was loaded. Reload it before saving.", innerException);

public sealed class AuthenticationFailedException() : Exception("Invalid username or password.");
