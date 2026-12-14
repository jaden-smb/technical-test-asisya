using Asisya.Application.Abstractions;
using Asisya.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace Asisya.Infrastructure.Persistence.Repositories;

internal sealed class UserRepository(AsisyaDbContext db) : IUserRepository
{
    public Task<User?> FindByUsernameAsync(string normalizedUsername, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Username == normalizedUsername, cancellationToken);

    public void Add(User user) => db.Users.Add(user);
}
