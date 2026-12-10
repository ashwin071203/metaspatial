using Metaspatial.Application.Abstractions;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Infrastructure.Identity;

internal sealed class UserDirectory(AppDbContext db) : IUserDirectory
{
    public async Task<IReadOnlyDictionary<Guid, UserInfo>> GetAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        return await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new UserInfo(u.Id, u.DisplayName, u.Email ?? ""), ct);
    }
}
