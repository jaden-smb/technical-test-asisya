using Asisya.Domain.Common;

namespace Asisya.Domain.Users;

public sealed class User
{
    public const int UsernameMaxLength = 64;

    private User()
    {
        Username = string.Empty;
        PasswordHash = string.Empty;
    }

    public int Id { get; private set; }

    public string Username { get; private set; }

    public string PasswordHash { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static User Create(string username, string passwordHash, DateTimeOffset createdAt)
    {
        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            throw new DomainException(nameof(PasswordHash), "A password hash is required.");
        }

        return new User
        {
            Username = NormalizeUsername(Guard.RequiredText(username, UsernameMaxLength, nameof(Username))),
            PasswordHash = passwordHash,
            CreatedAt = createdAt,
        };
    }

    public static string NormalizeUsername(string username) => username.Trim().ToLowerInvariant();
}
