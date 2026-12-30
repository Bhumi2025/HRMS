using System.Reflection;
using System.Security.Claims;
using Hrms.Api.Controllers;
using Hrms.Api.Security;
using Hrms.Api.Services;
using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Seed;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hrms.Tests;

/// <summary>
/// The Team Manager role. Mira manages Tom, Tom manages Una, and Zed is in another team. Every call goes through the
/// real permission check first, so the team comes from the same place as in the running app.
/// </summary>
public sealed class TeamManagerTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private readonly HrmsDbContext _db = new(new DbContextOptionsBuilder<HrmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly UnitOfWork _uow;
    private readonly Role _role;
    private readonly User _user;
    private readonly Employee _mira, _tom, _una, _zed;
    private readonly LeaveType _casual = new() { Name = "Casual Leave", MaxDaysPerYear = 12, IsPaid = true };
    private readonly Department _dept = new() { Name = "Ops", Code = "OPS" };

    public TeamManagerTests()
    {
        _uow = new UnitOfWork(_db);
        _db.Add(new CompanySettings { CompanyName = "Test", TimeZone = "UTC" });
        _db.AddRange(_casual, _dept);
        foreach (var (code, route) in new[]
                 {
                     ("DASH", "/dashboard"), ("PROF", "/employee-profile"), ("EMPL", "/employees"), ("ATTD", "/attendance"), ("LEAV", "/leave"),
                     ("PAYS", "/payslips"), ("APPR", "/approvals"), ("PAYR", "/payroll"), ("COMP", "/company"), ("SETT", "/settings"), ("SHIF", "/shift"),
                 })
            _db.Add(new NavigationItem { Code = code, Title = code, Route = route, IsActive = true });
        _db.SaveChanges();
        TeamManagerRole.EnsureAsync(_db).GetAwaiter().GetResult();
        _role = _db.Roles.Single();

        _mira = Add("Mira", null);
        _tom = Add("Tom", _mira.Id);
        _una = Add("Una", _tom.Id);
        _zed = Add("Zed", null);
        _db.Add(_user = new User { Email = _mira.Email, NormalizedEmail = _mira.Email.ToUpperInvariant(), FullName = "Mira", RoleId = _role.Id, EmployeeId = _mira.Id, PasswordHash = "x", IsActive = true });
        _db.SaveChanges();
    }

    private Employee Add(string name, Guid? managerId)
    {
        var e = new Employee
        {
            EmployeeCode = "E-" + name, FirstName = name, LastName = "Rao", Email = name.ToLowerInvariant() + "@x.test", JobTitle = "Worker", Department = _dept,
            ReportingManagerId = managerId, JoinDate = new DateOnly(Today.Year - 3, 1, 1), Status = EmploymentStatus.Active,
            BasicSalary = 5000, BankName = "Bank", AccountNumber = "123", PassportNumber = "P1", Address = "Home", DateOfBirth = new DateOnly(1990, 1, 1),
        };
        _db.Add(e);
        _db.SaveChanges();
        return e;
    }

    private Guid AddLeave(Employee e, int day = 10)
    {
        var leave = new LeaveRequest { EmployeeId = e.Id, LeaveTypeId = _casual.Id, FromDate = Today.AddDays(day), ToDate = Today.AddDays(day), Days = 1, Reason = "Trip", Status = LeaveStatus.Pending, SubmittedAtUtc = DateTime.UtcNow };
        _db.Add(leave);
        _db.SaveChanges();
        return leave.Id;
    }

    private Guid AddCorrection(Employee e)
    {
        var r = new RegularizationRequest { EmployeeId = e.Id, Date = Today.AddDays(-1), InTime = new TimeOnly(9, 0), OutTime = new TimeOnly(18, 0), Reason = "Forgot", Status = ApprovalStatus.Pending, SubmittedAtUtc = DateTime.UtcNow };
        _db.Add(r);
        _db.SaveChanges();
        return r.Id;
    }

    /// <summary>Null when the permission check refused; otherwise the caller as the services see them.</summary>
    private async Task<ICurrentUser?> Ask(string method, string path)
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddScoped<IUnitOfWork>(_ => _uow).BuildServiceProvider() };
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Role, TeamAccess.RoleName), new Claim(ClaimTypes.NameIdentifier, _user.Id.ToString()),
            new Claim(ClaimTypes.Email, _user.Email), new Claim("employeeId", _mira.Id.ToString()),
        ], "Bearer"));
        http.Request.Path = path;
        http.Request.Method = method;
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new Dictionary<string, object?>(), new object());
        var passed = false;
        await new PermissionAuthorizationFilter().OnActionExecutionAsync(context, () => { passed = true; return Task.FromResult<ActionExecutedContext>(null!); });
        return passed ? new CurrentUser(new Accessor { HttpContext = http }) : null;
    }

    private async Task<ICurrentUser> Allowed(string method, string path) =>
        await Ask(method, path) ?? throw new InvalidOperationException($"{method} {path} was refused");

    private RoleNavigation Permission(string code) =>
        _db.RoleNavigations.Single(p => p.RoleId == _role.Id && p.NavigationItemId == _db.NavigationItems.Single(n => n.Code == code).Id);

    private EmployeeService Employees(ICurrentUser user) => new(_uow, user, new FakePasswordHasher(), new FakeEmailSender());
    private ApprovalService Approvals(ICurrentUser user) => new(_uow, user, new AttendanceService(_uow, user));

    [Fact]
    public async Task TheRoleIsAddedOnce_AndAnAdministratorsChoicesSurviveARestart()
    {
        Permission("APPR").IsEdit = false;
        await _db.SaveChangesAsync();
        await TeamManagerRole.EnsureAsync(_db);

        Assert.Equal((TeamAccess.RoleCode, TeamAccess.RoleName, true), (_db.Roles.Single().Code, _db.Roles.Single().Name, _db.Roles.Single().IsSystem));
        Assert.False(Permission("APPR").IsEdit);
        Assert.Equal(7, await _db.RoleNavigations.CountAsync());
    }

    [Fact]
    public async Task TheTeamIsEveryoneBelow_AndACircleDoesNotHang()
    {
        Assert.Equal([_tom.Id, _una.Id], await TeamAccess.TeamIdsAsync(_uow, _mira.Id));
        _mira.ReportingManagerId = _una.Id;
        await _db.SaveChangesAsync();
        Assert.Equal([_tom.Id, _una.Id], await TeamAccess.TeamIdsAsync(_uow, _mira.Id));
    }

    [Fact]
    public async Task Employees_ShowsTheTeam_WithoutPayBankOrIdentity_AndNobodyElse()
    {
        var service = Employees(await Allowed("GET", "/api/employees"));
        var list = (await service.SearchAsync(new EmployeeQuery(null, null, null, 1, 50))).Items;
        Assert.Equal(["Mira Rao", "Tom Rao", "Una Rao"], list.Select(e => e.FullName).Order());
        Assert.Equal(0, list.Single(e => e.Id == _tom.Id).Salary);
        Assert.Equal(5000, list.Single(e => e.Id == _mira.Id).Salary);

        var tom = await Employees(await Allowed("GET", $"/api/employees/{_tom.Id}")).GetAsync(_tom.Id);
        Assert.Equal((0m, 0m, null, null, null, null, null),
            (tom.BasicSalary, tom.GrossSalary, tom.BankName, tom.AccountNumber, tom.PassportNumber, tom.Address, tom.DateOfBirth));
        await Assert.ThrowsAsync<ForbiddenException>(async () => await Employees(await Allowed("GET", $"/api/employees/{_zed.Id}")).GetAsync(_zed.Id));
    }

    [Fact]
    public async Task Leave_ListsBalancesAndTotals_CoverTheTeamOnly()
    {
        AddLeave(_tom); AddLeave(_una); AddLeave(_zed);
        var service = new LeaveService(_uow, await Allowed("GET", "/api/leave/requests"));
        Assert.Equal(["Tom Rao", "Una Rao"], (await service.SearchAsync(null, null, 1, 50)).Items.Select(r => r.EmployeeName).Order());
        Assert.Equal(2, (await service.GetSummaryAsync()).TotalRequests);
        Assert.Equal(["E-Mira", "E-Tom", "E-Una"], (await service.GetAllBalancesAsync()).Select(b => b.EmployeeCode));
        Assert.NotEmpty(await service.GetBalancesAsync(_una.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.GetBalancesAsync(_zed.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.ListForEmployeeAsync(_zed.Id));
    }

    [Fact]
    public async Task Leave_CanBeDecidedForTheTeam_ButNotForOthersOrOneself()
    {
        var team = AddLeave(_una);
        var service = new LeaveService(_uow, await Allowed("POST", $"/api/leave/requests/{team}/approve"));
        Assert.Equal("Approved", (await service.DecideAsync(team, true, null)).Status);
        Assert.Contains(_db.Notifications, n => n.Message.EndsWith("was approved by your manager."));

        foreach (var id in new[] { AddLeave(_zed), AddLeave(_mira) })
        {
            await Assert.ThrowsAsync<ForbiddenException>(() => service.DecideAsync(id, true, null));
            await Assert.ThrowsAsync<ForbiddenException>(() => service.DecideAsync(id, false, new LeaveDecisionRequest("No")));
            Assert.Equal(LeaveStatus.Pending, _db.LeaveRequests.Single(l => l.Id == id).Status);
        }
    }

    [Fact]
    public async Task Leave_OfATeamMember_CannotBeAppliedForOrEditedByTheManager()
    {
        var service = new LeaveService(_uow, await Allowed("POST", "/api/leave/requests"));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.CreateAsync(new CreateLeaveRequest(_tom.Id, _casual.Id, Today.AddDays(5), Today.AddDays(5), "x", false, null)));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.UpdateAsync(AddLeave(_tom), new UpdateLeaveRequest(_casual.Id, Today.AddDays(6), Today.AddDays(6), "x", false, null)));
    }

    [Fact]
    public async Task Attendance_CoversTheTeamOnly()
    {
        foreach (var e in new[] { _tom, _una, _zed }) _db.Add(new AttendanceRecord { EmployeeId = e.Id, Date = Today, Status = AttendanceStatus.Present, CheckIn = new TimeOnly(9, 0) });
        AddCorrection(_tom); AddCorrection(_zed);
        var service = new AttendanceService(_uow, await Allowed("GET", "/api/attendance/today"));

        Assert.Equal(["Tom Rao", "Una Rao"], (await service.GetTodayAsync()).Select(r => r.EmployeeName).Order());
        Assert.Equal(2, (await service.GetSummaryAsync()).Present);
        Assert.Equal(["Tom Rao", "Una Rao"], (await service.GetTodayOverviewAsync()).Present.Select(r => r.EmployeeName).Order());
        Assert.Equal(["Tom Rao"], (await service.GetRegularizationsAsync()).Select(r => r.EmployeeName));
        Assert.NotEmpty(await service.GetMusterAsync(_una.Id, Today.Year, Today.Month));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.GetMusterAsync(_zed.Id, Today.Year, Today.Month));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.GetForEmployeeMonthAsync(_zed.Id, Today.Year, Today.Month));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.GetTodayPunchesAsync(_zed.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.RecordPunchAsync(new CreatePunchRequest(_tom.Id, "ClockIn", null, null)));
    }

    [Fact]
    public async Task Corrections_CanBeDecidedForTheTeamOnly()
    {
        var service = new AttendanceService(_uow, await Allowed("POST", $"/api/attendance/regularizations/{Guid.NewGuid()}/approve"));
        Assert.Equal("Approved", (await service.DecideRegularizationAsync(AddCorrection(_tom), true)).Status);
        await Assert.ThrowsAsync<ForbiddenException>(() => service.DecideRegularizationAsync(AddCorrection(_zed), true));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.DecideRegularizationAsync(AddCorrection(_mira), true));
    }

    [Fact]
    public async Task Approvals_ListTotalAndApproveAll_TouchTheTeamOnly()
    {
        AddLeave(_tom); AddLeave(_zed); AddLeave(_mira); AddCorrection(_una); AddCorrection(_zed);
        foreach (var e in new[] { _tom, _zed }) _db.Add(new ApprovalRequest { EmployeeId = e.Id, Type = ApprovalType.Overtime, Title = "OT", Details = "2h", Status = ApprovalStatus.Pending, SubmittedAtUtc = DateTime.UtcNow });
        await _db.SaveChangesAsync();

        var list = await Approvals(await Allowed("GET", "/api/approvals")).ListAsync(ApprovalStatus.Pending, null);
        Assert.Equal(["Tom Rao", "Tom Rao", "Una Rao"], list.Select(a => a.EmployeeName).Order());
        foreach (var type in new[] { ApprovalType.Leave, ApprovalType.Overtime, ApprovalType.Regularization })
            Assert.DoesNotContain(await Approvals(await Allowed("GET", "/api/approvals")).ListAsync(null, type), a => a.EmployeeId == _zed.Id || a.EmployeeId == _mira.Id);
        Assert.Equal(3, (await Approvals(await Allowed("GET", "/api/approvals/summary")).GetSummaryAsync()).TotalPending);

        var zedOvertime = _db.ApprovalRequests.Single(a => a.EmployeeId == _zed.Id).Id;
        await Assert.ThrowsAsync<ForbiddenException>(async () => await Approvals(await Allowed("POST", $"/api/approvals/{zedOvertime}/approve")).DecideAsync(zedOvertime, true, null));

        Assert.Equal(3, await Approvals(await Allowed("POST", "/api/approvals/approve-all")).ApproveAllAsync());
        Assert.Equal(2, _db.LeaveRequests.Count(l => l.Status == LeaveStatus.Pending));
        Assert.Equal(_zed.Id, _db.RegularizationRequests.Single(r => r.Status == ApprovalStatus.Pending).EmployeeId);
        Assert.Equal(_zed.Id, _db.ApprovalRequests.Single(a => a.Status == ApprovalStatus.Pending).EmployeeId);
    }

    [Theory]
    [InlineData("GET", "/api/payroll/runs")]
    [InlineData("GET", "/api/organization/settings")]
    [InlineData("GET", "/api/roles")]
    [InlineData("GET", "/api/shift/templates")]
    [InlineData("GET", "/api/reports/attendance")]
    [InlineData("GET", "/api/onboarding")]
    [InlineData("PUT", "/api/employees/00000000-0000-0000-0000-000000000001")]
    [InlineData("POST", "/api/employees")]
    [InlineData("DELETE", "/api/employees/00000000-0000-0000-0000-000000000001")]
    public async Task CompanyWidePages_StayClosed_EvenWithFullPermissionSaved(string method, string path)
    {
        foreach (var page in _db.NavigationItems.ToList())
        {
            var p = _db.RoleNavigations.SingleOrDefault(x => x.RoleId == _role.Id && x.NavigationItemId == page.Id);
            if (p is null) _db.Add(p = new RoleNavigation { RoleId = _role.Id, NavigationItemId = page.Id });
            p.IsFull = true;
        }
        await _db.SaveChangesAsync();
        Assert.Null(await Ask(method, path));
    }

    [Fact]
    public async Task TurningApprovalsOff_StopsEveryApproval_ButNotTheirOwnLeaveRequests()
    {
        Permission("APPR").IsEdit = false;
        await _db.SaveChangesAsync();
        var id = Guid.NewGuid();
        foreach (var path in new[] { $"/api/leave/requests/{id}/approve", $"/api/leave/requests/{id}/reject", $"/api/attendance/regularizations/{id}/approve", $"/api/approvals/{id}/approve", "/api/approvals/approve-all" })
            Assert.Null(await Ask("POST", path));
        Assert.NotNull(await Ask("POST", "/api/leave/requests"));
        Assert.NotNull(await Ask("GET", "/api/approvals"));
    }

    [Fact]
    public async Task TurningAttendanceOff_LeavesOnlyTheirOwnRecords()
    {
        Permission("ATTD").IsView = false;
        await _db.SaveChangesAsync();
        Assert.Null(await Ask("GET", $"/api/attendance/muster/{_tom.Id}"));
        var user = await Allowed("GET", "/api/attendance/today");
        Assert.Empty(user.TeamEmployeeIds);
        Assert.Equal([_mira.Id], user.TeamScope());
    }

    [Fact]
    public async Task SavingPermissions_KeepsCompanyWidePagesOff_AndTheMenuAgrees()
    {
        var nav = new NavigationService(_uow);
        await nav.SaveRolePermissionsAsync(new SaveRolePermissionsRequest(_role.Id,
            _db.NavigationItems.Select(n => new SaveRolePermissionItem(n.Id, true, true, true, true, true)).ToList()));

        var rows = (await nav.GetRolePermissionsAsync(_role.Id)).ToDictionary(r => r.NavigationTitle);
        Assert.Equal((TeamAccess.NotAvailable, false, false), (rows["PAYR"].Limit, rows["PAYR"].IsView, rows["PAYR"].IsFull));
        Assert.Equal((TeamAccess.ViewOnly, true, false), (rows["EMPL"].Limit, rows["EMPL"].IsView, rows["EMPL"].IsEdit));
        Assert.Equal((null, true), (rows["APPR"].Limit, rows["APPR"].IsFull));
        Assert.False(Permission("PAYR").IsFull);

        var menu = await nav.GetUserNavigationAsync(_user.Id);
        Assert.Equal(["APPR", "ATTD", "DASH", "EMPL", "LEAV", "PAYS", "PROF"], menu.Select(i => i.Code).Order());
        Assert.True(menu.Single(i => i.Code == "APPR").CanEdit);
        Assert.False(menu.Single(i => i.Code == "EMPL").CanEdit);
    }

    [Fact]
    public async Task ANewRequest_TellsTheirOwnManager()
    {
        var staff = new StaffCaller(_tom);
        await new LeaveService(_uow, staff).CreateAsync(new CreateLeaveRequest(null, _casual.Id, Today.AddDays(5), Today.AddDays(5), "Trip", false, null));
        Assert.Equal(_user.Id, _db.Notifications.Single(n => n.Title == "Team Leave Request").UserId);
        await new LeaveService(_uow, new StaffCaller(_zed)).CreateAsync(new CreateLeaveRequest(null, _casual.Id, Today.AddDays(5), Today.AddDays(5), "Trip", false, null));
        Assert.Single(_db.Notifications.Where(n => n.Title == "Team Leave Request"));
    }

    [Fact]
    public async Task WhoMayGiveTheRole_AndItsNameIsReserved()
    {
        RoleGuard.EnsureCanAssign(new StaffCaller(_zed, "HR Manager"), TeamAccess.RoleCode);
        RoleGuard.EnsureCanAssign(new StaffCaller(_zed, "Company Admin"), TeamAccess.RoleCode);
        Assert.Throws<ForbiddenException>(() => RoleGuard.EnsureCanAssign(new StaffCaller(_zed, "Employee"), TeamAccess.RoleCode));
        Assert.Throws<ForbiddenException>(() => RoleGuard.EnsureCanAssign(new StaffCaller(_mira, TeamAccess.RoleName), "HrManager"));
        Assert.True(RoleGuard.IsReserved("team manager"));
        Assert.False(RoleGuard.IsAdmin(TeamAccess.RoleName));
        await Assert.ThrowsAsync<ValidationException>(() => new RoleService(_uow, new StaffCaller(_zed, "Company Admin")).DeleteRoleAsync(_role.Id));
    }

    [Fact]
    public void OnlyEndpointsThatKnowAboutTeams_LetATeamManagerIn()
    {
        var open = typeof(EmployeesController).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly).Cast<MemberInfo>().Append(t))
            .Where(m => m.GetCustomAttributes<AuthorizeAttribute>().Any(a => a.Policy == "ManagerOrAbove"))
            .Select(m => $"{m.DeclaringType?.Name ?? m.Name}")
            .Distinct().Order();
        Assert.Equal(["ApprovalsController", "AttendanceController", "LeaveController"], open);
    }

    /// <summary>The framework's own accessor forgets its value when the async helper returns.</summary>
    private sealed class Accessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    private sealed class StaffCaller(Employee employee, string role = "Employee") : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId { get; } = Guid.NewGuid();
        public string? Email => employee.Email;
        public string? Role => role;
        public Guid? EmployeeId => employee.Id;
        public Guid? CompanyId => null;
        public bool IsInRole(string r) => string.Equals(role, r, StringComparison.OrdinalIgnoreCase);
    }
}
