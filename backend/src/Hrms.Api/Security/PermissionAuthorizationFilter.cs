using System.Security.Claims;
using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Common;
using Hrms.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Api.Security;

/// <summary>
/// Enforces dynamic database-driven permissions across API endpoints.
/// Supports opt-outs for auth endpoints, user navigation, public routes, and user self-service.
/// Ensures Super Admin and Company Admin are never locked out of Settings, Roles, Permissions and Navigation.
/// </summary>
public sealed class PermissionAuthorizationFilter : IAsyncActionFilter
{
    private static readonly HashSet<string> OptOutPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/navigation/user",
        "/api/files",
        "/health",
        "/swagger",
        "/"
    };

    private static readonly Dictionary<string, string> PathToModuleCode = new(StringComparer.OrdinalIgnoreCase)
    {
        { "/api/files", "DOCS" },
        { "/api/employees", "EMPL" },
        { "/api/shift", "SHIF" },
        { "/api/roster", "SHIF" },
        { "/api/attendance", "ATTD" },
        { "/api/leave", "LEAV" },
        { "/api/payroll", "PAYR" },
        { "/api/payslips", "PAYS" },
        { "/api/onboarding", "ONBD" },
        { "/api/offboarding", "EMPL" },
        { "/api/documents", "DOCS" },
        { "/api/approvals", "APPR" },
        { "/api/reports", "REPT" },
        { "/api/company", "COMP" },
        { "/api/organization", "COMP" },
        { "/api/roles", "SETT" },
        { "/api/navigation", "SETT" },
        { "/api/keygroups", "SETT" },
        { "/api/options", "SETT" },
        { "/api/erp", "SETT" },
        { "/api/assets", "DOCS" },
        { "/api/support", "DOCS" },
        { "/api/tasks", "DASH" },
        { "/api/performance", "DASH" },
        { "/api/announcements", "DASH" },
        { "/api/dashboard", "DASH" }
    };

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var endpoint = context.HttpContext.GetEndpoint();

        // Every signed-in caller, whatever the role or endpoint, must still have a live account and current password.
        if (endpoint?.Metadata.GetMetadata<IAllowAnonymous>() == null)
        {
            var rejection = await CheckSessionAsync(context.HttpContext);
            if (rejection != null)
            {
                context.Result = rejection;
                return;
            }
        }

        if (endpoint != null)
        {
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null ||
                endpoint.Metadata.GetMetadata<OptOutPermissionAttribute>() != null)
            {
                await next();
                return;
            }
        }

        var path = context.HttpContext.Request.Path.Value ?? string.Empty;

        // 1. Opt-out for auth (login, logout, refresh, etc.) and user's own navigation
        if (path.StartsWith("/api/auth", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase) ||
            OptOutPaths.Contains(path))
        {
            await next();
            return;
        }

        // 2. Unauthenticated requests are handled by standard ASP.NET Core authentication/challenge
        var user = context.HttpContext.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            await next();
            return;
        }

        var roleName = user.FindFirstValue(ClaimTypes.Role) ?? string.Empty;

        // 3. Platform bypass for Super Admin
        if (roleName.Equals("Super Admin", StringComparison.OrdinalIgnoreCase) ||
            roleName.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase))
        {
            await next();
            return;
        }

        // Lockout protection: Company Admin ALWAYS retains full access to Settings, Roles, Permissions, Navigation
        bool isCompanyAdmin = roleName.Equals("Company Admin", StringComparison.OrdinalIgnoreCase) ||
                              roleName.Equals("CompanyAdmin", StringComparison.OrdinalIgnoreCase);

        var isEmployeeRole = roleName.Equals("Employee", StringComparison.OrdinalIgnoreCase);

        // 4. Employee self-service opt-outs (personal data operations and read-only lookups)
        var empClaim = user.FindFirstValue("employeeId");
        bool isOwnEmployeePath = false;
        if (!string.IsNullOrWhiteSpace(empClaim))
        {
            if (path.StartsWith($"/api/employees/{empClaim}", StringComparison.OrdinalIgnoreCase))
            {
                isOwnEmployeePath = true;
            }
            else if (path.StartsWith("/api/employees/", StringComparison.OrdinalIgnoreCase))
            {
                var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length >= 3 && Guid.TryParse(segments[2], out var targetId) && Guid.TryParse(empClaim, out var userEmpId) && targetId == userEmpId)
                {
                    isOwnEmployeePath = true;
                }
            }
        }

        if (path.StartsWith("/api/employees/me", StringComparison.OrdinalIgnoreCase) ||
            isOwnEmployeePath ||
            (isEmployeeRole && path.StartsWith("/api/documents", StringComparison.OrdinalIgnoreCase)) ||
            // The service allows this for HR, or for the caller's own record.
            (path.StartsWith("/api/attendance/employees/", StringComparison.OrdinalIgnoreCase) && path.EndsWith("/enroll-face", StringComparison.OrdinalIgnoreCase)) ||
            path.StartsWith("/api/files", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/attendance/today", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/attendance/punch", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/attendance/punches/today", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/attendance/enrolled-faces", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/attendance/clock-in", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/attendance/clock-out", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/dashboard/me", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/payslips/my", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/payroll/me/payslips", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/notifications", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/profile", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/face-recognition", StringComparison.OrdinalIgnoreCase) ||
            (context.HttpContext.Request.Method == "GET" && (
                path.StartsWith("/api/organization/company", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/api/organization/departments", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/api/organization/designations", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/api/organization/branches", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/api/organization/holidays", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/api/options/group", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/api/options/groups", StringComparison.OrdinalIgnoreCase)
            )) ||
            (context.HttpContext.Request.Method == "POST" && path.StartsWith("/api/options/multiple", StringComparison.OrdinalIgnoreCase)))
        {
            await next();
            return;
        }

        // 5. Determine target module code from route path
        string? moduleCode = null;
        foreach (var (prefix, code) in PathToModuleCode)
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                moduleCode = code;
                break;
            }
        }

        // If not mapped to a known module, deny by default for non-admin roles
        if (moduleCode == null)
        {
            context.Result = new ObjectResult(new { message = $"Access denied: endpoint '{path}' is not mapped to an authorized module." })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }

        // Lockout protection: Company Admin is guaranteed full read/write access to Settings
        if (isCompanyAdmin && moduleCode == "SETT")
        {
            await next();
            return;
        }

        // 6. Check database permissions via tenant UnitOfWork
        var uow = context.HttpContext.RequestServices.GetService(typeof(IUnitOfWork)) as IUnitOfWork;
        if (uow == null)
        {
            await next();
            return;
        }

        var dbRole = await uow.Roles.FirstOrDefaultAsync(
            uow.Roles.Query().Where(r => r.Name.ToLower() == roleName.ToLower() || r.Code.ToLower() == roleName.ToLower()));

        if (dbRole == null)
        {
            context.Result = new ObjectResult(new { message = $"Access denied: role '{roleName}' not found." })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }

        var navItem = await uow.NavigationItems.FirstOrDefaultAsync(
            uow.NavigationItems.Query().Where(n => n.Code.ToLower() == moduleCode.ToLower()));

        // Onboarding creates employees via /api/employees and checks /api/employees/email-available:
        // allow callers granted ONBD when EMPL is absent/restricted.
        Domain.Entities.NavigationItem? secondaryNavItem = null;
        if (moduleCode == "EMPL" &&
            (path.StartsWith("/api/employees/email-available", StringComparison.OrdinalIgnoreCase) ||
             (context.HttpContext.Request.Method == "POST" && path.Equals("/api/employees", StringComparison.OrdinalIgnoreCase))))
        {
            secondaryNavItem = await uow.NavigationItems.FirstOrDefaultAsync(
                uow.NavigationItems.Query().Where(n => n.Code.ToLower() == "onbd"));
        }

        if (navItem == null && secondaryNavItem == null)
        {
            // If the navigation item doesn't exist yet, proceed
            await next();
            return;
        }

        var method = context.HttpContext.Request.Method;
        bool isCompanyProfileEdit = path.StartsWith("/api/organization/company", StringComparison.OrdinalIgnoreCase);
        bool IsPermAllowed(Domain.Entities.RoleNavigation? p)
        {
            if (p == null) return false;
            if (p.IsFull) return true;
            return method switch
            {
                "GET" => p.IsView,
                "POST" => isCompanyProfileEdit ? p.IsEdit : p.IsCreate,
                "PUT" or "PATCH" => p.IsEdit,
                "DELETE" => p.IsDelete,
                _ => true
            };
        }

        var perm = navItem == null
            ? null
            : await uow.RoleNavigations.FirstOrDefaultAsync(
                uow.RoleNavigations.Query().Where(rn => rn.RoleId == dbRole.Id && rn.NavigationItemId == navItem.Id));

        var secondaryPerm = secondaryNavItem == null
            ? null
            : await uow.RoleNavigations.FirstOrDefaultAsync(
                uow.RoleNavigations.Query().Where(rn => rn.RoleId == dbRole.Id && rn.NavigationItemId == secondaryNavItem.Id));

        if (perm == null && secondaryPerm == null)
        {
            context.Result = new ObjectResult(new { errorCode = "PERMISSION_DENIED", message = $"Access denied: no permissions granted for module '{navItem?.Title ?? secondaryNavItem?.Title ?? moduleCode}'." })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }

        if (!IsPermAllowed(perm) && !IsPermAllowed(secondaryPerm))
        {
            context.Result = new ObjectResult(new { errorCode = "PERMISSION_DENIED", message = $"Access denied: you do not have permission for {method} operations on '{navItem?.Title ?? secondaryNavItem?.Title ?? moduleCode}'." })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }

        await next();
    }

    private static async Task<IActionResult?> CheckSessionAsync(HttpContext http)
    {
        var user = http.User;
        if (user?.Identity?.IsAuthenticated != true ||
            http.RequestServices.GetService(typeof(IUnitOfWork)) is not IUnitOfWork uow ||
            !Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            return null;
        }

        Guid? employeeId = Guid.TryParse(user.FindFirstValue("employeeId"), out var claimEmployeeId) ? claimEmployeeId : null;

        // Not found is expected for a Super Admin who is viewing another company's database.
        var dbUser = await uow.Users.GetByIdAsync(userId);
        if (dbUser != null)
        {
            if (!dbUser.IsActive)
            {
                return Deactivated();
            }

            var stamp = user.FindFirstValue(CredentialStamp.ClaimType);
            if (stamp != null && stamp != CredentialStamp.Compute(dbUser.PasswordHash))
            {
                return new ObjectResult(new
                {
                    errorCode = "SESSION_EXPIRED",
                    title = "Your password was changed. Please sign in again.",
                    message = "Your password was changed. Please sign in again."
                })
                {
                    StatusCode = StatusCodes.Status401Unauthorized
                };
            }

            employeeId ??= dbUser.EmployeeId;
            if (!employeeId.HasValue && !string.IsNullOrWhiteSpace(dbUser.Email))
            {
                var email = dbUser.Email.ToLower();
                employeeId = (await uow.Employees.FirstOrDefaultAsync(
                    uow.Employees.Query().Where(e => e.Email.ToLower() == email)))?.Id;
            }
        }

        if (!employeeId.HasValue)
        {
            return null;
        }

        var employee = await uow.Employees.GetByIdAsync(employeeId.Value);
        if (employee is { Status: EmploymentStatus.Offboarding or EmploymentStatus.Terminated or EmploymentStatus.Resigned })
        {
            return Deactivated();
        }

        var accessRevoked = await uow.OffboardingRecords.AnyAsync(
            uow.OffboardingRecords.Query().Where(o =>
                o.EmployeeId == employeeId.Value && (o.Status == Domain.Entities.OffboardingStatus.Completed || o.AccessRevoked)));
        return accessRevoked ? Deactivated() : null;
    }

    private static ObjectResult Deactivated() => new(new
    {
        errorCode = "ACCOUNT_DEACTIVATED",
        message = "Your account has been deactivated. Please contact HR.",
        title = "Your account has been deactivated. Please contact HR."
    })
    {
        StatusCode = StatusCodes.Status403Forbidden
    };
}
