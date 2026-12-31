using Hrms.Application.Abstractions.Security;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hrms.Tests;

/// <summary>Server rules from the "HRMS Bug" document.</summary>
public sealed class BugDocumentRulesTests
{
    private sealed class Caller(string role, Guid? employeeId = null) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId { get; } = Guid.NewGuid();
        public string? Email => "caller@x.test";
        public string? Role => role;
        public Guid? EmployeeId => employeeId;
        public Guid? CompanyId => null;
        public bool IsInRole(string r) => string.Equals(role, r, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly DateOnly Yesterday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);

    private readonly HrmsDbContext _db = new(new DbContextOptionsBuilder<HrmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly UnitOfWork _uow;
    private readonly Department _dept = new() { Name = "Ops", Code = "OPS" };
    private readonly Designation _used, _free;
    private readonly Employee _hr, _otherHr, _staff;
    private readonly Shift _shift = new() { Name = "Day", StartTime = new TimeOnly(8, 0), EndTime = new TimeOnly(17, 0), DailyHours = 8, LateGraceMinutes = 15, WorkingDays = "Sun, Mon, Tue, Wed, Thu, Fri, Sat" };

    public BugDocumentRulesTests()
    {
        _uow = new UnitOfWork(_db);
        _used = new Designation { Name = "Welder", Department = _dept };
        _free = new Designation { Name = "Fitter", Department = _dept };
        var hrRole = new Role { Name = "HR Manager", Code = "HrManager" };
        var staffRole = new Role { Name = "Employee", Code = "Employee" };
        _db.AddRange(new CompanySettings { CompanyName = "Test", TimeZone = "UTC" }, _dept, _used, _free, _shift, hrRole, staffRole);
        _hr = Add("Hema", hrRole);
        _otherHr = Add("Hari", hrRole);
        _staff = Add("Sunil", staffRole);
        _staff.Designation = _used;
        _db.SaveChanges();
    }

    private Employee Add(string name, Role role)
    {
        var e = new Employee
        {
            EmployeeCode = "E-" + name, FirstName = name, LastName = "Patel", Email = name.ToLowerInvariant() + "@x.test", JobTitle = "Worker",
            Department = _dept, Shift = _shift, JoinDate = Yesterday.AddYears(-3), Status = EmploymentStatus.Active,
        };
        _db.Add(e);
        _db.Add(new User { Email = e.Email, NormalizedEmail = e.Email.ToUpperInvariant(), FullName = name, Employee = e, Role = role });
        return e;
    }

    private ICurrentUser Hr => new Caller("HR Manager", _hr.Id);
    private AttendanceService Attendance(ICurrentUser c) => new(_uow, c);
    private EmployeeService Employees(ICurrentUser c) => new(_uow, c, new FakePasswordHasher(), new FakeEmailSender());
    private Task<AttendanceRecordDto> Manual(string status, int hour = 9) => Attendance(Hr).RecordManualAttendanceAsync(
        new(_staff.Id, Yesterday, new TimeOnly(hour, 0), new TimeOnly(18, 0), status, "Forgot"));

    [Fact]
    public async Task ADesignationInUse_CannotBeDeleted_AndTheMessageNamesTheEmployee()
    {
        var org = new OrganizationService(_uow);
        var error = await Assert.ThrowsAsync<ConflictException>(() => org.DeleteDesignationAsync(_used.Id));
        Assert.Contains("Sunil Patel", error.Message);
        await org.DeleteDesignationAsync(_free.Id);
        Assert.False(await _db.Designations.AnyAsync(d => d.Id == _free.Id));
    }

    [Fact]
    public async Task DeletingADepartment_DeletesItsDesignations_ButNotWhileItHasEmployees()
    {
        var org = new OrganizationService(_uow);
        await Assert.ThrowsAsync<ConflictException>(() => org.DeleteDepartmentAsync(_dept.Id));
        var empty = new Department { Name = "Paint", Code = "PNT" };
        _db.AddRange(empty, new Designation { Name = "Painter", Department = empty });
        await _db.SaveChangesAsync();

        await org.DeleteDepartmentAsync(empty.Id);
        Assert.Equal(["Fitter", "Welder"], await _db.Designations.Select(d => d.Name).OrderBy(n => n).ToListAsync());
    }

    [Fact]
    public async Task HrOpensStaffAndOwnProfile_NotAnotherHrPersons()
    {
        var service = Employees(Hr);
        Assert.Equal("Sunil Patel", (await service.GetAsync(_staff.Id)).FullName);
        Assert.Equal("Hema Patel", (await service.GetAsync(_hr.Id)).FullName);
        await Assert.ThrowsAsync<ForbiddenException>(() => service.GetAsync(_otherHr.Id));
        Assert.Equal("Hari Patel", (await Employees(new Caller("Company Admin")).GetAsync(_otherHr.Id)).FullName);

        async Task<string> Codes(string? purpose) => string.Join(",", (await service.SearchAsync(new EmployeeQuery(For: purpose))).Items.Select(e => e.EmployeeCode));
        Assert.Equal("E-Hema,E-Sunil", await Codes(EmployeeService.ForProfile));
        Assert.Equal("E-Hari,E-Sunil", await Codes(EmployeeService.ForAttendance));
        Assert.False((await service.SearchAsync(new EmployeeQuery())).Items.Single(e => e.Id == _otherHr.Id).CanOpenProfile);
    }

    [Fact]
    public async Task HrCannotRecordAPunchForThemselvesAtAChosenTime()
    {
        CreatePunchRequest At(Guid id) => new(id, "ClockIn", null, null, PunchDate: Yesterday, PunchTime: new TimeOnly(9, 0));
        await Assert.ThrowsAsync<ForbiddenException>(() => Attendance(Hr).RecordPunchAsync(At(_hr.Id)));
        await Attendance(Hr).RecordPunchAsync(At(_staff.Id));
        Assert.Equal(_staff.Id, (await _db.Set<EmployeePunch>().SingleAsync()).EmployeeId);
    }

    [Fact]
    public async Task ManualPresent_StaysPresentEverywhere_EvenAfterTheShiftStart()
    {
        // The shift starts at 8:00, so 9:00 would be late, but HR chose Present.
        Assert.Equal("Present", (await Manual("Present")).Status);
        var muster = (await Attendance(Hr).GetMusterAsync(_staff.Id, Yesterday.Year, Yesterday.Month)).Single(d => d.Date == Yesterday);
        var daily = (await Attendance(Hr).GetDailyPageAsync(Yesterday, "Sunil", null, 1, 10)).Items.Single();
        Assert.Equal(("Present", "Present"), (muster.Status, daily.Status));
        Assert.Contains(await _db.Notifications.ToListAsync(), n => n.Message.Contains("was set to Present"));
    }

    [Fact]
    public async Task ABreakAddedToAFinishedDay_KeepsTheEveningClockOut()
    {
        await Attendance(Hr).RecordManualAttendanceAsync(new(_staff.Id, Yesterday, new TimeOnly(9, 0), new TimeOnly(21, 0), "Present", "Late evening"));
        foreach (var (type, hour) in new[] { ("BreakIn", 17), ("BreakOut", 18) })
        {
            await Attendance(Hr).RecordPunchAsync(new(_staff.Id, type, null, null, PunchDate: Yesterday, PunchTime: new TimeOnly(hour, 0)));
        }
        var day = (await Attendance(Hr).GetMusterAsync(_staff.Id, Yesterday.Year, Yesterday.Month)).Single(d => d.Date == Yesterday);
        Assert.Equal(("21:00", 60, 11m), (day.CheckOut, day.BreakMinutes, day.WorkHours));
    }

    [Fact]
    public async Task AttendanceHrSetsDirectly_IsNotListedAsARequest()
    {
        await Attendance(Hr).CreateRegularizationAsync(new(_staff.Id, Yesterday, new TimeOnly(9, 0), new TimeOnly(18, 0), "HR change"));
        await Attendance(Hr).CreateRegularizationAsync(new(_hr.Id, Yesterday, new TimeOnly(9, 0), new TimeOnly(18, 0), "My request"));
        Assert.Equal("My request", Assert.Single((await Attendance(Hr).SearchRegularizationsAsync(null, 1, 10)).Items).Reason);
    }

    [Fact]
    public async Task LeaveOverNewYear_ShowsTheDaysOfTheNextYear()
    {
        var type = new LeaveType { Name = "Casual Leave", MaxDaysPerYear = 12, IsPaid = true };
        var year = DateTime.UtcNow.Year;
        _db.AddRange(type, new LeaveRequest { EmployeeId = _staff.Id, LeaveType = type, FromDate = new(year, 12, 31), ToDate = new(year + 1, 1, 1), Days = 2, Reason = "x", Status = LeaveStatus.Approved });
        await _db.SaveChangesAsync();
        var all = (await new LeaveService(_uow, Hr).GetAllBalancesAsync(year, _staff.Id)).Single().Balances.Single();
        var own = (await new LeaveService(_uow, new Caller("Employee", _staff.Id)).GetBalancesAsync(_staff.Id)).Single();
        Assert.Equal((1m, 1m), (all.Used, all.UsedNextYear));
        Assert.Equal((1m, 1m), (own.Used, own.UsedNextYear));
    }

    [Fact]
    public async Task DailyPage_CountsOnTimeAndLeftEarly_AndCanListEveryone()
    {
        void Day(Employee e, AttendanceStatus status, int left) => _db.Add(new AttendanceRecord
            { EmployeeId = e.Id, Date = Yesterday, Status = status, CheckIn = new TimeOnly(8, 0), CheckOut = new TimeOnly(left, 0) });
        Day(_staff, AttendanceStatus.Present, 15);
        Day(_otherHr, AttendanceStatus.Late, 17);
        var leaver = Add("Lina", _db.Roles.Local.First(r => r.Code == "Employee"));
        leaver.Status = EmploymentStatus.Resigned;
        await _db.SaveChangesAsync();

        var day = await Attendance(Hr).GetDailyPageAsync(Yesterday, null, null, 1, 10);
        Assert.Equal((2, 1, 1, 1), (day.PresentCount, day.LateCount, day.OnTimeCount, day.EarlyOutCount));
        Assert.True(day.Items.Single(p => p.EmployeeId == _staff.Id).IsEarlyOut);
        Assert.DoesNotContain(day.Items, p => p.EmployeeId == leaver.Id);
        Assert.Contains((await Attendance(Hr).GetDailyPageAsync(Yesterday, null, null, 1, 10, default, everyone: true)).Items, p => p.EmployeeId == leaver.Id);
    }

    [Fact]
    public async Task WorkingEmployees_LeavesOutPeopleWhoLeft()
    {
        _otherHr.Status = EmploymentStatus.Terminated;
        await _db.SaveChangesAsync();
        var working = await Employees(Hr).SearchAsync(new EmployeeQuery { For = EmployeeService.ForWorking });
        Assert.Equal(2, working.Total);
        Assert.DoesNotContain(working.Items, e => e.Id == _otherHr.Id);
        Assert.Equal(3, (await Employees(Hr).SearchAsync(new EmployeeQuery())).Total);
    }

    [Fact]
    public async Task LeaveDays_FollowTheEmployeesOwnShiftAndHolidays()
    {
        // Monday to Sunday. This shift is off on Friday, not on Saturday and Sunday.
        var monday = new DateOnly(2026, 6, 1);
        _shift.WorkingDays = "Sun, Mon, Tue, Wed, Thu, Sat";
        _db.Add(new Holiday { Name = "Fair", Date = monday.AddDays(1) });
        await _db.SaveChangesAsync();
        var leave = new LeaveService(_uow, new Caller("Employee", _staff.Id));

        var days = await leave.CountDaysAsync(null, monday, monday.AddDays(6));
        Assert.Equal((7, 1, 1, 5, false), (days.TotalDays, days.HolidayDays, days.WeekOffDays, days.LeaveDays, days.AllHolidays));
        Assert.Contains("Fair", Assert.Single(days.OverlappingHolidayLabels));
        Assert.True((await leave.CountDaysAsync(null, monday.AddDays(1), monday.AddDays(1))).AllHolidays);
        Assert.Equal(0, (await leave.CountDaysAsync(null, monday, monday.AddDays(-1))).TotalDays);
        await Assert.ThrowsAsync<ForbiddenException>(() => leave.CountDaysAsync(_otherHr.Id, monday, monday));
    }
}
