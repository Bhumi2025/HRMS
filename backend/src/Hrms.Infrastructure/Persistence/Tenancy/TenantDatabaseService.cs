using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrms.Infrastructure.Persistence.Tenancy;

/// <summary>
/// Performs the EF Core work needed to create and initialize a tenant database. Each call
/// opens a short-lived <see cref="HrmsDbContext"/> bound to the tenant connection string,
/// so provisioning never depends on the ambient request tenant.
/// </summary>
public sealed class TenantDatabaseService : ITenantDatabaseService
{
    private readonly ITenantConnectionFactory _factory;
    private readonly ILogger<TenantDatabaseService> _logger;

    public TenantDatabaseService(ITenantConnectionFactory factory, ILogger<TenantDatabaseService> logger)
    {
        _factory = factory;
        _logger = logger;
    }

    public async Task<bool> DatabaseExistsAsync(string databaseName, CancellationToken ct = default)
    {
        await using var db = Create(databaseName);
        return await db.Database.CanConnectAsync(ct);
    }

    public async Task ProvisionSchemaAsync(string databaseName, CancellationToken ct = default)
    {
        // The elevated connection is required to create the database; Migrate then applies
        // only the schema migrations (no data is copied from any other company).
        await using var db = Create(databaseName, provisioning: true);
        await db.Database.MigrateAsync(ct);

        await db.Database.ExecuteSqlRawAsync(TenantSchema.Sql, ct);
    }

    public async Task BootstrapAsync(string databaseName, TenantBootstrap bootstrap, CancellationToken ct = default)
    {
        await using var db = Create(databaseName);

        var roles = await db.Roles.ToListAsync(ct);

        Role EnsureRole(string code, string name, string description)
        {
            var role = roles.FirstOrDefault(r => r.Code.Equals(code, StringComparison.OrdinalIgnoreCase) || r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (role is null)
            {
                role = new Role { Code = code, Name = name, Description = description, IsSystem = true };
                db.Roles.Add(role);
                roles.Add(role);
            }
            else if (!role.IsSystem)
            {
                role.IsSystem = true;
            }

            return role;
        }

        var companyAdminRole = EnsureRole("CompanyAdmin", "Company Admin", "Manages this company");
        EnsureRole("HrManager", "HR Manager", "HR operations and approvals");
        var employeeRole = EnsureRole("Employee", "Employee", "Self-service portal");

        var generalDept = await db.Departments.FirstOrDefaultAsync(d => d.Name.ToLower() == "general", ct);
        if (generalDept is null)
        {
            generalDept = new Department
            {
                Name = "General",
                Code = "GEN",
                Description = "General department",
                IsActive = true,
            };
            db.Departments.Add(generalDept);
            await db.SaveChangesAsync(ct);
        }

        if (!await db.Designations.AnyAsync(d => d.Name.ToLower() == "employee" && d.DepartmentId == generalDept.Id, ct))
        {
            db.Designations.Add(new Designation
            {
                Name = "Employee",
                Grade = string.Empty,
                DepartmentId = generalDept.Id,
                Description = "Default employee designation",
            });
        }

        var email = bootstrap.AdminEmail.Trim().ToLowerInvariant();
        var normalizedEmail = email.ToUpperInvariant();

        if (!await db.Users.AnyAsync(u => u.NormalizedEmail == normalizedEmail, ct))
        {
            db.Users.Add(new User
            {
                Email = email,
                NormalizedEmail = normalizedEmail,
                PasswordHash = bootstrap.AdminPasswordHash,
                FullName = bootstrap.AdminFullName,
                Initials = Initials(bootstrap.AdminFullName),
                RoleId = companyAdminRole.Id,
                IsActive = true,
            });
        }

        if (!await db.CompanySettings.AnyAsync(ct))
        {
            db.CompanySettings.Add(new CompanySettings
            {
                CompanyName = bootstrap.CompanyName,
                PayrollCurrency = bootstrap.Currency,
                LogoUrl = bootstrap.LogoUrl,
            });
        }
        else if (!string.IsNullOrWhiteSpace(bootstrap.LogoUrl))
        {
            var existingSettings = await db.CompanySettings.FirstOrDefaultAsync(ct);
            if (existingSettings != null)
            {
                existingSettings.LogoUrl = bootstrap.LogoUrl;
            }
        }

        // Seed standard navigation items matching sidebar
        var standardNavs = new (string Code, string Title, string Route, string Icon, int Order)[]
        {
            ("DASH", "Dashboard", "/dashboard", "dashboard", 1),
            ("COMP", "Company", "/company", "company", 2),
            ("EMPL", "Employees", "/employees", "employees", 3),
            ("PROF", "Profile", "/employee-profile", "user", 4),
            ("SHIF", "Shift", "/shift", "clock", 5),
            ("ATTD", "Attendance", "/attendance", "attendance", 6),
            ("LEAV", "Leave", "/leave", "leave", 7),
            ("PAYR", "Payroll", "/payroll", "payroll", 8),
            ("PAYS", "Payslips", "/payslips", "payslip", 9),
            ("ONBD", "Onboarding", "/onboarding", "onboarding", 10),
            ("OFFB", "Offboarding", "/offboarding", "employees", 11),
            ("APPR", "Approvals", "/approvals", "approvals", 12),
            ("REPT", "Reports", "/reports", "reports", 13),
            ("SETT", "Settings", "/settings", "settings", 14),
        };

        var existingNavs = await db.NavigationItems.ToListAsync(ct);
        var navDict = existingNavs.ToDictionary(n => n.Code.ToUpperInvariant());

        foreach (var (code, title, route, icon, order) in standardNavs)
        {
            if (!navDict.ContainsKey(code))
            {
                var nav = new NavigationItem
                {
                    Code = code,
                    Title = title,
                    Route = route,
                    Icon = icon,
                    OrderIndex = order,
                    IsActive = true
                };
                db.NavigationItems.Add(nav);
            }
        }

        await db.SaveChangesAsync(ct);

        // Grant permissions to the administrative roles
        var allNavs = await db.NavigationItems.ToListAsync(ct);
        var adminRoleList = roles.Where(r => r.Code is "CompanyAdmin" or "HrManager" or "SuperAdmin").ToList();
        var existingPerms = await db.RoleNavigations.ToListAsync(ct);
        var permKeys = existingPerms.Select(p => $"{p.RoleId}:{p.NavigationItemId}").ToHashSet();

        foreach (var r in adminRoleList)
        {
            foreach (var n in allNavs)
            {
                if (r.Code == "HrManager" &&
                    (n.Code is "SETT" or "KEYG" or "NAVM" or "PERM" or "ROLE" ||
                     n.Route.StartsWith("/settings", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (!permKeys.Contains($"{r.Id}:{n.Id}"))
                {
                    db.RoleNavigations.Add(new RoleNavigation
                    {
                        RoleId = r.Id,
                        NavigationItemId = n.Id,
                        IsFull = true,
                        IsView = true,
                        IsCreate = true,
                        IsEdit = true,
                        IsDelete = true
                    });
                }
            }
        }

        // Self-service access for employees; without it every leave or correction request is refused.
        foreach (var n in allNavs.Where(n => n.Code is "DASH" or "PROF" or "ATTD" or "LEAV" or "PAYS"))
        {
            if (!permKeys.Contains($"{employeeRole.Id}:{n.Id}"))
            {
                db.RoleNavigations.Add(new RoleNavigation
                {
                    RoleId = employeeRole.Id,
                    NavigationItemId = n.Id,
                    IsView = true,
                    IsCreate = n.Code is "ATTD" or "LEAV",
                    IsEdit = n.Code is "DASH" or "PROF"
                });
            }
        }

        await db.SaveChangesAsync(ct);
        await Seed.TeamManagerRole.EnsureAsync(db, ct);

        if (!await db.LeaveTypes.AnyAsync(ct))
        {
            db.LeaveTypes.AddRange(
                new LeaveType { Name = "Casual Leave", MaxDaysPerYear = 12, IsPaid = true, Color = "#2563eb", Description = "Short personal leave" },
                new LeaveType { Name = "Sick Leave", MaxDaysPerYear = 10, IsPaid = true, Color = "#16a34a", Description = "Medical or illness related leave" },
                new LeaveType { Name = "Unpaid Leave", MaxDaysPerYear = 30, IsPaid = false, Color = "#dc2626", Description = "Leave without pay" });
        }

        if (!await db.KeyGroups.AnyAsync(ct))
        {
            var seedGroups = new (string Code, string Name, string[] Options)[]
            {
                ("BLOOD_GROUP", "Blood Group", new[] { "O+", "O-", "A+", "A-", "B+", "B-", "AB+", "AB-" }),
                ("GENDER", "Gender", new[] { "Male", "Female", "Other" }),
                ("MARITAL_STATUS", "Marital Status", new[] { "Single", "Married" }),
                ("EMPLOYMENT_TYPE", "Employment Type", new[] { "Full-time", "Part-time", "Contract", "Internship" }),
                ("PAYMENT_MODE", "Payment Mode", new[] { "Bank Transfer", "Cheque", "Cash" }),
                ("ASSET_TYPE", "Asset Type", new[] { "Laptop", "Monitor", "Keyboard", "Mouse", "Phone", "Access Card", "Other" }),
                ("SUPPORT_TYPE", "Support Type", new[] { "IT Hardware", "Software Access", "HR Policy", "Payroll Inquiry", "Facilities" }),
                ("PRIORITY", "Priority", new[] { "Low", "Medium", "High", "Critical" })
            };

            foreach (var (code, name, opts) in seedGroups)
            {
                var grp = new KeyGroup
                {
                    Code = code,
                    Name = name,
                    Description = $"{name} dictionary options",
                    IsGeneric = false
                };
                db.KeyGroups.Add(grp);
                await db.SaveChangesAsync(ct);

                var order = 1;
                foreach (var opt in opts)
                {
                    db.KeyStores.Add(new KeyStore
                    {
                        KeyGroupId = grp.Id,
                        Key = opt,
                        Value = opt,
                        DisplayOrder = order++,
                        IsActive = true
                    });
                }
            }
        }

        if (!await db.Shifts.AnyAsync(ct))
        {
            db.Shifts.Add(new Shift
            {
                Name = "Morning Shift",
                StartTime = new TimeOnly(9, 0),
                EndTime = new TimeOnly(18, 0),
                DailyHours = 9,
                WorkingDays = "Mon - Fri"
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task<DateOnly> CompanyTodayAsync(HrmsDbContext db, CancellationToken ct) =>
        EmployeeAccess.Today(await db.CompanySettings.OrderBy(c => c.CreatedAtUtc).Select(c => c.TimeZone).FirstOrDefaultAsync(ct));

    public async Task<TenantUserRecord?> FindUserByEmailAsync(string databaseName, string email, CancellationToken ct = default)
    {
        await using var db = Create(databaseName);
        var normalizedEmail = email.Trim().ToUpperInvariant();

        var record = await db.Users
            .AsNoTracking()
            .Where(u => u.NormalizedEmail == normalizedEmail)
            .Select(u => new
            {
                u.Id,
                u.Email,
                u.FullName,
                u.Initials,
                u.PasswordHash,
                u.IsActive,
                u.EmployeeId,
                RoleName = u.Role != null ? u.Role.Name : "Employee",
                RoleCode = u.Role != null ? u.Role.Code.ToString() : "Employee",
                EmployeeStatus = u.Employee != null ? (EmploymentStatus?)u.Employee.Status : null
            })
            .FirstOrDefaultAsync(ct);

        // Also check if there is an employee matching this email directly
        var empRecord = await db.Employees
            .AsNoTracking()
            .Where(e => e.Email.Trim().ToUpper() == normalizedEmail)
            .Select(e => new { e.Id, e.Status })
            .FirstOrDefaultAsync(ct);

        var employeeId = record?.EmployeeId ?? empRecord?.Id;
        var empStatus = record?.EmployeeStatus ?? empRecord?.Status;
        var isOffboarded = false;
        if (employeeId.HasValue && empStatus.HasValue)
        {
            var exits = await db.OffboardingRecords.AsNoTracking().Where(o => o.EmployeeId == employeeId.Value).ToListAsync(ct);
            isOffboarded = EmployeeAccess.IsBlocked(empStatus.Value, exits, await CompanyTodayAsync(db, ct));
        }

        if (record is null)
        {
            if (empRecord is not null && isOffboarded)
            {
                return new TenantUserRecord(
                    Guid.Empty,
                    email,
                    "",
                    "",
                    "",
                    false,
                    empRecord.Id,
                    "Employee",
                    "Employee",
                    empRecord.Status,
                    true);
            }

            return null;
        }

        return new TenantUserRecord(
            record.Id,
            record.Email,
            record.FullName,
            record.Initials,
            record.PasswordHash,
            record.IsActive,
            record.EmployeeId ?? empRecord?.Id,
            record.RoleName,
            record.RoleCode,
            empStatus,
            isOffboarded);
    }

    public async Task<IReadOnlyList<TenantFaceCandidate>> GetFaceLoginCandidatesAsync(string databaseName, CancellationToken ct = default)
    {
        await using var db = Create(databaseName);

        var employees = await db.Employees
            .AsNoTracking()
            .Where(e => !string.IsNullOrEmpty(e.FaceDescriptor))
            .Select(e => new
            {
                e.Id,
                e.EmployeeCode,
                e.FirstName,
                e.LastName,
                e.Email,
                e.Status,
                e.FaceDescriptor,
                e.FacePhotoUrl,
                e.FaceEnrolledAtUtc
            })
            .ToListAsync(ct);

        if (employees.Count == 0)
        {
            return Array.Empty<TenantFaceCandidate>();
        }

        var exitsByEmployee = (await db.OffboardingRecords.AsNoTracking().ToListAsync(ct)).ToLookup(o => o.EmployeeId);
        var today = await CompanyTodayAsync(db, ct);

        var users = await db.Users
            .AsNoTracking()
            .Where(u => u.EmployeeId != null || !string.IsNullOrEmpty(u.NormalizedEmail))
            .Select(u => new
            {
                u.Id,
                u.EmployeeId,
                u.Email,
                u.NormalizedEmail,
                u.FullName,
                u.Initials,
                u.IsActive,
                u.PasswordHash,
                RoleName = u.Role != null ? u.Role.Name : "Employee",
                RoleCode = u.Role != null ? u.Role.Code : "Employee"
            })
            .ToListAsync(ct);

        var usersByEmpId = users
            .Where(u => u.EmployeeId.HasValue)
            .GroupBy(u => u.EmployeeId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.IsActive).First());

        var usersByEmail = users
            .Where(u => !string.IsNullOrWhiteSpace(u.NormalizedEmail))
            .GroupBy(u => u.NormalizedEmail, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.IsActive).First(), StringComparer.OrdinalIgnoreCase);

        var result = new List<TenantFaceCandidate>(employees.Count);
        foreach (var e in employees)
        {
            var fullName = string.Join(' ', new[] { e.FirstName, e.LastName }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var empNormEmail = e.Email.Trim().ToUpperInvariant();

            if (!usersByEmpId.TryGetValue(e.Id, out var user) && !string.IsNullOrWhiteSpace(empNormEmail))
            {
                usersByEmail.TryGetValue(empNormEmail, out user);
            }

            var isOffboarded = EmployeeAccess.IsBlocked(e.Status, exitsByEmployee[e.Id].ToList(), today);

            result.Add(new TenantFaceCandidate(
                EmployeeId: e.Id,
                EmployeeCode: e.EmployeeCode,
                FullName: fullName,
                Email: e.Email,
                EmployeeStatus: e.Status,
                IsOffboarded: isOffboarded,
                FaceDescriptor: e.FaceDescriptor!,
                FacePhotoUrl: e.FacePhotoUrl,
                FaceEnrolledAtUtc: e.FaceEnrolledAtUtc,
                UserId: user?.Id,
                UserEmail: user?.Email,
                UserFullName: user?.FullName,
                UserInitials: user?.Initials,
                UserIsActive: user?.IsActive ?? false,
                RoleName: user?.RoleName ?? "Employee",
                RoleCode: user?.RoleCode ?? "Employee",
                CredentialStamp: Hrms.Application.Common.CredentialStamp.Compute(user?.PasswordHash)));
        }

        return result;
    }

    public async Task RecordLoginAsync(string databaseName, Guid userId, CancellationToken ct = default)
    {
        await using var db = Create(databaseName);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
        {
            return;
        }

        user.LastLoginAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
    }

    public async Task NotifyPasswordChangedAsync(string databaseName, string email, string how, CancellationToken ct = default)
    {
        await using var db = Create(databaseName);
        var users = await db.Users.Include(u => u.Role).Include(u => u.Employee).AsNoTracking().ToListAsync(ct);
        var normalized = email.Trim().ToUpperInvariant();
        if (users.FirstOrDefault(u => u.NormalizedEmail == normalized) is not { } account) return;

        db.Notifications.AddRange(PasswordNotice.For(users, account.FullName, account.Employee?.EmployeeCode, how));
        await db.SaveChangesAsync(ct);
    }

    public async Task SetUserPasswordAsync(string databaseName, string email, string passwordHash, CancellationToken ct = default)
    {
        await using var db = Create(databaseName);
        var normalizedEmail = email.Trim().ToUpperInvariant();

        var user = await db.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail, ct)
                   ?? throw new NotFoundException("The user account was not found.");

        user.PasswordHash = passwordHash;
        user.IsActive = true;

        var emp = await db.Employees.FirstOrDefaultAsync(e => e.Email.ToUpper() == normalizedEmail, ct);
        if (emp is not null)
        {
            emp.Password = null;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> EmailExistsAsync(string databaseName, string email, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(databaseName) || string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        var lowerEmail = email.Trim().ToLowerInvariant();
        var normalizedEmail = lowerEmail.ToUpperInvariant();

        try
        {
            await using var db = Create(databaseName);
            if (!await db.Database.CanConnectAsync(ct))
            {
                return false;
            }

            return await db.Users.AsNoTracking().AnyAsync(
                       u => u.NormalizedEmail == normalizedEmail || u.Email.ToLower() == lowerEmail,
                       ct)
                   || await db.Employees.AsNoTracking().AnyAsync(
                       e => e.Email.ToLower() == lowerEmail,
                       ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not verify email existence in tenant database '{DatabaseName}'.", databaseName);
            return false;
        }
    }

    public async Task SyncCompanyMetadataAsync(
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
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(databaseName))
        {
            return;
        }

        var oldLower = oldAdminEmail.Trim().ToLowerInvariant();
        var oldNorm = oldLower.ToUpperInvariant();
        var newLower = newAdminEmail.Trim().ToLowerInvariant();
        var newNorm = newLower.ToUpperInvariant();
        var emailChanged = !string.Equals(oldLower, newLower, StringComparison.OrdinalIgnoreCase);

        await using var db = Create(databaseName);
        if (!await db.Database.CanConnectAsync(ct))
        {
            return;
        }

        var adminUser = await db.Users
            .Include(u => u.Role)
            .FirstOrDefaultAsync(
                u => (u.NormalizedEmail == oldNorm || u.Email.ToLower() == oldLower) &&
                     (u.Role == null || u.Role.Code != "SuperAdmin"),
                ct);

        if (adminUser is null)
        {
            var candidates = await db.Users
                .Include(u => u.Role)
                .Where(u => u.Role != null && u.Role.Code == "CompanyAdmin")
                .ToListAsync(ct);
            if (candidates.Count == 1)
            {
                adminUser = candidates[0];
            }
        }

        if (emailChanged)
        {
            var existingOtherUser = await db.Users.AsNoTracking().AnyAsync(
                u => (u.NormalizedEmail == newNorm || u.Email.ToLower() == newLower) &&
                     (adminUser == null || u.Id != adminUser.Id),
                ct);
            var existingOtherEmployee = await db.Employees.AsNoTracking().AnyAsync(
                e => e.Email.ToLower() == newLower &&
                     (adminUser == null || !adminUser.EmployeeId.HasValue || e.Id != adminUser.EmployeeId.Value),
                ct);
            if (existingOtherUser || existingOtherEmployee)
            {
                throw new ConflictException($"Email '{newLower}' is already registered in this company. Email ID must be unique.");
            }
        }

        if (adminUser is not null)
        {
            adminUser.Email = newLower;
            adminUser.NormalizedEmail = newNorm;
            if (!string.IsNullOrWhiteSpace(adminFullName))
            {
                adminUser.FullName = adminFullName.Trim();
                adminUser.Initials = Initials(adminFullName.Trim());
            }
            if (emailChanged && !string.IsNullOrWhiteSpace(resetPasswordHash))
            {
                adminUser.PasswordHash = resetPasswordHash;
            }
            db.Users.Update(adminUser);

            if (adminUser.EmployeeId.HasValue)
            {
                var linkedEmp = await db.Employees.FirstOrDefaultAsync(e => e.Id == adminUser.EmployeeId.Value, ct);
                if (linkedEmp is not null)
                {
                    linkedEmp.Email = newLower;
                    if (!string.IsNullOrWhiteSpace(adminFullName))
                    {
                        var parts = adminFullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        linkedEmp.FirstName = parts.Length > 0 ? parts[0] : adminFullName.Trim();
                        linkedEmp.LastName = parts.Length > 1 ? string.Join(' ', parts.Skip(1)) : string.Empty;
                    }
                    db.Employees.Update(linkedEmp);
                }
            }
        }

        var settings = await db.CompanySettings.OrderBy(c => c.CreatedAtUtc).FirstOrDefaultAsync(ct);
        if (settings is not null)
        {
            if (!string.IsNullOrWhiteSpace(companyName))
            {
                settings.CompanyName = companyName.Trim();
            }
            if (!string.IsNullOrWhiteSpace(contactEmail))
            {
                settings.HrEmail = contactEmail.Trim().ToLowerInvariant();
            }
            else if (emailChanged && (string.IsNullOrWhiteSpace(settings.HrEmail) ||
                     string.Equals(settings.HrEmail.Trim(), oldLower, StringComparison.OrdinalIgnoreCase)))
            {
                settings.HrEmail = newLower;
            }
            if (timeZone is not null)
            {
                settings.TimeZone = timeZone.Trim();
            }
            if (logoUrl is not null)
            {
                settings.LogoUrl = string.IsNullOrWhiteSpace(logoUrl) ? null : logoUrl.Trim();
            }
            db.CompanySettings.Update(settings);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<int> CountUsersAsync(string databaseName, CancellationToken ct = default)
    {
        await using var db = Create(databaseName);
        return await db.Users.CountAsync(ct);
    }

    public async Task<IReadOnlyList<CompanyEmployeeSummaryDto>> GetEmployeesAsync(string databaseName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(databaseName))
        {
            return Array.Empty<CompanyEmployeeSummaryDto>();
        }

        try
        {
            await using var db = Create(databaseName);
            var items = await db.Employees
                .AsNoTracking()
                .Include(e => e.Department)
                .Include(e => e.Designation)
                .OrderBy(e => e.EmployeeCode)
                .ToListAsync(ct);

            return items.Select(e => new CompanyEmployeeSummaryDto(
                e.Id,
                e.EmployeeCode,
                $"{e.FirstName} {e.LastName}".Trim(),
                e.Email,
                e.Department?.Name,
                e.Designation?.Name ?? (string.IsNullOrWhiteSpace(e.JobTitle) ? null : e.JobTitle),
                e.Status.ToString(),
                new DateTime(e.JoinDate.Year, e.JoinDate.Month, e.JoinDate.Day, 0, 0, 0, DateTimeKind.Utc)
            )).ToList();
        }
        catch
        {
            return Array.Empty<CompanyEmployeeSummaryDto>();
        }
    }

    public async Task DropDatabaseAsync(string databaseName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(databaseName) || !Hrms.Application.Common.Tenancy.TenantNaming.IsValidDatabaseName(databaseName))
        {
            return;
        }

        // Safety guard: NEVER drop system or master/default databases
        var protectedDbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "master", "tempdb", "model", "msdb", "HRMS", "HRMSDefault", "HRMSNewDefault", "HRMSNewMaster", "HRMS_Master", "HRMS_Dummy", "HRMS_Dummy_Master", "HRMS_new_Defualt", "HRMS_new_master"
        };
        if (protectedDbs.Contains(databaseName))
        {
            _logger.LogWarning("Refusing to drop protected database {DbName}.", databaseName);
            return;
        }

        try
        {
            // Connect to master database to drop the tenant database forcefully
            var masterConnStr = _factory.BuildProvisioning("master");
            await using var conn = new SqlConnection(masterConnStr);
            await conn.OpenAsync(ct);

            var sql = $@"
IF EXISTS (SELECT 1 FROM sys.databases WHERE name = @dbName)
BEGIN
    ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE [{databaseName}];
END";
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.Add(new SqlParameter("@dbName", databaseName));
            await cmd.ExecuteNonQueryAsync(ct);

            // Forget kept-open connections, in case a company with the same database name is created later.
            await using (var pooled = new SqlConnection(_factory.BuildTenant(databaseName)))
            {
                SqlConnection.ClearPool(pooled);
            }

            _logger.LogInformation("Tenant database {DbName} dropped successfully from SQL Server.", databaseName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to drop tenant database {DbName} via master connection; attempting EF fallback.", databaseName);
            try
            {
                await using var db = Create(databaseName, provisioning: true);
                await db.Database.EnsureDeletedAsync(ct);
            }
            catch (Exception innerEx)
            {
                _logger.LogWarning(innerEx, "Fallback EF Core EnsureDeletedAsync also failed for {DbName}.", databaseName);
            }
        }
    }

    private HrmsDbContext Create(string databaseName, bool provisioning = false)
    {
        var connectionString = string.IsNullOrWhiteSpace(databaseName)
            ? _factory.BuildDefault()
            : (provisioning
                ? _factory.BuildProvisioning(databaseName)
                : _factory.BuildTenant(databaseName));

        var options = new DbContextOptionsBuilder<HrmsDbContext>()
            .UseSqlServer(connectionString, sql =>
            {
                sql.EnableRetryOnFailure(3);
                sql.MigrationsAssembly(typeof(HrmsDbContext).Assembly.FullName);
            })
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
            .Options;

        return new HrmsDbContext(options);
    }

    private static string Initials(string fullName)
    {
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return "CA";
        }

        var initials = string.Concat(parts.Take(2).Select(p => char.ToUpperInvariant(p[0])));
        return initials.Length == 0 ? "CA" : initials;
    }
}
