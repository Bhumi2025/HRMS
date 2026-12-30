using Hrms.Application.Common;
using Hrms.Domain.Entities;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Infrastructure.Seed;

public static class TeamManagerRole
{
    /// <summary>
    /// Adds the built-in Team Manager role and its starting permissions. Pages that already have a saved choice
    /// are left alone, so it is safe to run at every start.
    /// </summary>
    public static async Task EnsureAsync(HrmsDbContext db, CancellationToken ct = default)
    {
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Code == TeamAccess.RoleCode || r.Name == TeamAccess.RoleName, ct);
        if (role is null)
        {
            db.Roles.Add(role = new Role
            {
                Code = TeamAccess.RoleCode,
                Name = TeamAccess.RoleName,
                Description = "Sees and approves for their own team only",
            });
        }
        role.IsSystem = true;

        var saved = (await db.RoleNavigations.Where(p => p.RoleId == role.Id).Select(p => p.NavigationItemId).ToListAsync(ct)).ToHashSet();
        foreach (var page in await db.NavigationItems.ToListAsync(ct))
        {
            if (!saved.Contains(page.Id) && TeamAccess.DefaultFor(role.Id, page) is { } permission)
            {
                db.RoleNavigations.Add(permission);
            }
        }
        await db.SaveChangesAsync(ct);
    }
}
