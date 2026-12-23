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

    bool IsInRole(string role);
}

public static class CurrentUserExtensions
{
    public static bool IsHrOrAdmin(this ICurrentUser currentUser)
    {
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
