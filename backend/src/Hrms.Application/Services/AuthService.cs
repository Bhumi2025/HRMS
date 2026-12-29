using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;

namespace Hrms.Application.Services;

public sealed class AuthService : IAuthService
{
    private readonly IUnitOfWork _uow;
    private readonly ITenantDatabaseService _tenantDb;
    private readonly ITenantResolutionService _tenants;
    private readonly ITenantContext _tenantContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IJwtTokenService _tokenService;
    private readonly IMasterUnitOfWork? _master;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, string> UnknownAccountHash = new();

    public AuthService(
        IUnitOfWork uow,
        ITenantDatabaseService tenantDb,
        ITenantResolutionService tenants,
        ITenantContext tenantContext,
        IPasswordHasher passwordHasher,
        IJwtTokenService tokenService,
        IMasterUnitOfWork? master = null)
    {
        _uow = uow;
        _tenantDb = tenantDb;
        _tenants = tenants;
        _tenantContext = tenantContext;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
        _master = master;
    }

    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var email = request.Email.Trim().ToLowerInvariant();

        // Resolve the tenant from the (optional) company code, or by admin/contact email if omitted.
        // A blank code falls back to the default company if no company matches the email.
        ResolvedTenant? tenant = null;
        if (!string.IsNullOrWhiteSpace(request.CompanyCode))
        {
            tenant = await _tenants.ResolveByCodeAsync(request.CompanyCode.Trim(), ct);
        }
        else
        {
            tenant = await _tenants.ResolveByEmailAsync(email, ct)
                     ?? await _tenants.ResolveDefaultAsync(ct);
        }

        if (tenant is null)
        {
            throw new UnauthorizedException("Unknown company code.");
        }

        if (!tenant.IsDefault && tenant.Status != CompanyStatus.Active)
        {
            throw tenant.Status == CompanyStatus.Suspended
                ? new ForbiddenException("This company has been suspended. Contact your administrator.")
                : new ForbiddenException("This company is not active yet.");
        }

        if (string.IsNullOrWhiteSpace(tenant.DatabaseName))
        {
            throw new InvalidOperationException("The company database has not been provisioned.");
        }

        var user = await _tenantDb.FindUserByEmailAsync(tenant.DatabaseName, email, ct);

        // The stored hash is the only accepted credential. It is checked before anything is said about the account,
        // and an unknown email costs the same time, so the answer does not reveal which accounts exist.
        var passwordMatches = _passwordHasher.Verify(
            request.Password,
            string.IsNullOrEmpty(user?.PasswordHash) ? UnknownAccountHash.GetOrAdd(_passwordHasher.GetType(), _ => _passwordHasher.Hash(Guid.NewGuid().ToString())) : user.PasswordHash);
        if (user is null || !passwordMatches)
        {
            throw new UnauthorizedException();
        }

        if (!user.IsActive || user.IsOffboarded || user.EmployeeStatus is EmploymentStatus.Terminated or EmploymentStatus.Resigned)
        {
            throw new ForbiddenException("Your account has been deactivated. Please contact HR.");
        }

        await _tenantDb.RecordLoginAsync(tenant.DatabaseName, user.Id, ct);

        var token = _tokenService.CreateToken(new TokenSubject(
            user.Id,
            user.FullName,
            user.Initials,
            user.Email,
            user.RoleName,
            user.EmployeeId,
            tenant.CompanyId,
            tenant.Code,
            CredentialStamp.Compute(user.PasswordHash)));

        return new LoginResponse(token.AccessToken, token.ExpiresAtUtc, ToDto(user, tenant));
    }

    public async Task<UserDto> GetCurrentUserAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await _uow.Users.GetWithRoleAsync(userId, ct)
                   ?? throw NotFoundException.For("User", userId);

        if (!user.IsActive)
        {
            throw new ForbiddenException("Your account has been deactivated. Please contact HR.");
        }

        var empId = user.EmployeeId;
        if (!empId.HasValue)
        {
            var matchedEmp = await _uow.Employees.FirstOrDefaultAsync(
                _uow.Employees.Query().Where(e => e.Email.ToLower() == user.Email.ToLower()), ct);
            empId = matchedEmp?.Id;
        }

        if (empId.HasValue)
        {
            var emp = await _uow.Employees.GetByIdAsync(empId.Value, ct);
            if (await EmployeeAccess.IsBlockedAsync(_uow, emp, ct))
            {
                throw new ForbiddenException("Your account has been deactivated. Please contact HR.");
            }
        }

        var tenant = _tenantContext.Tenant;

        return new UserDto(
            user.Id,
            user.FullName,
            user.Email,
            user.Initials,
            user.Role?.Name ?? "Employee",
            user.Role?.Code ?? "Employee",
            user.EmployeeId ?? empId,
            tenant?.CompanyId,
            tenant?.Name,
            tenant?.Code,
            tenant?.LogoUrl);
    }

    private async Task<IReadOnlyList<User>> UsersWithRolesAsync(CancellationToken ct)
    {
        var roles = (await _uow.Roles.ListAsync(ct)).ToDictionary(r => r.Id);
        var users = await _uow.Users.ListAsync(ct);
        foreach (var user in users) user.Role ??= roles.GetValueOrDefault(user.RoleId);
        return users;
    }

    public async Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default)
    {
        var user = await _uow.Users.GetByIdAsync(userId, ct)
                   ?? throw NotFoundException.For("User", userId);

        if (!_passwordHasher.Verify(request.CurrentPassword, user.PasswordHash))
        {
            throw new ValidationException("Current password is incorrect.");
        }

        if (request.CurrentPassword == request.NewPassword)
        {
            throw new ValidationException("The new password must be different from the current password.");
        }

        PasswordValidator.ValidateOrThrow(request.NewPassword);

        user.PasswordHash = _passwordHasher.Hash(request.NewPassword);
        _uow.Users.Update(user);

        // Fetch employee details if linked to an employee profile
        string empName = user.FullName;
        string empCode = "";
        Employee? emp = null;
        if (user.EmployeeId.HasValue)
        {
            emp = await _uow.Employees.GetByIdAsync(user.EmployeeId.Value, ct);
        }
        else if (!string.IsNullOrWhiteSpace(user.Email))
        {
            emp = await _uow.Employees.FirstOrDefaultAsync(
                _uow.Employees.Query().Where(e => e.Email.ToLower() == user.Email.ToLower()), ct);
        }

        if (emp != null)
        {
            empName = emp.FullName;
            empCode = emp.EmployeeCode;
            if (emp.Password is not null)
            {
                emp.Password = null;
                _uow.Employees.Update(emp);
            }
        }

        await _uow.Notifications.AddRangeAsync(
            PasswordNotice.For(await UsersWithRolesAsync(ct), empName, empCode, "changed their account password"), ct);

        await _uow.SaveChangesAsync(ct);
    }

    public async Task<UserDto> UpdateProfileAsync(Guid userId, UpdateProfileRequest request, CancellationToken ct = default)
    {
        var user = await _uow.Users.GetWithRoleAsync(userId, ct)
                   ?? throw NotFoundException.For("User", userId);

        if (!string.IsNullOrWhiteSpace(request.FullName))
        {
            var parts = (request.FullName.Trim()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var firstName = PersonName.Clean(parts[0], "First name", required: true)!;
            var lastName = PersonName.Clean(string.Join(' ', parts.Skip(1)), "Last name", required: user.EmployeeId.HasValue);
            if (lastName is not null) PersonName.EnsureDifferent(firstName, null, lastName);
            var fullName = lastName is null ? firstName : $"{firstName} {lastName}";
            user.FullName = fullName;
            user.Initials = Formatting.Initials(user.FullName);
            _uow.Users.Update(user);

            if (user.EmployeeId.HasValue)
            {
                var linkedEmp = await _uow.Employees.GetByIdAsync(user.EmployeeId.Value, ct);
                if (linkedEmp is not null)
                {
                    linkedEmp.FirstName = firstName;
                    linkedEmp.LastName = lastName ?? string.Empty;
                    linkedEmp.MiddleName = null; // It is already part of the full name that was typed.
                    _uow.Employees.Update(linkedEmp);
                }
            }

            await _uow.SaveChangesAsync(ct);

            if (_master is not null && _tenantContext.CompanyId is { } compId)
            {
                var company = await _master.Companies.GetByIdAsync(compId, ct);
                if (company is not null &&
                    string.Equals(company.AdminEmail.Trim(), user.Email.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    company.AdminFullName = fullName;
                    _master.Companies.Update(company);
                    await _master.SaveChangesAsync(ct);
                    _tenants.InvalidateCache(company.Id, company.Code);
                }
            }
        }

        var tenant = _tenantContext.Tenant;
        return new UserDto(
            user.Id,
            user.FullName,
            user.Email,
            user.Initials,
            user.Role?.Name ?? "Employee",
            user.Role?.Code ?? "Employee",
            user.EmployeeId,
            tenant?.CompanyId,
            tenant?.Name,
            tenant?.Code,
            tenant?.LogoUrl);
    }

    private static UserDto ToDto(TenantUserRecord user, ResolvedTenant tenant) => new(
        user.Id,
        user.FullName,
        user.Email,
        user.Initials,
        user.RoleName,
        user.RoleCode,
        user.EmployeeId,
        tenant.CompanyId,
        tenant.Name,
        tenant.Code,
        tenant.LogoUrl);
}
