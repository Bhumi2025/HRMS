using Hrms.Application.Abstractions.Security;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hrms.Tests;

/// <summary>Bugs B12 to B14 and B17 to B21 in docs/hrms-bugs.md.</summary>
public sealed class LeaveShiftMusterRulesTests
{
    private sealed class Caller(string role, Guid? employeeId = null, Guid? userId = null) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId { get; } = userId ?? Guid.NewGuid();
        public string? Email => role.Replace(" ", "").ToLowerInvariant() + "@x.test";
        public string? Role => role;
        public Guid? EmployeeId => employeeId;
        public Guid? CompanyId => null;
        public bool IsInRole(string r) => string.Equals(role, r, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private sealed class World
    {
        public HrmsDbContext Db { get; } = new(new DbContextOptionsBuilder<HrmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public UnitOfWork Uow { get; }
        public Employee Asha { get; }
        public Employee Riya { get; }
        public LeaveType Casual { get; } = new() { Name = "Casual Leave", MaxDaysPerYear = 12, IsPaid = true };
        public Shift AllDays { get; } = new() { Name = "Every day", StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(18, 0), DailyHours = 8, WorkingDays = "Sun, Mon, Tue, Wed, Thu, Fri, Sat" };
        public ICurrentUser Hr { get; } = new Caller("HR Manager");
        public ICurrentUser Admin { get; } = new Caller("Company Admin");

        public World()
        {
            Uow = new UnitOfWork(Db);
            Db.Add(new CompanySettings { CompanyName = "Test", TimeZone = "UTC" });
            Db.AddRange(Casual, AllDays);
            var dept = new Department { Name = "Ops", Code = "OPS" };
            Db.Add(dept);
            Asha = NewEmployee("Asha", dept);
            Riya = NewEmployee("Riya", dept);
            Db.SaveChanges();
        }

        private Employee NewEmployee(string name, Department dept)
        {
            var e = new Employee
            {
                EmployeeCode = "E-" + name, FirstName = name, LastName = "Patel", Email = name.ToLowerInvariant() + "@x.test", JobTitle = "Worker",
                Department = dept, Shift = AllDays, JoinDate = new DateOnly(Today.Year - 3, 1, 1), Status = EmploymentStatus.Active,
            };
            Db.Add(e);
            return e;
        }

        public LeaveService Leave(ICurrentUser caller) => new(Uow, caller);
        public ICurrentUser As(Employee e) => new Caller("Employee", e.Id);
        public AttendanceService Attendance(ICurrentUser caller) => new(Uow, caller);

        public void AddApproved(Employee e, DateOnly from, DateOnly to, decimal days)
        {
            Db.Add(new LeaveRequest { EmployeeId = e.Id, LeaveTypeId = Casual.Id, FromDate = from, ToDate = to, Days = days, Reason = "x", Status = LeaveStatus.Approved });
            Db.SaveChanges();
        }

        public void Finalize(DateOnly month)
        {
            Db.Add(new PayrollRun { Year = month.Year, Month = month.Month, Status = PayrollStatus.Processed });
            Db.SaveChanges();
        }
    }

    private static DateOnly D(int month, int day, int year = 2025) => new(year, month, day);

    // ── B12 ──
    [Fact]
    public async Task B12_BulkChange_PreviewsThenApplies_AndKeepsHistory()
    {
        var w = new World();
        var service = w.Attendance(w.Hr);
        var dates = Enumerable.Range(1, 28).Select(d => D(2, d)).ToList();
        w.AddApproved(w.Asha, D(2, 3), D(2, 4), 2);
        var request = new BulkAttendanceRequest([w.Asha.Id, w.Riya.Id], dates, "Present", "Machine was down", Preview: true);

        var preview = await service.ApplyBulkAttendanceAsync(request);
        Assert.Equal(54, preview.AppliedCount);
        Assert.Equal(2, preview.Skipped.Count(s => s.Why == "Approved leave"));
        Assert.Empty(w.Db.AttendanceRecords);
        Assert.Empty(w.Db.AttendanceBulkActions);

        await service.ApplyBulkAttendanceAsync(request with { Preview = false });
        Assert.Equal(54, await w.Db.AttendanceRecords.CountAsync(a => a.Status == AttendanceStatus.Present));

        await service.ApplyBulkAttendanceAsync(new BulkAttendanceRequest([w.Riya.Id], [D(2, 5)], "Absent", "Corrected"));
        var history = await service.GetBulkAttendanceHistoryAsync();
        Assert.Equal(2, history.Count);
        var last = Assert.Single(await service.GetBulkAttendanceChangesAsync(history.Single(h => h.Action == "Absent").Id));
        Assert.Equal(("Present", "Absent"), (last.OldStatus, last.NewStatus));
        Assert.Equal("Corrected", history.Single(h => h.Action == "Absent").Reason);
    }

    [Theory]
    [InlineData("FirstHalf", 0)]
    [InlineData("SecondHalf", 1)]
    [InlineData("HalfDay", 0)]
    public async Task BulkHalfDay_UsesTheChosenHalfOfEachEmployeesOwnShift(string action, int half)
    {
        var w = new World();
        w.AllDays.StartTime = new TimeOnly(9, 0);
        w.AllDays.EndTime = new TimeOnly(18, 0);
        w.AllDays.DailyHours = 8;
        var early = new Shift { Name = "Early", StartTime = new TimeOnly(6, 30), EndTime = new TimeOnly(15, 0), DailyHours = 8, WorkingDays = w.AllDays.WorkingDays };
        w.Db.Add(early);
        w.Riya.Shift = early;
        await w.Db.SaveChangesAsync();
        var service = w.Attendance(w.Hr);

        await service.ApplyBulkAttendanceAsync(new BulkAttendanceRequest([w.Asha.Id, w.Riya.Id], [D(2, 5)], action, "Doctor visit"));

        var asha = await w.Db.AttendanceRecords.SingleAsync(a => a.EmployeeId == w.Asha.Id);
        var riya = await w.Db.AttendanceRecords.SingleAsync(a => a.EmployeeId == w.Riya.Id);
        (TimeOnly?, TimeOnly?)[] expectedAsha = [(new(9, 0), new(13, 0)), (new(14, 0), new(18, 0))];
        (TimeOnly?, TimeOnly?)[] expectedRiya = [(new(6, 30), new(10, 30)), (new(11, 0), new(15, 0))];
        Assert.Equal(expectedAsha[half], (asha.CheckIn, asha.CheckOut));
        Assert.Equal(expectedRiya[half], (riya.CheckIn, riya.CheckOut));
        Assert.All([asha, riya], r => Assert.Equal((AttendanceStatus.HalfDay, 4m), (r.Status, r.WorkHours)));
        Assert.Equal(action, Assert.Single(await service.GetBulkAttendanceHistoryAsync()).Action);
        Assert.Equal("HalfDay", (await service.GetMusterAsync(w.Asha.Id, 2025, 2)).Single(d => d.Date == D(2, 5)).Status);
    }

    [Fact]
    public async Task B12_BulkChange_IsRefusedForFinalizedMonths_EmployeesAndMissingReason()
    {
        var w = new World();
        w.Finalize(D(2, 1));
        BulkAttendanceRequest Ask(string reason = "Because") => new([w.Asha.Id], [D(1, 31), D(2, 1)], "Absent", reason);

        await Assert.ThrowsAsync<ConflictException>(() => w.Attendance(w.Hr).ApplyBulkAttendanceAsync(Ask()));
        await Assert.ThrowsAsync<ForbiddenException>(() => w.Attendance(w.As(w.Asha)).ApplyBulkAttendanceAsync(Ask()));
        await Assert.ThrowsAsync<ForbiddenException>(() => w.Attendance(w.As(w.Asha)).GetBulkAttendanceHistoryAsync());
        await Assert.ThrowsAsync<ValidationException>(() => w.Attendance(w.Hr).ApplyBulkAttendanceAsync(Ask(" ")));
        Assert.Empty(w.Db.AttendanceRecords);
    }

    [Fact]
    public async Task B12_BulkPresent_SkipsWeekOffsAndFutureDays_UnlessDaysOffAreIncluded()
    {
        var w = new World();
        w.AllDays.WorkingDays = "Mon, Tue, Wed, Thu, Fri, Sat";
        await w.Db.SaveChangesAsync();
        var request = new BulkAttendanceRequest([w.Asha.Id], [D(6, 1), D(6, 2), Today.AddDays(3)], "Present", "Reason", Preview: true); // 1 June 2025 is a Sunday

        var normal = await w.Attendance(w.Hr).ApplyBulkAttendanceAsync(request);
        Assert.Equal(["Week off", "Future date"], normal.Skipped.Select(s => s.Why));
        var withDaysOff = await w.Attendance(w.Hr).ApplyBulkAttendanceAsync(request with { IncludeDaysOff = true });
        Assert.Equal(2, withDaysOff.AppliedCount);
    }

    // ── B13 ──
    [Fact]
    public async Task B13_ShiftKeepsSeveralWeekOffRules_AndANewSelectionReplacesThem()
    {
        var w = new World();
        var service = new OrganizationService(w.Uow);
        SaveShiftRequest Ask(params WeekOffRuleDto[] rules) => new(
            "Rules", new TimeOnly(9, 0), new TimeOnly(18, 0), 9, "Mon, Tue, Wed, Thu, Fri, Sat", WeekOffRules: rules);

        var saved = await service.CreateShiftAsync(Ask(new(6, [2, 4]), new(1, [1])));
        Assert.Equal(2, saved.WeekOffRules!.Count);
        var emp = new Employee { Shift = await w.Db.Shifts.SingleAsync(s => s.Id == saved.Id) };
        bool Off(int day) => AttendanceService.IsEmployeeWeekOff(emp, D(2, day)); // 1 Feb 2025 is a Saturday
        Assert.True(Off(8) && Off(22) && Off(3) && Off(2));
        Assert.False(Off(1) || Off(15) || Off(10));

        await service.UpdateShiftAsync(saved.Id, Ask(new WeekOffRuleDto(6, [3])));
        Assert.True(Off(15));
        Assert.False(Off(8) || Off(22) || Off(3));

        await service.UpdateShiftAsync(saved.Id, Ask());
        Assert.False(Off(15));
        await Assert.ThrowsAsync<ValidationException>(() => service.UpdateShiftAsync(saved.Id, Ask(new(6, [1]), new(6, [2]))));
        await Assert.ThrowsAsync<ValidationException>(() => service.UpdateShiftAsync(saved.Id, Ask(new WeekOffRuleDto(6, []))));
    }

    // ── B14 ──
    [Theory]
    [InlineData("राम")]
    [InlineData("જેનિશ")]
    [InlineData("முருகன்")]
    [InlineData("O'Brien")]
    [InlineData("Anne-Marie")]
    public void B14_ValidNamesInAnyLanguageAreAllowed(string name) => Assert.Equal(name, PersonName.Clean(name, "First name", true, 2));

    [Theory]
    [InlineData("Ram1")]
    [InlineData("Ram@")]
    [InlineData("<b>Ram")]
    [InlineData("-Ram")]
    [InlineData("😀")]
    public void B14_OtherCharactersAreRefused(string name) =>
        Assert.Throws<ValidationException>(() => PersonName.Clean(name, "First name", true));

    [Theory]
    [InlineData("Raj", null, "raj")]
    [InlineData("Raj", "Raj", "Shah")]
    [InlineData("Raj", "Shah", "Shah")]
    public void B14_TheSameWordTwiceIsRefused(string first, string? middle, string last)
    {
        Assert.Throws<ValidationException>(() => PersonName.EnsureDifferent(first, middle, last));
        PersonName.EnsureDifferent("Raj", null, "Shah");
    }

    // ── B17 ──
    [Fact]
    public void B17_MonthlyCredit_CarryForwardAndLimit()
    {
        var type = new LeaveType { MaxDaysPerYear = 12, CreditFrequency = "Monthly", CarryForwardMaxDays = 5, CarryForwardFromYear = 2024, MaxBalance = 10 };
        LeaveCredit.Position At(int year, int month, params LeaveRequest[] leaves) =>
            LeaveCredit.For(type, D(1, 1, 2020), year, D(month, 28, year), leaves, []);

        Assert.Equal(3, At(2024, 3).Balance);
        Assert.Equal(10, At(2024, 12).Balance); // stops at the limit, not 12
        var next = At(2025, 2);
        Assert.Equal((5m, 2m, 7m), (next.CarriedForward, next.Credited, next.Balance));

        var used = new LeaveRequest { LeaveTypeId = type.Id, FromDate = D(6, 1, 2024), ToDate = D(6, 4, 2024), Days = 4 };
        Assert.Equal(8, At(2024, 12, used).Balance);

        type.CreditFrequency = "Yearly";
        type.MaxBalance = null;
        Assert.Equal(17, At(2025, 1).Balance);
    }

    [Theory]
    [InlineData(0, 0)] // carry forward not ticked
    [InlineData(365, 9)] // ticked without a limit: every unused day moves
    [InlineData(4, 4)]
    public void CarryForward_MovesUnusedDaysOnlyWhenTurnedOn(int carryDays, int expected)
    {
        var type = new LeaveType { MaxDaysPerYear = 12, CarryForwardMaxDays = carryDays, CarryForwardFromYear = carryDays > 0 ? 2024 : null };
        var used = new LeaveRequest { LeaveTypeId = type.Id, FromDate = D(6, 3, 2024), ToDate = D(6, 5, 2024), Days = 3 };

        var next = LeaveCredit.For(type, D(1, 1, 2020), 2025, D(1, 31), [used], []);

        Assert.Equal((expected, 12m + expected), (next.CarriedForward, next.Balance));
    }

    [Fact]
    public void B17_MonthlyCredit_StartsInTheJoiningMonth()
    {
        var type = new LeaveType { MaxDaysPerYear = 12, CreditFrequency = "Monthly" };
        Assert.Equal(3, LeaveCredit.For(type, D(10, 15), 2025, D(12, 31), [], []).Balance);
        Assert.Equal(0, LeaveCredit.For(type, D(10, 15), 2024, D(12, 31, 2024), [], []).Balance);
    }

    [Fact]
    public async Task B17_LeaveNotYetEarnedIsRefused_AndRulesAreValidated()
    {
        var w = new World();
        SaveLeaveTypeRequest Rule(string how, decimal carry = 0, decimal? max = null) => new("Casual Leave", 12, true, "#fff", null, how, carry, max);
        await w.Leave(w.Hr).UpdateLeaveTypeAsync(w.Casual.Id, Rule("Monthly", 5, 20));
        Assert.Equal(DateTime.UtcNow.Year, w.Casual.CarryForwardFromYear);

        var jan = new DateOnly(Today.Year, 1, 10);
        await Assert.ThrowsAsync<ValidationException>(() => w.Leave(w.Admin).CreateAsync(new(w.Asha.Id, w.Casual.Id, jan, jan.AddDays(1), "Trip")));
        await w.Leave(w.Admin).CreateAsync(new(w.Asha.Id, w.Casual.Id, jan, jan, "Trip"));

        await Assert.ThrowsAsync<ValidationException>(() => w.Leave(w.Hr).UpdateLeaveTypeAsync(w.Casual.Id, Rule("Weekly")));
        await Assert.ThrowsAsync<ValidationException>(() => w.Leave(w.Hr).UpdateLeaveTypeAsync(w.Casual.Id, Rule("Monthly", 10, 5)));
    }

    // ── B18 ──
    [Fact]
    public async Task B18_ApprovedLeaveCannotBeEdited_ByAnyone_AndTheBalanceStays()
    {
        var w = new World();
        var from = Today.AddDays(1);
        if (from.AddDays(4).Year != from.Year) from = new DateOnly(from.Year + 1, 1, 2);
        var leave = await w.Leave(w.Admin).CreateAsync(new(w.Asha.Id, w.Casual.Id, from, from.AddDays(4), "Trip"));
        Assert.Equal("Approved", leave.Status);
        async Task<decimal> Used() => (await w.Leave(w.Hr).GetAllBalancesAsync(from.Year, w.Asha.Id)).Single().Balances.Single().Used;
        Assert.Equal(5, await Used());

        foreach (var who in new[] { w.As(w.Asha), w.Hr, w.Admin })
        {
            await Assert.ThrowsAsync<ConflictException>(() => w.Leave(who).UpdateAsync(leave.Id, new(w.Casual.Id, from, from.AddDays(1), "Shorter")));
        }
        Assert.Equal(LeaveStatus.Approved, (await w.Db.LeaveRequests.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(5, await Used());

        // One that still waits can be changed, and the change is kept in its history.
        var waiting = await w.Leave(w.As(w.Riya)).CreateAsync(new(w.Riya.Id, w.Casual.Id, from, from.AddDays(4), "Trip"));
        var edited = await w.Leave(w.As(w.Riya)).UpdateAsync(waiting.Id, new(w.Casual.Id, from, from.AddDays(1), "Shorter"));
        Assert.Equal(("Pending", 2m), (edited.Status, edited.Days));
        Assert.Contains("->", edited.ChangeLog);
    }

    [Fact]
    public async Task B18_LeaveOfOthers_StartedLeave_RejectedLeaveAndPaidMonthsCannotBeEdited()
    {
        var w = new World();
        w.AddApproved(w.Asha, Today.AddDays(-2), Today, 3);
        var id = (await w.Db.LeaveRequests.SingleAsync()).Id;
        var change = new UpdateLeaveRequest(w.Casual.Id, Today.AddDays(5), Today.AddDays(5), "Move");

        await Assert.ThrowsAsync<ForbiddenException>(() => w.Leave(w.As(w.Riya)).UpdateAsync(id, change));
        await Assert.ThrowsAsync<ConflictException>(() => w.Leave(w.As(w.Asha)).UpdateAsync(id, change));

        w.Finalize(Today.AddDays(-2));
        await Assert.ThrowsAsync<ConflictException>(() => w.Leave(w.Hr).UpdateAsync(id, change));

        (await w.Db.LeaveRequests.SingleAsync()).Status = LeaveStatus.Rejected;
        await w.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => w.Leave(w.Hr).UpdateAsync(id, change));
    }

    // ── B19 ──
    [Fact]
    public async Task B19_OnlyAnAdministratorRecordsPastDatesForOthers_WithAReason()
    {
        var w = new World();
        var past = Today.AddDays(-1);
        CreateLeaveRequest Ask(DateOnly day, string reason = "Was ill") => new(w.Asha.Id, w.Casual.Id, day, day, reason);

        await Assert.ThrowsAsync<ValidationException>(() => w.Leave(w.As(w.Asha)).CreateAsync(Ask(past)));
        await Assert.ThrowsAsync<ValidationException>(() => w.Leave(w.Admin).CreateAsync(Ask(past, " ")));
        await w.Leave(w.As(w.Asha)).CreateAsync(Ask(Today));
        await Assert.ThrowsAsync<ForbiddenException>(() => w.Leave(w.Hr).CreateAsync(Ask(past)));
        await w.Leave(w.Admin).CreateAsync(Ask(past));
    }

    // ── B20 ──
    [Fact]
    public async Task B20_FirstAndSecondHalf_AreSeparateLeaves()
    {
        var w = new World();
        CreateLeaveRequest Half(string? session) => new(w.Asha.Id, w.Casual.Id, Today, Today, "Doctor", true, session);
        var service = w.Leave(w.As(w.Asha));

        await Assert.ThrowsAsync<ValidationException>(() => service.CreateAsync(Half(null)));
        var first = await service.CreateAsync(Half("FirstHalf"));
        Assert.Equal((0.5m, "FirstHalf", true), (first.Days, first.HalfDaySession, first.IsHalfDay));
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateAsync(Half("FirstHalf")));
        await service.CreateAsync(Half("SecondHalf"));
    }

    // ── B21 ──
    [Fact]
    public async Task B21_AdminsAreToldAboutAPasswordChange_WithoutThePassword()
    {
        const string secret = "Brand-New@Pass9";
        var w = new World();
        var admin = new Role { Code = "CompanyAdmin", Name = "Company Admin" };
        var employee = new Role { Code = "Employee", Name = "Employee" };
        var boss = new User { Email = "boss@x.test", NormalizedEmail = "BOSS@X.TEST", FullName = "Boss", Role = admin, PasswordHash = "x", IsActive = true };
        var asha = new User { Email = w.Asha.Email, NormalizedEmail = w.Asha.Email.ToUpperInvariant(), FullName = "Asha", Role = employee, EmployeeId = w.Asha.Id, PasswordHash = "x", IsActive = true };
        w.Db.AddRange(boss, asha);
        await w.Db.SaveChangesAsync();

        var request = System.Text.Json.JsonSerializer.Deserialize<UpdateEmployeeRequest>(System.Text.Json.JsonSerializer.Serialize(new
        {
            w.Asha.FirstName, w.Asha.LastName, w.Asha.Email, w.Asha.DepartmentId, JobTitle = "Worker", Grade = "", EmploymentType = 1, Status = 1,
            JoinDate = w.Asha.JoinDate, BasicSalary = 1, Currency = "INR", ShiftId = w.AllDays.Id, Password = secret,
        }))!;
        await new EmployeeService(w.Uow, w.Hr, new IdentityPasswordHasher()).UpdateAsync(w.Asha.Id, request);

        var notice = await w.Db.Notifications.SingleAsync(n => n.Title == "Employee Password Changed");
        Assert.Equal(boss.Id, notice.UserId);
        Assert.Contains("Asha", notice.Message);
        Assert.DoesNotContain(secret, notice.Message);
    }
}
