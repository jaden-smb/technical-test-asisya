using System.Text;
using Microsoft.Extensions.Options;

namespace Asisya.Infrastructure.Security;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public const int MinimumSigningKeyBytes = 32;

    public string Issuer { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;

    public string SigningKey { get; set; } = string.Empty;

    public int ExpirationMinutes { get; set; } = 60;

    public bool IsValid(out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(Issuer) || string.IsNullOrWhiteSpace(Audience))
        {
            error = "Jwt:Issuer and Jwt:Audience are required.";
        }
        else if (Encoding.UTF8.GetByteCount(SigningKey) < MinimumSigningKeyBytes)
        {
            error = $"Jwt:SigningKey must be at least {MinimumSigningKeyBytes} bytes. Configure it with the Jwt__SigningKey environment variable.";
        }
        else if (ExpirationMinutes is < 1 or > 24 * 60)
        {
            error = "Jwt:ExpirationMinutes must be between 1 and 1440.";
        }

        return error.Length == 0;
    }
}

internal sealed class JwtOptionsValidator : IValidateOptions<JwtOptions>
{
    public ValidateOptionsResult Validate(string? name, JwtOptions options) =>
        options.IsValid(out var error) ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(error);
}
