namespace Asisya.Domain.Common;

public sealed class DomainException(string propertyName, string message) : Exception(message)
{
    public string PropertyName { get; } = propertyName;
}
