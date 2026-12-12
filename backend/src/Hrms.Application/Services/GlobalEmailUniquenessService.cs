using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Tenancy;

namespace Hrms.Application.Services;

/// <summary>
/// Checks email uniqueness across the master company registry and every registered
/// tenant database so one email can never be bound to multiple tenants or roles.
/// </summary>
public sealed class GlobalEmailUniquenessService : IGlobalEmailUniquenessService
{
    private readonly IMasterUnitOfWork _master;
    private readonly ITenantDatabaseService _tenantDb;

    public GlobalEmailUniquenessService(IMasterUnitOfWork master, ITenantDatabaseService tenantDb)
    {
        _master = master;
        _tenantDb = tenantDb;
    }

    public async Task<GlobalEmailConflict?> FindConflictAsync(
        string email,
        Guid? excludeCompanyId = null,
        EmailCheckScope scope = EmailCheckScope.AllTenants,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        var lower = email.Trim().ToLowerInvariant();
        var companies = await _master.Companies.ListAsync(null, ct);
        var currentCompany = excludeCompanyId.HasValue
            ? companies.FirstOrDefault(c => c.Id == excludeCompanyId.Value)
            : null;

        foreach (var company in companies)
        {
            var isSameCompany = excludeCompanyId.HasValue && company.Id == excludeCompanyId.Value;

            if (!string.IsNullOrWhiteSpace(company.AdminEmail) &&
                string.Equals(company.AdminEmail.Trim(), lower, StringComparison.OrdinalIgnoreCase))
            {
                if (scope != EmailCheckScope.OtherTenantsOnly || !isSameCompany)
                {
                    return new GlobalEmailConflict(lower, company.Id, company.Code, company.Name, IsMasterAdminOrContact: true);
                }
            }

            if (!string.IsNullOrWhiteSpace(company.ContactEmail) &&
                string.Equals(company.ContactEmail.Trim(), lower, StringComparison.OrdinalIgnoreCase))
            {
                if (scope == EmailCheckScope.AllTenants || !isSameCompany)
                {
                    return new GlobalEmailConflict(lower, company.Id, company.Code, company.Name, IsMasterAdminOrContact: true);
                }
            }
        }

        var checkedDbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (scope != EmailCheckScope.AllTenants &&
            currentCompany is not null &&
            !string.IsNullOrWhiteSpace(currentCompany.DatabaseName))
        {
            checkedDbs.Add(currentCompany.DatabaseName.Trim());
        }

        foreach (var company in companies)
        {
            if (scope != EmailCheckScope.AllTenants &&
                excludeCompanyId.HasValue &&
                company.Id == excludeCompanyId.Value)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(company.DatabaseName))
            {
                continue;
            }

            var dbName = company.DatabaseName.Trim();
            if (!checkedDbs.Add(dbName))
            {
                continue;
            }

            if (await _tenantDb.EmailExistsAsync(dbName, lower, ct))
            {
                return new GlobalEmailConflict(lower, company.Id, company.Code, company.Name, IsMasterAdminOrContact: false);
            }
        }

        return null;
    }
}
