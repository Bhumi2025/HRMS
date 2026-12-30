using Hrms.Application.Abstractions.Persistence;
using Hrms.Domain.Entities;

namespace Hrms.Application.Common;

/// <summary>
/// What a Team Manager may use, and who is in the team. A team is everyone below the manager through
/// "Reports to", directly or through another manager.
/// </summary>
public static class TeamAccess
{
    public const string RoleCode = "TeamManager";
    public const string RoleName = "Team Manager";

    public const string NotAvailable = "none";
    public const string ViewOnly = "view";

    /// <summary>
    /// Null when the administrator may set the page freely for Team Managers, <see cref="ViewOnly"/> or
    /// <see cref="NotAvailable"/> otherwise. Everything not listed shows the whole company, so it stays closed.
    /// </summary>
    public static string? LimitOf(string? moduleCode) => moduleCode?.ToUpperInvariant() switch
    {
        "DASH" or "PROF" or "ATTD" or "LEAV" or "PAYS" or "APPR" => null,
        "EMPL" => ViewOnly,
        _ => NotAvailable,
    };

    /// <summary>The starting permissions of the role; an administrator can change them in Settings.</summary>
    public static RoleNavigation? DefaultFor(Guid roleId, NavigationItem page) =>
        LimitOf(page.Code) == NotAvailable
            ? null
            : new RoleNavigation
            {
                RoleId = roleId,
                NavigationItemId = page.Id,
                IsView = true,
                IsCreate = page.Code is "ATTD" or "LEAV",
                IsEdit = page.Code is "DASH" or "PROF" or "APPR",
            };

    public static async Task<IReadOnlyList<Guid>> TeamIdsAsync(IUnitOfWork uow, Guid managerId, CancellationToken ct = default)
    {
        var links = await uow.Employees.ToListAsync(
            uow.Employees.Query().Where(e => e.ReportingManagerId != null).Select(e => new { e.Id, ManagerId = e.ReportingManagerId!.Value }), ct);
        var below = links.ToLookup(l => l.ManagerId, l => l.Id);

        // "seen" also stops two people who report to each other from going round for ever.
        var seen = new HashSet<Guid> { managerId };
        var team = new List<Guid>();
        var next = new Queue<Guid>([managerId]);
        while (next.TryDequeue(out var id))
        {
            foreach (var member in below[id].Where(seen.Add))
            {
                team.Add(member);
                next.Enqueue(member);
            }
        }
        return team;
    }

    /// <summary>Tells the employee's own manager about a new request, when that manager has the Team Manager role.</summary>
    internal static async Task NotifyManagerAsync(IUnitOfWork uow, Employee? employee, string title, string message, CancellationToken ct)
    {
        if (employee?.ReportingManagerId is not { } managerId) return;
        var user = await uow.Users.FirstOrDefaultAsync(uow.Users.Query().Where(u => u.EmployeeId == managerId && u.IsActive), ct);
        if (user is null || !RoleGuard.IsTeamManager((await uow.Roles.GetByIdAsync(user.RoleId, ct))?.Code)) return;

        await uow.Notifications.AddAsync(new Notification
        {
            UserId = user.Id,
            IconKey = "clock",
            Title = title,
            Message = message,
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);
    }
}
