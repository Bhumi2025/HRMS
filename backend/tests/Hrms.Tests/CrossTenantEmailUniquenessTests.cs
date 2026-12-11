using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Persistence.Master;
using Hrms.Infrastructure.Persistence.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Hrms.Tests;

public sealed class CrossTenantEmailUniquenessTests
{
    private sealed class StubCurrentUser : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId => Guid.NewGuid();
        public string? Email => "admin@hrnexus.com";
        public string? Role => "SuperAdmin";
        public Guid? EmployeeId => null;
        public Guid? CompanyId => null;
        public bool IsInRole(string role) => string.Equals(Role, role, StringComparison.OrdinalIgnoreCase);
    }

    private static (HrmsMasterDbContext Db, MasterUnitOfWork Uow) NewMaster()
    {
        var db = new HrmsMasterDbContext(new DbContextOptionsBuilder<HrmsMasterDbContext>()
            .UseInMemoryDatabase("master-" + Guid.NewGuid())
            .Options);
        return (db, new MasterUnitOfWork(db));
    }

    private static (HrmsDbContext Db, UnitOfWork Uow, Guid DepartmentId) NewTenantDb(string? seedAdminEmail = null)
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("tenant-" + Guid.NewGuid())
            .Options);

        var dept = new Department { Name = "Engineering", Code = "ENG" };
        db.Departments.Add(dept);
        var empRole = new Role { Name = "Employee", Code = "Employee", IsSystem = true };
        var adminRole = new Role { Name = "Company Admin", Code = "CompanyAdmin", IsSystem = true };
        db.Roles.AddRange(empRole, adminRole);

        if (!string.IsNullOrWhiteSpace(seedAdminEmail))
        {
            var lower = seedAdminEmail.Trim().ToLowerInvariant();
            db.Users.Add(new User
            {
                Email = lower,
                NormalizedEmail = lower.ToUpperInvariant(),
                PasswordHash = "H:Admin@123",
                FullName = "Tenant Admin",
                Initials = "TA",
                RoleId = adminRole.Id,
                EmployeeId = null,
                IsActive = true,
            });
        }

        db.SaveChanges();
        return (db, new UnitOfWork(db), dept.Id);
    }

    private static CompanyManagementService NewCompanyService(
        MasterUnitOfWork master,
        FakeTenantDatabaseService tenantDb,
        GlobalEmailUniquenessService uniqueness) =>
        new(
            master,
            tenantDb,
            new FakePasswordHasher(),
            new FakeEmailSender(),
            Options.Create(new AppOptions { FrontendBaseUrl = "http://localhost:4200", InvitationExpiryHours = 72 }),
            NullLogger<CompanyManagementService>.Instance,
            null,
            uniqueness);

    private static CreateEmployeeRequest MakeEmployeeRequest(Guid departmentId, string email, string roleCode = "Employee") =>
        new(
            Salutation: null,
            FirstName: "Siddharth",
            MiddleName: null,
            LastName: "Patel",
            Email: email,
            Phone: "+91 9876543210",
            DepartmentId: departmentId,
            DesignationId: null,
            BranchId: null,
            ShiftId: null,
            ReportingManagerId: null,
            JobTitle: "Engineer",
            Grade: "L1",
            EmploymentType: EmploymentType.FullTime,
            JoinDate: new DateOnly(2026, 12, 1),
            BasicSalary: 50000m,
            HousingAllowance: 0m,
            TransportAllowance: 0m,
            MobileAllowance: 0m,
            OtherAllowances: 0m,
            Currency: "INR",
            Password: null,
            RoleCode: roleCode,
            SendWelcomeEmail: false);

    private static UpdateEmployeeRequest MakeUpdateEmployeeRequest(Guid departmentId, string email, string phone = "+91 9876543210") =>
        new(
            Salutation: null,
            FirstName: "Siddharth",
            MiddleName: null,
            LastName: "Patel",
            Email: email,
            Phone: phone,
            DepartmentId: departmentId,
            DesignationId: null,
            BranchId: null,
            ReportingManagerId: null,
            JobTitle: "Engineer",
            Grade: "L1",
            EmploymentType: EmploymentType.FullTime,
            Status: EmploymentStatus.Active,
            JoinDate: new DateOnly(2026, 12, 1),
            NoticePeriodDays: 30,
            BasicSalary: 50000m,
            HousingAllowance: 0m,
            TransportAllowance: 0m,
            MobileAllowance: 0m,
            OtherAllowances: 0m,
            Currency: "INR",
            BankName: "HDFC",
            AccountName: "Siddharth Patel",
            AccountNumber: "123456",
            IfscCode: null,
            PaymentMode: PaymentMode.BankTransfer,
            PassportNumber: null,
            PassportExpiry: null,
            VisaNumber: null,
            VisaExpiry: null,
            EmiratesId: null,
            RoleCode: "Employee");

    [Fact]
    public async Task CreateCompany_RejectsEmailAlreadyUsedAsEmployeeInAnotherTenant()
    {
        var (_, master) = NewMaster();
        var tenantDb = new FakeTenantDatabaseService();

        var defaultCompany = new Company
        {
            Name = "HRNexus Corp",
            Code = "HRNEXUS",
            DatabaseName = "HRMS_Dummy",
            IsDefault = true,
            AdminFullName = "Alex Johnson",
            AdminEmail = "admin@hrnexus.com",
            Status = CompanyStatus.Active,
        };
        await master.Companies.AddAsync(defaultCompany);
        await master.SaveChangesAsync();

        tenantDb.SeedUser("HRMS_Dummy", "siddharthkachhia45@gmail.com", "H:Pass@123", "Employee", "Employee");

        var uniqueness = new GlobalEmailUniquenessService(master, tenantDb);
        var companyService = NewCompanyService(master, tenantDb, uniqueness);

        await Assert.ThrowsAsync<ConflictException>(() =>
            companyService.CreateAsync(new CreateCompanyRequest(
                "Jeel Corp",
                "JEEL",
                "Siddharth",
                "SiddharthKachhia45@gmail.com",
                null,
                null,
                "Asia/Kolkata")));
    }

    [Fact]
    public async Task CreateCompany_RejectsEmailAlreadyUsedAsCompanyAdminInAnotherCompany()
    {
        var (_, master) = NewMaster();
        var tenantDb = new FakeTenantDatabaseService();
        var uniqueness = new GlobalEmailUniquenessService(master, tenantDb);
        var companyService = NewCompanyService(master, tenantDb, uniqueness);

        await companyService.CreateAsync(new CreateCompanyRequest(
            "Jeel Corp",
            "JEEL",
            "Siddharth",
            "siddharthkachhia45@gmail.com",
            null,
            "siddharthkachhia45@gmail.com", // ContactEmail matching own AdminEmail on same new company is allowed
            "Asia/Kolkata"));

        // Reusing AdminEmail in a second company is rejected
        await Assert.ThrowsAsync<ConflictException>(() =>
            companyService.CreateAsync(new CreateCompanyRequest(
                "Sidd Beta",
                "SIDD",
                "Siddharth",
                "siddharthkachhia45@gmail.com",
                null,
                null,
                "Asia/Kolkata")));

        // Reusing an existing email as ContactEmail in another company is also rejected
        await Assert.ThrowsAsync<ConflictException>(() =>
            companyService.CreateAsync(new CreateCompanyRequest(
                "Gamma Corp",
                "GAMMA",
                "Gamma Admin",
                "admin@gamma.test",
                "Contact",
                "siddharthkachhia45@gmail.com",
                "Asia/Kolkata")));
    }

    [Fact]
    public async Task CreateEmployee_RejectsEmailUsedInAnotherTenantOrAsCompanyAdmin()
    {
        var (_, master) = NewMaster();
        var tenantDb = new FakeTenantDatabaseService();

        var companyA = new Company
        {
            Name = "HRNexus Corp",
            Code = "HRNEXUS",
            DatabaseName = "HRMS_Dummy",
            IsDefault = true,
            AdminFullName = "Alex Johnson",
            AdminEmail = "admin@hrnexus.com",
            Status = CompanyStatus.Active,
        };
        var companyB = new Company
        {
            Name = "Jeel Corp",
            Code = "JEEL",
            DatabaseName = "hrms_t_jeel",
            IsDefault = false,
            AdminFullName = "Siddharth",
            AdminEmail = "siddharthkachhia45@gmail.com",
            Status = CompanyStatus.Active,
        };
        await master.Companies.AddAsync(companyA);
        await master.Companies.AddAsync(companyB);
        await master.SaveChangesAsync();

        tenantDb.SeedUser("hrms_t_jeel", "siddharthkachhia45@gmail.com", "H:Pass@123", "Company Admin", "CompanyAdmin");
        tenantDb.SeedUser("hrms_t_jeel", "emp.jeel@jeel.test", "H:Pass@123", "Employee", "Employee");

        var (_, uowA, deptIdA) = NewTenantDb("companyadmin@hrnexus.com");
        var tenantContext = new StubTenantContext();
        tenantContext.Set(new ResolvedTenant(companyA.Id, companyA.Code, companyA.Name, companyA.DatabaseName, CompanyStatus.Active, true));

        var uniqueness = new GlobalEmailUniquenessService(master, tenantDb);
        var employeeService = new EmployeeService(
            uowA,
            new StubCurrentUser(),
            new FakePasswordHasher(),
            new FakeEmailSender(),
            tenantContext,
            null,
            null,
            null,
            uniqueness);

        // Cannot create employee using another tenant's Company Admin email
        await Assert.ThrowsAsync<ConflictException>(() =>
            employeeService.CreateAsync(MakeEmployeeRequest(deptIdA, "siddharthkachhia45@gmail.com")));

        // Cannot create employee using another tenant's Employee email
        await Assert.ThrowsAsync<ConflictException>(() =>
            employeeService.CreateAsync(MakeEmployeeRequest(deptIdA, "emp.jeel@jeel.test")));

        // Cannot create employee using current tenant's unlinked CompanyAdmin user email (EmployeeId == null)
        await Assert.ThrowsAsync<ConflictException>(() =>
            employeeService.CreateAsync(MakeEmployeeRequest(deptIdA, "companyadmin@hrnexus.com")));

        // CheckEmailAvailabilityAsync reports unavailable across tenants
        var availOtherAdmin = await employeeService.CheckEmailAvailabilityAsync("siddharthkachhia45@gmail.com");
        Assert.False(availOtherAdmin.Available);
        Assert.Contains("unique across all tenants", availOtherAdmin.Message);

        var availFresh = await employeeService.CheckEmailAvailabilityAsync("brandnew@hrnexus.com");
        Assert.True(availFresh.Available);
    }

    [Fact]
    public async Task UpdateEmployee_RejectsEmailTakenInOtherTenantOrLocalAdmin_AllowsUnchangedLegacyEmail()
    {
        var (_, master) = NewMaster();
        var tenantDb = new FakeTenantDatabaseService();

        var companyA = new Company
        {
            Name = "HRNexus Corp",
            Code = "HRNEXUS",
            DatabaseName = "HRMS_Dummy",
            IsDefault = true,
            AdminFullName = "Alex Johnson",
            AdminEmail = "admin@hrnexus.com",
            Status = CompanyStatus.Active,
        };
        var companyB = new Company
        {
            Name = "Jeel Corp",
            Code = "JEEL",
            DatabaseName = "hrms_t_jeel",
            IsDefault = false,
            AdminFullName = "Siddharth",
            AdminEmail = "siddharthkachhia45@gmail.com",
            Status = CompanyStatus.Active,
        };
        await master.Companies.AddAsync(companyA);
        await master.Companies.AddAsync(companyB);
        await master.SaveChangesAsync();

        tenantDb.SeedUser("hrms_t_jeel", "siddharthkachhia45@gmail.com", "H:Pass@123", "Company Admin", "CompanyAdmin");
        tenantDb.SeedUser("hrms_t_jeel", "jeel.emp@jeel.test", "H:Pass@123", "Employee", "Employee");

        var (dbA, uowA, deptIdA) = NewTenantDb("companyadmin@hrnexus.com");
        var empRole = await dbA.Roles.FirstAsync(r => r.Code == "Employee");

        // Pre-existing legacy employee sharing email with companyB
        var legacyEmp = new Employee
        {
            EmployeeCode = "EMP-1015",
            FirstName = "Siddharth",
            LastName = "Patel",
            Email = "siddharthkachhia45@gmail.com",
            DepartmentId = deptIdA,
            JobTitle = "SDE",
            JoinDate = new DateOnly(2026, 11, 25),
            Currency = "INR",
        };
        dbA.Employees.Add(legacyEmp);
        dbA.Users.Add(new User
        {
            Email = "siddharthkachhia45@gmail.com",
            NormalizedEmail = "SIDDHARTHKACHHIA45@GMAIL.COM",
            PasswordHash = "H:Pass@123",
            FullName = "Siddharth Patel",
            Initials = "SP",
            RoleId = empRole.Id,
            EmployeeId = legacyEmp.Id,
            IsActive = true,
        });
        await dbA.SaveChangesAsync();

        var tenantContext = new StubTenantContext();
        tenantContext.Set(new ResolvedTenant(companyA.Id, companyA.Code, companyA.Name, companyA.DatabaseName, CompanyStatus.Active, true));

        var uniqueness = new GlobalEmailUniquenessService(master, tenantDb);
        var employeeService = new EmployeeService(
            uowA,
            new StubCurrentUser(),
            new FakePasswordHasher(),
            new FakeEmailSender(),
            tenantContext,
            null,
            null,
            null,
            uniqueness);

        // Editing an existing employee without changing email succeeds
        var updated = await employeeService.UpdateAsync(
            legacyEmp.Id,
            MakeUpdateEmployeeRequest(deptIdA, "siddharthkachhia45@gmail.com", "+91 9999988888"));
        Assert.Equal("+91 9999988888", updated.Phone);

        // IsEmailAvailableAsync with excludeEmployeeId allows keeping own unchanged email
        Assert.True(await employeeService.IsEmailAvailableAsync("siddharthkachhia45@gmail.com", legacyEmp.Id));

        // Changing email to one belonging to another tenant is rejected
        await Assert.ThrowsAsync<ConflictException>(() =>
            employeeService.UpdateAsync(legacyEmp.Id, MakeUpdateEmployeeRequest(deptIdA, "jeel.emp@jeel.test")));

        // Changing email to local unlinked CompanyAdmin user (EmployeeId == null) is rejected
        await Assert.ThrowsAsync<ConflictException>(() =>
            employeeService.UpdateAsync(legacyEmp.Id, MakeUpdateEmployeeRequest(deptIdA, "companyadmin@hrnexus.com")));
    }

    [Fact]
    public async Task CompanySettingsUpdate_RejectsHrEmailUsedInAnotherTenant_AllowsOwnTenantEmail()
    {
        var (_, master) = NewMaster();
        var tenantDb = new FakeTenantDatabaseService();

        var companyA = new Company
        {
            Name = "HRNexus Corp",
            Code = "HRNEXUS",
            DatabaseName = "HRMS_Dummy",
            IsDefault = true,
            AdminFullName = "Alex Johnson",
            AdminEmail = "admin@hrnexus.com",
            ContactEmail = "hr@hrnexus.com",
            Status = CompanyStatus.Active,
        };
        var companyB = new Company
        {
            Name = "Jeel Corp",
            Code = "JEEL",
            DatabaseName = "hrms_t_jeel",
            IsDefault = false,
            AdminFullName = "Siddharth",
            AdminEmail = "siddharthkachhia45@gmail.com",
            Status = CompanyStatus.Active,
        };
        await master.Companies.AddAsync(companyA);
        await master.Companies.AddAsync(companyB);
        await master.SaveChangesAsync();

        tenantDb.SeedUser("HRMS_Dummy", "own.hr@hrnexus.com", "H:Pass@123", "HR Manager", "HrManager");
        tenantDb.SeedUser("hrms_t_jeel", "jeel.emp@jeel.test", "H:Pass@123", "Employee", "Employee");

        var (_, uowA, _) = NewTenantDb();
        var tenantContext = new StubTenantContext();
        tenantContext.Set(new ResolvedTenant(companyA.Id, companyA.Code, companyA.Name, companyA.DatabaseName, CompanyStatus.Active, true));

        var uniqueness = new GlobalEmailUniquenessService(master, tenantDb);
        var settingsService = new CompanyService(
            uowA,
            master,
            tenantContext,
            new TenantResolutionService(master, tenantDb),
            new ConfigurationBuilder().Build(),
            uniqueness);

        // Setting ContactEmail/HrEmail to another tenant's email fails
        await Assert.ThrowsAsync<ConflictException>(() =>
            settingsService.UpdateAsync(new SaveCompanySettingsRequest("HRNexus Corp", "jeel.emp@jeel.test", "Asia/Kolkata")));

        // Setting ContactEmail/HrEmail to own tenant's HR email succeeds
        var saved = await settingsService.UpdateAsync(new SaveCompanySettingsRequest("HRNexus Corp", "own.hr@hrnexus.com", "Asia/Kolkata"));
        Assert.Equal("own.hr@hrnexus.com", saved.HrEmail);
    }

    [Fact]
    public async Task CompanyAdminEmailChange_SendsPasswordResetLinkAndAllowsActivationWithNewEmail()
    {
        var (_, master) = NewMaster();
        var tenantDb = new FakeTenantDatabaseService();
        var hasher = new FakePasswordHasher();
        var emailSender = new FakeEmailSender();

        var service = new CompanyManagementService(
            master,
            tenantDb,
            hasher,
            emailSender,
            Options.Create(new AppOptions { FrontendBaseUrl = "http://localhost:4200", InvitationExpiryHours = 72 }),
            NullLogger<CompanyManagementService>.Instance,
            new TenantResolutionService(master, tenantDb),
            new GlobalEmailUniquenessService(master, tenantDb));

        var companyA = await service.CreateAsync(
            new CreateCompanyRequest("Acme Widgets", "ACME", "Alice Old", "admin-a@acme.test", null, null, "UTC"));
        await service.CreateAsync(
            new CreateCompanyRequest("Beta Corp", "BETA", "Bob Admin", "admin-b@beta.test", null, null, "UTC"));

        var activation = new AccountActivationService(master, tenantDb, hasher, new FakeJwtTokenService());
        var initialToken = ExtractQueryParam(companyA.ActivationUrl!, "token");
        await activation.ActivateAsync(new ActivateAccountRequest(initialToken, "OldPassword@123"));

        emailSender.Sent.Clear();

        // Cross-tenant conflict is rejected when changing admin email to another tenant's email
        await Assert.ThrowsAsync<ConflictException>(() => service.UpdateAsync(
            companyA.CompanyId,
            new UpdateCompanyRequest("Acme Widgets", "Alice Old", null, "hr@acme.test", "UTC", AdminEmail: "admin-b@beta.test")));
        Assert.Empty(emailSender.Sent);

        // Changing non-admin fields (like ContactEmail) does not issue a password reset link
        var metaOnly = await service.UpdateAsync(
            companyA.CompanyId,
            new UpdateCompanyRequest("Acme Widgets", "Alice Old", null, "contact-only@acme.test", "Asia/Kolkata"));
        Assert.Null(metaOnly.ActivationUrl);
        Assert.Equal("contact-only@acme.test", metaOnly.ContactEmail);
        Assert.Empty(emailSender.Sent);

        // Changing AdminEmail sends a password reset/activation link to the new email and resets old password
        var updated = await service.UpdateAsync(
            companyA.CompanyId,
            new UpdateCompanyRequest("Acme Widgets", "Alice New", null, "contact-only@acme.test", "Asia/Kolkata", AdminEmail: "newadmin-a@acme.test"));

        Assert.Equal("newadmin-a@acme.test", updated.AdminEmail);
        Assert.Equal("newadmin-a@acme.test", updated.InvitationEmail);
        Assert.Equal(InvitationStatus.Sent.ToString(), updated.InvitationStatus);
        Assert.False(string.IsNullOrWhiteSpace(updated.ActivationUrl));

        var sentEmail = Assert.Single(emailSender.Sent);
        Assert.Equal("newadmin-a@acme.test", sentEmail.To);
        Assert.Contains("Reset your", sentEmail.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/activate?token=", sentEmail.HtmlBody, StringComparison.Ordinal);

        Assert.Null(await tenantDb.FindUserByEmailAsync(companyA.DatabaseName!, "admin-a@acme.test"));
        var movedUser = await tenantDb.FindUserByEmailAsync(companyA.DatabaseName!, "newadmin-a@acme.test");
        Assert.NotNull(movedUser);
        Assert.Equal("Alice New", movedUser!.FullName);
        Assert.False(hasher.Verify("OldPassword@123", movedUser.PasswordHash));

        // Company admin can set a new password and sign in using the link emailed to the new address
        var resetToken = ExtractQueryParam(updated.ActivationUrl!, "token");
        var validate = await activation.ValidateAsync(resetToken);
        Assert.True(validate.Valid);
        Assert.Equal("newadmin-a@acme.test", validate.AdminEmail);

        var login = await activation.ActivateAsync(new ActivateAccountRequest(resetToken, "NewPass@123"));
        Assert.Equal("newadmin-a@acme.test", login.User.Email);

        var activatedUser = await tenantDb.FindUserByEmailAsync(companyA.DatabaseName!, "newadmin-a@acme.test");
        Assert.True(hasher.Verify("NewPass@123", activatedUser!.PasswordHash));
    }

    [Fact]
    public async Task DefaultTenant_CompanyAdminBehavesLikeOtherTenants_WhileSuperAdminStaysSeparate()
    {
        var (_, master) = NewMaster();
        var tenantDb = new FakeTenantDatabaseService();
        var hasher = new FakePasswordHasher();
        var emailSender = new FakeEmailSender();
        var jwt = new FakeJwtTokenService();

        var defaultCompany = new Company
        {
            Name = "HRNexus Corp",
            Code = "HRNEXUS",
            DatabaseName = "HRMS_Dummy",
            IsDefault = true,
            AdminFullName = "David Vance",
            AdminEmail = "companyadmin@hrnexus.com",
            Status = CompanyStatus.Active,
        };
        await master.Companies.AddAsync(defaultCompany);
        await master.SaveChangesAsync();

        tenantDb.SeedUser("HRMS_Dummy", "admin@hrnexus.com", hasher.Hash("Admin@12345"), "Super Admin", "SuperAdmin");
        tenantDb.SeedUser("HRMS_Dummy", "companyadmin@hrnexus.com", hasher.Hash("OldCompany@123"), "Company Admin", "CompanyAdmin");

        var resolver = new TenantResolutionService(master, tenantDb);
        var auth = new AuthService(null!, tenantDb, resolver, new StubTenantContext(), hasher, jwt, master);
        var companies = new CompanyManagementService(
            master,
            tenantDb,
            hasher,
            emailSender,
            Options.Create(new AppOptions { FrontendBaseUrl = "http://localhost:4200", InvitationExpiryHours = 72 }),
            NullLogger<CompanyManagementService>.Instance,
            resolver,
            new GlobalEmailUniquenessService(master, tenantDb));

        // 1. SuperAdmin authenticates strictly with admin@hrnexus.com / Admin@12345
        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            auth.LoginAsync(new LoginRequest("admin@hrnexus.com", "Admin@123")));
        var superLogin = await auth.LoginAsync(new LoginRequest("admin@hrnexus.com", "Admin@12345"));
        Assert.Equal("SuperAdmin", superLogin.User.RoleCode);

        // 2. CompanyAdmin does not bypass password with hardcoded defaults and logs in with real password
        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            auth.LoginAsync(new LoginRequest("companyadmin@hrnexus.com", "Admin@12345")));
        var oldCaLogin = await auth.LoginAsync(new LoginRequest("companyadmin@hrnexus.com", "OldCompany@123"));
        Assert.Equal("CompanyAdmin", oldCaLogin.User.RoleCode);
        Assert.Equal("HRNEXUS", oldCaLogin.User.CompanyCode);

        // 3. Cannot assign reserved SuperAdmin email to the default company
        await Assert.ThrowsAsync<ConflictException>(() => companies.UpdateAsync(
            defaultCompany.Id,
            new UpdateCompanyRequest("HRNexus Corp", "David Vance", null, null, "UTC", AdminEmail: "admin@hrnexus.com")));

        // 4. Changing default company's Administrator Login Email updates CompanyAdmin only & sends reset link
        var updated = await companies.UpdateAsync(
            defaultCompany.Id,
            new UpdateCompanyRequest("HRNexus Corp", "Siddharth Lead", null, "hr-contact@hrnexus.test", "Asia/Kolkata", AdminEmail: "lead@hrnexus.test"));

        Assert.Equal("lead@hrnexus.test", updated.AdminEmail);
        Assert.NotNull(updated.ActivationUrl);
        Assert.Single(emailSender.Sent);
        Assert.Equal("lead@hrnexus.test", emailSender.Sent[0].To);

        // Old password is invalidated and SuperAdmin remains untouched
        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            auth.LoginAsync(new LoginRequest("lead@hrnexus.test", "OldCompany@123", "HRNEXUS")));
        var stillSuper = await auth.LoginAsync(new LoginRequest("admin@hrnexus.com", "Admin@12345"));
        Assert.Equal("SuperAdmin", stillSuper.User.RoleCode);

        // 5. Reset link activates new CompanyAdmin password and allows login by email (+ with/without HRNEXUS code)
        var activation = new AccountActivationService(master, tenantDb, hasher, jwt, resolver);
        var token = ExtractQueryParam(updated.ActivationUrl!, "token");
        await activation.ActivateAsync(new ActivateAccountRequest(token, "NewCompany@999"));

        var loginWithCode = await auth.LoginAsync(new LoginRequest("lead@hrnexus.test", "NewCompany@999", "HRNEXUS"));
        Assert.Equal("CompanyAdmin", loginWithCode.User.RoleCode);
        Assert.Equal("HRNEXUS", loginWithCode.User.CompanyCode);

        var loginWithoutCode = await auth.LoginAsync(new LoginRequest("lead@hrnexus.test", "NewCompany@999"));
        Assert.Equal("CompanyAdmin", loginWithoutCode.User.RoleCode);
        Assert.Equal("HRNEXUS", loginWithoutCode.User.CompanyCode);
    }

    private static string ExtractQueryParam(string url, string key)
    {
        var query = new Uri(url).Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in query)
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && string.Equals(kv[0], key, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(kv[1]);
            }
        }
        throw new InvalidOperationException($"Query parameter '{key}' not found in '{url}'.");
    }
}
