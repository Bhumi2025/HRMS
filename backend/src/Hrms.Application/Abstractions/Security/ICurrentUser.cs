namespace Hrms.Application.Abstractions.Security;

/// <summary>Ambient information about the caller, populated from the JWT in the API layer.</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }

    Guid? UserId { get; }

    string? Email { get; }

    string? Role { get; }

    Guid? EmployeeId { get; }

    /// <summary>The company (tenant) the caller belongs to, from the validated token.</summary>
    Guid? CompanyId { get; }

    string? ClientUserAgent => null;

    /// <summary>
    /// True when a company-made role reached a self-service endpoint without permission for that module,
    /// so for this request it may only see its own records.
    /// </summary>
    bool IsLimitedToOwnRecords => false;

    bool IsInRole(string role);
}

public static class CurrentUserExtensions
{
    /// <summary>True when the caller is signed in but may only see their own records.</summary>
    public static bool IsSelfServiceOnly(this ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && !currentUser.IsHrOrAdmin();

    /// <summary>Rejects a self-service caller who targets anyone other than themselves.</summary>
    public static void EnsureCanAccessEmployee(this ICurrentUser currentUser, Guid employeeId)
    {
        if (currentUser.IsSelfServiceOnly() && currentUser.EmployeeId != employeeId)
        {
            throw new Hrms.Application.Common.ForbiddenException("You can only access your own records.");
        }
    }

    /// <summary>
    /// The employee id a list query must be limited to: the caller's own id for self-service users
    /// (Guid.Empty, matching nothing, when they have no employee record), or null for HR and admins.
    /// </summary>
    public static Guid? SelfServiceScope(this ICurrentUser currentUser) =>
        currentUser.IsSelfServiceOnly() ? currentUser.EmployeeId ?? Guid.Empty : null;

    public static bool IsHrOrAdmin(this ICurrentUser currentUser)
    {
        if (currentUser.IsLimitedToOwnRecords)
        {
            return false;
        }

        if (currentUser.IsInRole("Admin") ||
            currentUser.IsInRole("HR") ||
            currentUser.IsInRole("SuperAdmin") ||
            currentUser.IsInRole("Super Admin") ||
            currentUser.IsInRole("CompanyAdmin") ||
            currentUser.IsInRole("Company Admin") ||
            currentUser.IsInRole("HRManager") ||
            currentUser.IsInRole("HrManager") ||
            currentUser.IsInRole("HR Manager") ||
            currentUser.IsInRole("HrAdmin"))
        {
            return true;
        }

        return currentUser.IsAuthenticated
               && !string.IsNullOrWhiteSpace(currentUser.Role)
               && !currentUser.IsInRole("Employee");
    }
}
