using System.Security.Claims;
using Hrms.Api.Middleware;
using Hrms.Api.Services;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hrms.Tests;

/// <summary>One test for each finding fixed in docs/security-findings.md.</summary>
public sealed class SecurityAuditTests
{
    private sealed class Caller(string role, Guid? employeeId = null, bool ownOnly = false) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId { get; } = Guid.NewGuid();
        public string? Email => "caller@x.test";
        public string? Role => role;
        public Guid? EmployeeId => employeeId;
        public Guid? CompanyId => null;
        public bool IsLimitedToOwnRecords => ownOnly;
        public bool IsInRole(string r) => string.Equals(role, r, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class World
    {
        public HrmsDbContext Db { get; } = new(new DbContextOptionsBuilder<HrmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public UnitOfWork Uow { get; }
        public Dictionary<string, Role> Roles { get; } = [];
        public Department Dept { get; } = new() { Name = "Ops", Code = "OPS", IsActive = true };

        public World()
        {
            Uow = new UnitOfWork(Db);
            foreach (var (code, name) in new[] { ("SuperAdmin", "Super Admin"), ("CompanyAdmin", "Company Admin"), ("HrManager", "HR Manager"), ("Employee", "Employee") })
            {
                Db.Add(Roles[code] = new Role { Code = code, Name = name, IsSystem = true });
            }
            Db.Add(Dept);
            Db.SaveChanges();
        }

        public Employee Add(string first, string role)
        {
            var e = new Employee
            {
                EmployeeCode = "E-" + first, FirstName = first, LastName = "Test", Email = first.ToLowerInvariant() + "@x.test",
                JobTitle = "Worker", DepartmentId = Dept.Id, JoinDate = new DateOnly(2025, 1, 1), BasicSalary = 1000, Status = EmploymentStatus.Active,
            };
            Db.Add(e);
            Db.Add(new User { Email = e.Email, NormalizedEmail = e.Email.ToUpperInvariant(), FullName = e.FullName, EmployeeId = e.Id, RoleId = Roles[role].Id, PasswordHash = "x", IsActive = true });
            Db.SaveChanges();
            return e;
        }

        public EmployeeService Employees(ICurrentUser caller) => new(Uow, caller, new IdentityPasswordHasher());

        public static UpdateEmployeeRequest Edit(Employee e) => System.Text.Json.JsonSerializer.Deserialize<UpdateEmployeeRequest>(
            System.Text.Json.JsonSerializer.Serialize(new
            {
                e.FirstName, e.LastName, e.Email, e.DepartmentId, JobTitle = "Boss", Grade = "", EmploymentType = 0, Status = 0,
                JoinDate = "2025-01-01", BasicSalary = 99999, Currency = "INR", ShiftId = Guid.NewGuid(),
            }))!;
    }

    [Theory]
    [InlineData("HR Manager", "SuperAdmin")]
    [InlineData("HR Manager", "Company Admin")]
    [InlineData("HR Manager", "manager")]
    [InlineData("Company Admin", "Super-Admin")]
    [InlineData("Team Lead", "HrManager")]
    public void NobodyCanAssignARoleAboveTheirOwn(string caller, string target) =>
        Assert.Throws<ForbiddenException>(() => RoleGuard.EnsureCanAssign(new Caller(caller), target));

    [Theory]
    [InlineData("HR Manager", "HrManager")]
    [InlineData("HR Manager", "Employee")]
    [InlineData("Company Admin", "CompanyAdmin")]
    [InlineData("Super Admin", "SuperAdmin")]
    public void NormalRoleAssignmentStillWorks(string caller, string target) =>
        RoleGuard.EnsureCanAssign(new Caller(caller), target);

    [Fact]
    public async Task HrCannotCreateAnAdministrator()
    {
        var w = new World();
        var request = new CreateEmployeeRequest(
            null, "Eve", null, "Stone", "eve@x.test", null, w.Dept.Id, null, null, null, null, "Clerk", null,
            EmploymentType.FullTime, new DateOnly(2025, 1, 1), 1, 0, 0, 0, 0, "INR", RoleCode: "SuperAdmin");
        await Assert.ThrowsAsync<ForbiddenException>(() => w.Employees(new Caller("HR Manager")).CreateAsync(request));
        Assert.Empty(w.Db.Employees);
    }

    [Fact]
    public async Task HrCannotTakeOverOrDeleteAnAdministrator()
    {
        var w = new World();
        var admin = w.Add("Boss", "CompanyAdmin");
        var hr = w.Employees(new Caller("HR Manager"));

        await Assert.ThrowsAsync<ForbiddenException>(() => hr.ResendWelcomeEmailAsync(admin.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => hr.DeleteAsync(admin.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => hr.SetMobilePunchAccessAsync(admin.Id, true, null));

        var attendance = new AttendanceService(w.Uow, new Caller("HR Manager"));
        await Assert.ThrowsAsync<ForbiddenException>(() => attendance.EnrollFaceAsync(admin.Id, new EnrollFaceRequest("[]", null)));
        await Assert.ThrowsAsync<ForbiddenException>(() => attendance.RemoveFaceAsync(admin.Id));
        Assert.Single(w.Db.Employees);
    }

    [Theory]
    [InlineData("Employee")]
    [InlineData("Team Lead")]
    public async Task EditingYourOwnRecord_CannotChangePayShiftOrTitle(string role)
    {
        var w = new World();
        var me = w.Add("Asha", "Employee");
        var saved = await w.Employees(new Caller(role, me.Id)).UpdateAsync(me.Id, World.Edit(me));

        Assert.Equal(1000, saved.BasicSalary);
        Assert.Equal("Worker", saved.JobTitle);
        Assert.Null((await w.Db.Employees.SingleAsync()).ShiftId);
    }

    [Fact]
    public async Task OwnPasswordCannotBeChangedWithoutTheCurrentOne()
    {
        var w = new World();
        var me = w.Add("Asha", "Employee");
        await Assert.ThrowsAsync<ValidationException>(() =>
            w.Employees(new Caller("Employee", me.Id)).UpdateAsync(me.Id, World.Edit(me) with { Password = "NewPass@12345" }));
    }

    [Fact]
    public async Task CustomRoleWithoutPermission_SeesOnlyItsOwnRecord()
    {
        var w = new World();
        var me = w.Add("Asha", "Employee");
        var other = w.Add("Riya", "Employee");
        var limited = w.Employees(new Caller("Team Lead", me.Id, ownOnly: true));

        Assert.Equal(me.Id, await limited.ResolveEmployeeIdAsync(me.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => limited.ResolveEmployeeIdAsync(other.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => limited.SetMobilePunchAccessAsync(me.Id, true, null));
    }

    [Theory]
    [InlineData("SuperAdmin2", "Super Admin")]
    [InlineData("super-admin", "Boss")]
    [InlineData("X", "HR Manager")]
    public async Task CompanyCannotCreateARoleWithABuiltInName(string code, string name)
    {
        var w = new World();
        w.Db.Roles.RemoveRange(w.Db.Roles);
        await w.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ValidationException>(() =>
            new RoleService(w.Uow, new Caller("Company Admin")).CreateRoleAsync(new CreateRoleRequest(code, name, null)));
    }

    [Fact]
    public async Task HrCannotRaiseItsOwnPermissions_OrGiveMoreThanItHas()
    {
        var w = new World();
        var nav = new NavigationItem { Title = "Payroll", Code = "PAYR", Route = "/payroll" };
        var custom = new Role { Code = "LEAD", Name = "Team Lead" };
        w.Db.AddRange(nav, custom, new RoleNavigation { RoleId = w.Roles["HrManager"].Id, NavigationItemId = nav.Id, IsView = true });
        await w.Db.SaveChangesAsync();
        var hr = new NavigationService(w.Uow, new Caller("HR Manager"));
        SaveRolePermissionsRequest Ask(Guid role, bool delete) => new(role, [new(nav.Id, false, true, false, false, delete)]);

        await Assert.ThrowsAsync<ForbiddenException>(() => hr.SaveRolePermissionsAsync(Ask(w.Roles["HrManager"].Id, false)));
        await Assert.ThrowsAsync<ForbiddenException>(() => hr.SaveRolePermissionsAsync(Ask(custom.Id, true)));
        await hr.SaveRolePermissionsAsync(Ask(custom.Id, false));
        await new NavigationService(w.Uow, new Caller("Company Admin")).SaveRolePermissionsAsync(Ask(custom.Id, true));
    }

    [Theory]
    [InlineData(false, 401)]
    [InlineData(true, 200)]
    public async Task SuperAdminTokenWorksOnlyFromThePlatformCompany(bool isPlatformCompany, int expected)
    {
        var home = new ResolvedTenant(Guid.NewGuid(), "ACME", "Acme", "HRMSAcme", CompanyStatus.Active, isPlatformCompany);
        var http = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Role, "Super Admin"), new Claim("companyId", home.CompanyId.ToString())], "test"));
        var tenants = new FakeTenants(home);

        await new TenantResolutionMiddleware(_ => Task.CompletedTask).InvokeAsync(http, tenants, new Hrms.Infrastructure.Persistence.Tenancy.TenantContext());
        Assert.Equal(expected, http.Response.StatusCode);
    }

    private sealed class FakeTenants(ResolvedTenant tenant) : ITenantResolutionService
    {
        public Task<ResolvedTenant?> ResolveByIdAsync(Guid companyId, CancellationToken ct = default) => Task.FromResult<ResolvedTenant?>(tenant);
        public Task<ResolvedTenant?> ResolveByCodeAsync(string code, CancellationToken ct = default) => Task.FromResult<ResolvedTenant?>(tenant);
        public Task<ResolvedTenant?> ResolveByEmailAsync(string email, CancellationToken ct = default) => Task.FromResult<ResolvedTenant?>(tenant);
        public Task<ResolvedTenant?> ResolveDefaultAsync(CancellationToken ct = default) => Task.FromResult<ResolvedTenant?>(tenant);
        public void InvalidateCache(Guid companyId, string? code) { }
    }

    [Theory]
    [InlineData("%PDF-1.7", ".pdf", true)]
    [InlineData("<html><s", ".pdf", false)]
    [InlineData("MZ......", ".png", false)]
    [InlineData("<script>", ".jpg", false)]
    [InlineData("", ".pdf", false)]
    public void UploadsAreCheckedByContent(string content, string ext, bool ok) =>
        Assert.Equal(ok, FileSignature.Matches(System.Text.Encoding.ASCII.GetBytes(content), ext));
}
