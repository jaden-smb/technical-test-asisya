namespace Asisya.Domain.Common;

internal static class Guard
{
    public static string RequiredText(string? value, int maxLength, string propertyName)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DomainException(propertyName, $"{propertyName} is required.");
        }

        if (trimmed.Length > maxLength)
        {
            throw new DomainException(propertyName, $"{propertyName} must be at most {maxLength} characters.");
        }

        return trimmed;
    }

    public static string? OptionalText(string? value, int maxLength, string propertyName)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length > maxLength
            ? throw new DomainException(propertyName, $"{propertyName} must be at most {maxLength} characters.")
            : trimmed;
    }

    public static int NonNegative(int value, string propertyName) =>
        value < 0 ? throw new DomainException(propertyName, $"{propertyName} cannot be negative.") : value;
}
