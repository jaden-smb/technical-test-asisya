using System.Text.Json;
using System.Text.RegularExpressions;

namespace Asisya.Application.Products.BulkGeneration;

public sealed partial record BulkGenerationRequestedMessage(
    Guid MessageId,
    string MessageType,
    int SchemaVersion,
    Guid JobId,
    string? CorrelationId,
    DateTimeOffset OccurredAt)
{
    public const string Type = "catalog.products.bulk-generation.requested";
    public const int CurrentSchemaVersion = 1;
    public const int MaxBodyBytes = 4 * 1024;
    public const int CorrelationIdMaxLength = 64;

    private static readonly int[] SupportedSchemaVersions = [CurrentSchemaVersion];

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip,
        RespectNullableAnnotations = true,
    };

    public static BulkGenerationRequestedMessage Create(Guid jobId, string? correlationId, DateTimeOffset occurredAt) =>
        new(Guid.CreateVersion7(occurredAt), Type, CurrentSchemaVersion, jobId, SanitizeCorrelationId(correlationId), occurredAt);

    public string Serialize() => JsonSerializer.Serialize(this, SerializerOptions);

    public static BulkGenerationRequestedMessage Deserialize(ReadOnlySpan<byte> body)
    {
        if (body.Length > MaxBodyBytes)
        {
            throw new InvalidMessageException($"Message body exceeds {MaxBodyBytes} bytes.");
        }

        BulkGenerationRequestedMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<BulkGenerationRequestedMessage>(body, SerializerOptions);
        }
        catch (JsonException)
        {
            throw new InvalidMessageException("Message body is not valid JSON for this contract.");
        }

        if (message is null)
        {
            throw new InvalidMessageException("Message body is empty.");
        }

        message.Validate();
        return message;
    }

    public static string? SanitizeCorrelationId(string? correlationId) =>
        correlationId is not null && SafeCorrelationId().IsMatch(correlationId) ? correlationId : null;

    private void Validate()
    {
        if (!string.Equals(MessageType, Type, StringComparison.Ordinal))
        {
            throw new InvalidMessageException($"Unsupported message type (expected '{Type}').");
        }

        if (!SupportedSchemaVersions.Contains(SchemaVersion))
        {
            throw new InvalidMessageException($"Unsupported schema version {SchemaVersion}.");
        }

        if (MessageId == Guid.Empty || JobId == Guid.Empty)
        {
            throw new InvalidMessageException("messageId and jobId are required.");
        }

        if (OccurredAt == default)
        {
            throw new InvalidMessageException("occurredAt is required.");
        }

        if (CorrelationId is not null && !SafeCorrelationId().IsMatch(CorrelationId))
        {
            throw new InvalidMessageException("correlationId has an invalid format.");
        }
    }

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,64}$")]
    private static partial Regex SafeCorrelationId();
}

public sealed class InvalidMessageException(string reason) : Exception(reason);
