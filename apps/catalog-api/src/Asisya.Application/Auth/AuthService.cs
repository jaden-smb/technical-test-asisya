using Asisya.Application.Abstractions;
using Asisya.Application.Common;
using Asisya.Domain.Users;
using Microsoft.Extensions.Logging;

namespace Asisya.Application.Auth;

public sealed partial class AuthService(
    IUserRepository users,
    IPasswordHasher passwordHasher,
    IAccessTokenIssuer tokenIssuer,
    ILogger<AuthService> logger)
{
    public const int PasswordMaxLength = 128;

    private static string? s_dummyHash;

    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        errors.AddIf(string.IsNullOrWhiteSpace(request.Username), "username", "Username is required.")
              .AddNullCharacterError(request.Username, "username")
              .AddIf(request.Username?.Length > User.UsernameMaxLength, "username",
                  $"Username must be at most {User.UsernameMaxLength} characters.")
              .AddIf(string.IsNullOrEmpty(request.Password), "password", "Password is required.")
              .AddIf(request.Password?.Length > PasswordMaxLength, "password",
                  $"Password must be at most {PasswordMaxLength} characters.");
        errors.ThrowIfAny();

        var user = await users.FindByUsernameAsync(User.NormalizeUsername(request.Username!), cancellationToken);
        if (user is null)
        {
            s_dummyHash ??= passwordHasher.Hash(Guid.NewGuid().ToString());
            passwordHasher.Verify(s_dummyHash, request.Password!);
            LogLoginFailed();
            throw new AuthenticationFailedException();
        }

        if (!passwordHasher.Verify(user.PasswordHash, request.Password!))
        {
            LogLoginFailed();
            throw new AuthenticationFailedException();
        }

        var token = tokenIssuer.Issue(user);
        LogLoginSucceeded(user.Id);
        return new LoginResponse(token.Token, "Bearer", token.ExpiresAt);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Login failed")]
    private partial void LogLoginFailed();

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} logged in")]
    private partial void LogLoginSucceeded(int userId);
}
