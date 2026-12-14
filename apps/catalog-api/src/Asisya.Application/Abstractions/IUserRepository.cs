using Asisya.Domain.Users;

namespace Asisya.Application.Abstractions;

public interface IUserRepository
{
    Task<User?> FindByUsernameAsync(string normalizedUsername, CancellationToken cancellationToken);

    void Add(User user);
}
