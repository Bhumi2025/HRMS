using Hrms.Application.DTOs;
using Hrms.Domain.Enums;

namespace Hrms.Application.Abstractions.Tenancy;

/// <summary>A company resolved to its tenant database, used to route a request.</summary>
public sealed record ResolvedTenant(
    Guid CompanyId,
    string Code,
    string Name,
    string? DatabaseName,
    CompanyStatus Status,
    bool IsDefault,
    string? LogoUrl = null);

/// <summary>Holds the tenant resolved for the current request.</summary>
public interface ITenantContext
{
    ResolvedTenant? Tenant { get; }

    Guid? CompanyId { get; }

    void Set(ResolvedTenant? tenant);
}

/// <summary>Builds tenant connection strings safely from a sanitized database name.</summary>
public interface ITenantConnectionFactory
{
    /// <summary>Runtime (least-privilege) connection for a tenant database.</summary>
    string BuildTenant(string databaseName);

    /// <summary>Elevated connection used to create a tenant database during provisioning.</summary>
    string BuildProvisioning(string databaseName);

    /// <summary>Connection string used when no tenant has been resolved (the default tenant).</summary>
    string BuildDefault();
}

/// <summary>Supplies the connection string for the tenant resolved for the current request.</summary>
public interface ITenantConnectionResolver
{
    string GetConnectionString();
}

/// <summary>Looks up companies in the master registry (server-side, trusted).</summary>
public interface ITenantResolutionService
{
    Task<ResolvedTenant?> ResolveByCodeAsync(string code, CancellationToken ct = default);

    Task<ResolvedTenant?> ResolveByIdAsync(Guid companyId, CancellationToken ct = default);

    Task<ResolvedTenant?> ResolveDefaultAsync(CancellationToken ct = default);

    Task<ResolvedTenant?> ResolveByEmailAsync(string email, CancellationToken ct = default);

    void InvalidateCache(Guid companyId, string code);
}

/// <summary>A tenant user projection needed to authenticate without loading the whole graph.</summary>
public sealed record TenantUserRecord(
    Guid Id,
    string Email,
    string FullName,
    string Initials,
    string PasswordHash,
    bool IsActive,
    Guid? EmployeeId,
    string RoleName,
    string RoleCode,
    EmploymentStatus? EmployeeStatus = null,
    bool IsOffboarded = false);

/// <summary>The minimal defaults written into a freshly provisioned tenant database.</summary>
public sealed record TenantBootstrap(
    string CompanyName,
    string AdminEmail,
    string AdminFullName,
    string AdminPasswordHash,
    string Currency = "USD",
    string? LogoUrl = null);

/// <summary>An enrolled employee face projection loaded from a resolved tenant database for biometric login.</summary>
public sealed record TenantFaceCandidate(
    Guid EmployeeId,
    string EmployeeCode,
    string FullName,
    string Email,
    EmploymentStatus EmployeeStatus,
    bool IsOffboarded,
    string FaceDescriptor,
    string? FacePhotoUrl,
    DateTime? FaceEnrolledAtUtc,
    Guid? UserId,
    string? UserEmail,
    string? UserFullName,
    string? UserInitials,
    bool UserIsActive,
    string RoleName,
    string RoleCode,
    string? CredentialStamp = null);

/// <summary>Performs the EF Core work required to create and initialize a tenant database.</summary>
public interface ITenantDatabaseService
{
    Task<bool> DatabaseExistsAsync(string databaseName, CancellationToken ct = default);

    /// <summary>Creates the database (if missing) and applies the tenant migrations only.</summary>
    Task ProvisionSchemaAsync(string databaseName, CancellationToken ct = default);

    /// <summary>Writes the roles, initial admin login and default settings (idempotent).</summary>
    Task BootstrapAsync(string databaseName, TenantBootstrap bootstrap, CancellationToken ct = default);

    Task<TenantUserRecord?> FindUserByEmailAsync(string databaseName, string email, CancellationToken ct = default);

    Task<IReadOnlyList<TenantFaceCandidate>> GetFaceLoginCandidatesAsync(string databaseName, CancellationToken ct = default);

    Task RecordLoginAsync(string databaseName, Guid userId, CancellationToken ct = default);

    Task SetUserPasswordAsync(string databaseName, string email, string passwordHash, CancellationToken ct = default);

    /// <summary>Tells that company's admins and HR that this account's password was set. Never includes the password.</summary>
    Task NotifyPasswordChangedAsync(string databaseName, string email, string how, CancellationToken ct = default) => Task.CompletedTask;

    Task<bool> EmailExistsAsync(string databaseName, string email, CancellationToken ct = default);

    Task SyncCompanyMetadataAsync(
        string databaseName,
        string oldAdminEmail,
        string newAdminEmail,
        string adminFullName,
        string companyName,
        string? contactEmail,
        string? timeZone,
        string? logoUrl,
        bool isDefault,
        string? resetPasswordHash = null,
        CancellationToken ct = default);

    Task<int> CountUsersAsync(string databaseName, CancellationToken ct = default);

    Task<IReadOnlyList<CompanyEmployeeSummaryDto>> GetEmployeesAsync(string databaseName, CancellationToken ct = default);

    /// <summary>Safely drops a tenant database.</summary>
    Task DropDatabaseAsync(string databaseName, CancellationToken ct = default);
}

public enum EmailCheckScope
{
    /// <summary>Check all companies in the master registry and all tenant databases.</summary>
    AllTenants = 0,

    /// <summary>Check AdminEmail on all companies, plus ContactEmail and tenant databases for other companies.</summary>
    ForEmployeeInTenant = 1,

    /// <summary>Check master registry and tenant databases only for companies other than the excluded company.</summary>
    OtherTenantsOnly = 2,
}

public sealed record GlobalEmailConflict(
    string Email,
    Guid? CompanyId,
    string? CompanyCode,
    string? CompanyName,
    bool IsMasterAdminOrContact);

/// <summary>Enforces email uniqueness across the master registry and all tenant databases.</summary>
public interface IGlobalEmailUniquenessService
{
    Task<GlobalEmailConflict?> FindConflictAsync(
        string email,
        Guid? excludeCompanyId = null,
        EmailCheckScope scope = EmailCheckScope.AllTenants,
        CancellationToken ct = default);
}
