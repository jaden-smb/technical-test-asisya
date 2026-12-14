using Asisya.Application.Abstractions;
using Asisya.Application.Auth;
using Asisya.Application.Common;
using Asisya.Domain.Users;
using Asisya.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;

namespace Asisya.UnitTests.Auth;

public sealed class AuthServiceTests
{
    private const string Password = "Correct-Horse-Battery-1";

    private static readonly JwtOptions Jwt = new()
    {
        Issuer = "test-issuer",
        Audience = "test-audience",
        SigningKey = "unit-test-signing-key-with-at-least-32-bytes!",
        ExpirationMinutes = 15,
    };

    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly IdentityPasswordHasher _hasher = new();
    private readonly AuthService _service;

    public AuthServiceTests()
    {
        var issuer = new JwtAccessTokenIssuer(Options.Create(Jwt), TimeProvider.System);
        _service = new AuthService(_users, _hasher, issuer, NullLogger<AuthService>.Instance);
        _users.FindByUsernameAsync("admin", Arg.Any<CancellationToken>())
            .Returns(User.Create("admin", _hasher.Hash(Password), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Password_hash_is_salted_and_never_equals_the_password()
    {
        var first = _hasher.Hash(Password);
        var second = _hasher.Hash(Password);

        Assert.NotEqual(Password, first);
        Assert.NotEqual(first, second);
        Assert.True(_hasher.Verify(first, Password));
        Assert.False(_hasher.Verify(first, Password + "x"));
    }

    [Fact]
    public async Task Valid_credentials_return_a_token_signed_for_the_configured_issuer_and_audience()
    {
        var response = await _service.LoginAsync(new LoginRequest("  ADMIN ", Password), TestContext.Current.CancellationToken);

        Assert.Equal("Bearer", response.TokenType);
        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(response.AccessToken, new TokenValidationParameters
        {
            ValidIssuer = Jwt.Issuer,
            ValidAudience = Jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(Jwt.SigningKey)),
        });
        Assert.True(validation.IsValid);
        Assert.Equal("admin", validation.Claims[JwtRegisteredClaimNames.UniqueName]);
        Assert.InRange(response.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(16));
    }

    [Theory]
    [InlineData("admin", "wrong-password")]
    [InlineData("nobody", Password)]
    public async Task Invalid_credentials_fail_with_the_same_generic_error(string username, string password)
    {
        var ex = await Assert.ThrowsAsync<AuthenticationFailedException>(() =>
            _service.LoginAsync(new LoginRequest(username, password), TestContext.Current.CancellationToken));

        Assert.Equal("Invalid username or password.", ex.Message);
    }

    [Fact]
    public async Task Missing_fields_are_validation_errors()
    {
        var ex = await Assert.ThrowsAsync<RequestValidationException>(() =>
            _service.LoginAsync(new LoginRequest(null, ""), TestContext.Current.CancellationToken));

        Assert.Equal(["password", "username"], ex.Errors.Keys.Order());
    }
}
