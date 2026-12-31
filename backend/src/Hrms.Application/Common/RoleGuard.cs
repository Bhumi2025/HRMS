using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Security;
using Hrms.Domain.Entities;

namespace Hrms.Application.Common;

/// <summary>
/// One place for "who may manage whom". Nobody can give out, edit or take over an account that is
/// stronger than their own, whichever endpoint they use.
/// </summary>
public static class RoleGuard
{
    private const string SuperAdmin = "superadmin";
    private const string CompanyAdmin = "companyadmin";
    private const string HrManager = "hrmanager";
    private const string TeamManager = "teammanager";
    private const string Employee = "employee";

    /// <summary>Reduces every spelling of a built-in role to one token; custom roles stay as typed, letters and digits only.</summary>
    public static string Normalize(string? role) =>
        new string((role ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant() switch
        {
            "sa" or SuperAdmin or "platformadmin" => SuperAdmin,
            "ca" or CompanyAdmin or "manager" or "admin" => CompanyAdmin,
            "hr" or HrManager or "hradmin" => HrManager,
            "emp" or Employee or "employeeselfserviceportal" => Employee,
            var other => other,
        };

    public static bool IsSuperAdmin(string? role) => Normalize(role) == SuperAdmin;

    public static bool IsAdmin(string? role) => Normalize(role) is SuperAdmin or CompanyAdmin;

    /// <summary>The built-in role that sees and approves only for the people who report to it.</summary>
    public static bool IsTeamManager(string? role) => Normalize(role) == TeamManager;

    /// <summary>True for a role the company made itself. What it may do comes only from its saved permissions.</summary>
    public static bool IsCustom(string? role) =>
        Normalize(role) is not ("" or SuperAdmin or CompanyAdmin or HrManager or TeamManager or Employee);

    /// <summary>Names that carry built-in rights, so a company cannot use them for a role of its own.</summary>
    public static bool IsReserved(string? role) => !IsCustom(role);

    public static void EnsureCanAssign(ICurrentUser caller, string? targetRole)
    {
        if (!caller.IsAuthenticated || string.IsNullOrWhiteSpace(targetRole)) return;

        var target = Normalize(targetRole);
        var own = Normalize(caller.Role);
        var allowed = own switch
        {
            SuperAdmin => true,
            CompanyAdmin => target != SuperAdmin,
            HrManager => target is not (SuperAdmin or CompanyAdmin),
            _ => target == Employee,
        };
        if (!allowed)
        {
            throw new ForbiddenException("You cannot assign a role with more access than your own.");
        }
    }

    /// <summary>Stops HR and custom roles from changing an administrator's record, password link or Face ID.</summary>
    public static async Task EnsureCanManageAsync(IUnitOfWork uow, ICurrentUser caller, Employee target, CancellationToken ct = default)
    {
        if (!caller.IsAuthenticated || IsSuperAdmin(caller.Role) || caller.EmployeeId == target.Id) return;

        var targetRole = await RoleOfAsync(uow, target, ct);
        if (IsSuperAdmin(targetRole) || (IsAdmin(targetRole) && !IsAdmin(caller.Role)))
        {
            throw new ForbiddenException("Only an administrator can manage an administrator's account.");
        }
    }

    /// <summary>
    /// True when the caller is deciding on their own leave, correction, overtime or loan. Another HR person or an
    /// administrator must do it. Administrators are not limited: nobody in the company is above them.
    /// </summary>
    public static async Task<bool> IsOwnRequestAsync(IUnitOfWork uow, ICurrentUser caller, Guid employeeId, CancellationToken ct = default)
    {
        if (!caller.IsAuthenticated || IsAdmin(caller.Role)) return false;
        if (caller.EmployeeId is { } own) return own == employeeId;
        if (string.IsNullOrWhiteSpace(caller.Email)) return false;

        // The login may not be linked to the employee record yet; the email address still tells.
        var employee = await uow.Employees.GetByIdAsync(employeeId, ct);
        return string.Equals(employee?.Email, caller.Email, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task EnsureNotOwnRequestAsync(IUnitOfWork uow, ICurrentUser caller, Guid employeeId, CancellationToken ct = default)
    {
        if (await IsOwnRequestAsync(uow, caller, employeeId, ct))
        {
            throw new ForbiddenException("You cannot approve or reject your own request. Ask another HR person or an administrator.");
        }
    }

    /// <summary>An HR person does not open the record of another HR person or of an administrator.</summary>
    public static bool HidesProfileFrom(ICurrentUser caller, string? targetRole) =>
        Normalize(caller.Role) == HrManager && Normalize(targetRole) is (HrManager or CompanyAdmin or SuperAdmin);

    public static async Task EnsureNotOwnLeaveBalanceAsync(IUnitOfWork uow, ICurrentUser caller, Guid employeeId, CancellationToken ct = default)
    {
        if (await IsOwnRequestAsync(uow, caller, employeeId, ct))
        {
            throw new ForbiddenException("You cannot change your own leave balance. Ask another HR person or an administrator.");
        }
    }

    /// <summary>For actions that are HR's alone, even on the caller's own record.</summary>
    public static void EnsureNotSelfService(ICurrentUser caller)
    {
        if (caller.IsSelfServiceOnly())
        {
            throw new ForbiddenException("Only HR can do this.");
        }
    }

    public static async Task<string?> RoleOfAsync(IUnitOfWork uow, Employee employee, CancellationToken ct = default)
    {
        var user = await uow.Users.FirstOrDefaultAsync(
            uow.Users.Query()
                .Where(u => u.EmployeeId == employee.Id || u.Email == employee.Email)
                .OrderByDescending(u => u.EmployeeId == employee.Id), ct);
        return user is null ? null : (await uow.Roles.GetByIdAsync(user.RoleId, ct))?.Code;
    }
}
