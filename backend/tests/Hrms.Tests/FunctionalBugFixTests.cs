using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Persistence.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Hrms.Tests;

/// <summary>One test per functional bug (F…) found in docs/hrms-e2e-report.md.</summary>
public sealed class FunctionalBugFixTests
{
    // March 2026: 22 weekdays, starts on a Sunday, safely in the past, no holidays set up here.
    private const int Month = 3;
    private const int Year = 2026;

    private sealed class TestCurrentUser : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId { get; } = Guid.NewGuid();
        public string? Email => "someone@co.test";
        public string? Role { get; init; }
        public Guid? EmployeeId { get; init; }
        public Guid? CompanyId { get; } = Guid.NewGuid();
        public bool IsInRole(string role) => string.Equals(Role, role, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly TestCurrentUser Hr = new() { Role = "HrManager", EmployeeId = null };

    private static (HrmsDbContext Db, UnitOfWork Uow, Employee Emp) Setup(Action<Employee>? change = null)
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var emp = Seed(db, change);
        return (db, new UnitOfWork(db), emp);
    }

    private static Employee Seed(HrmsDbContext db, Action<Employee>? change = null)
    {
        var dept = new Department { Name = "Ops", Code = "OPS" };
        var emp = new Employee
        {
            FirstName = "Asha",
            LastName = "Rao",
            EmployeeCode = "EMP-1",
            Email = "asha@co.test",
            Department = dept,
            DepartmentId = dept.Id,
            Status = EmploymentStatus.Active,
            JoinDate = new DateOnly(2025, 1, 1),
            BasicSalary = 22000m,
            HousingAllowance = 2000m,
            TransportAllowance = 200m,
            AccountNumber = "123",
            IfscCode = "HDFC0001",
            JobTitle = "Clerk",
        };
        change?.Invoke(emp);
        db.AddRange(dept, emp, new CompanySettings { CompanyName = "Co", TimeZone = "UTC", WorkingDaysPerWeek = 5m });
        db.SaveChanges();
        return emp;
    }

    private static async Task<Payslip> RunAsync(HrmsDbContext db, UnitOfWork uow, RunPayrollRequest? request = null)
    {
        await new PayrollService(uow).RunPayrollAsync(request ?? new RunPayrollRequest(Month, Year));
        return await db.Payslips.SingleAsync();
    }

    private static void AssertAddsUp(Payslip p) => Assert.Equal(p.NetPay, p.BasicSalary + p.Allowances - p.Deductions);

    private static LeaveType AddLeave(HrmsDbContext db, Employee emp, bool paid, int from, int to, string reason = "x", bool half = false)
    {
        var type = new LeaveType { Name = $"T{Guid.NewGuid():N}", IsPaid = paid, MaxDaysPerYear = 20, Color = "#000" };
        db.Add(type);
        db.Add(new LeaveRequest
        {
            EmployeeId = emp.Id, LeaveTypeId = type.Id, FromDate = new DateOnly(Year, Month, from), ToDate = new DateOnly(Year, Month, to),
            Days = half ? 0.5m : to - from + 1, IsHalfDay = half, Reason = reason, Status = LeaveStatus.Approved,
        });
        db.SaveChanges();
        return type;
    }

    [Fact]
    public async Task F03_PayslipIncludesAllowances_AndAddsUp()
    {
        var (db, uow, emp) = Setup();
        var slip = await RunAsync(db, uow, new RunPayrollRequest(Month, Year, Overrides:
            [new RunPayrollEmployeeOverrideRequest(emp.Id, 22000m, 0m, Bonus: 500m, ExtraDeductions: 100m)]));

        Assert.Equal(2700m, slip.Allowances);
        Assert.Equal(24600m, slip.NetPay);
        AssertAddsUp(slip);
        var run = await db.PayrollRuns.SingleAsync();
        Assert.Equal(run.TotalNet, run.TotalGross - run.TotalDeductions);
    }

    [Theory]
    [InlineData(0, 750)]      // untouched row: the group's fixed amount stays
    [InlineData(10, 2420)]    // typed percentage replaces it: 10% of 24,200
    public async Task F04_FixedAmountRuleSurvivesTheRunScreen(int percent, int expected)
    {
        var (db, uow, emp) = Setup();
        await new PayrollService(uow).CreateGroupAsync(new SavePayrollGroupRequest(
            "Fixed", "FIX", null, EmployeeIds: [emp.Id], DeductionType: "Amount", DeductionAmount: 750m));
        var slip = await RunAsync(db, uow, new RunPayrollRequest(Month, Year, Overrides:
            [new RunPayrollEmployeeOverrideRequest(emp.Id, 22000m, percent)]));

        Assert.Equal(expected, slip.Deductions);
        AssertAddsUp(slip);
    }

    [Theory]
    [InlineData("Mon-Sat", null, 26)]   // works Saturdays although the company works 5 days
    [InlineData("Mon-Sat", "3", 25)]    // ... with the 3rd Saturday off
    [InlineData("Mon-Fri", null, 22)]
    public async Task C03_PayrollUsesTheShiftsOwnDaysOff(string workingDays, string? monthlyWeeks, int expectedDays)
    {
        var (db, uow, emp) = Setup();
        var shift = new Shift
        {
            Name = "S", StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(18, 0), DailyHours = 8, WorkingDays = workingDays,
            MonthlyWeekOffDay = monthlyWeeks is null ? null : 6, MonthlyWeekOffWeeks = monthlyWeeks,
        };
        db.Add(shift);
        emp.ShiftId = shift.Id;
        await db.SaveChangesAsync();
        AddLeave(db, emp, paid: false, from: 21, to: 21); // the 3rd Saturday

        var slip = await RunAsync(db, uow);

        Assert.Equal(expectedDays, slip.WorkingDays);
        Assert.Equal(expectedDays == 26 ? 1m : 0m, slip.UnpaidDays);
        AssertAddsUp(slip);
        var shown = (await new PayrollService(uow).GetPayslipsForRunAsync(slip.PayrollRunId)).Single();
        Assert.Equal(31 - expectedDays, shown.WeeklyOffDays);
    }

    [Fact]
    public async Task F05_MidMonthJoinerIsPaidForDaysEmployed_LaterJoinerIsNotPaid()
    {
        // 17-31 March = 11 of 22 working days.
        var (db, uow, emp) = Setup(e => e.JoinDate = new DateOnly(Year, Month, 17));
        db.Add(new Employee { FirstName = "Later", LastName = "Joiner", EmployeeCode = "EMP-2", Email = "l@co.test", JobTitle = "x", DepartmentId = emp.DepartmentId, JoinDate = new DateOnly(Year, Month + 1, 1), BasicSalary = 9000m });
        await db.SaveChangesAsync();

        var slip = await RunAsync(db, uow);
        Assert.Equal(emp.Id, slip.EmployeeId);
        Assert.Equal(11000m, slip.BasicSalary);
        Assert.Equal(1100m, slip.Allowances);
        AssertAddsUp(slip);
    }

    [Theory]
    [InlineData(false, 11000)]
    [InlineData(true, null)]    // final settlement done: not paid a second time
    public async Task F05_LeaverIsPaidUpToTheLastWorkingDay(bool settled, int? expectedBasic)
    {
        var (db, uow, emp) = Setup(e => e.Status = EmploymentStatus.Offboarding);
        db.Add(new OffboardingRecord { EmployeeId = emp.Id, ResignationDate = new DateOnly(Year, 2, 1), FinalWorkingDate = new DateOnly(Year, Month, 16), Reason = "x", FinalSettlementProcessed = settled });
        await db.SaveChangesAsync();

        var preview = await new PayrollService(uow).GetRunPreviewAsync(Month, Year);
        if (expectedBasic is null) { Assert.Empty(preview.Rows); return; }
        Assert.Equal(expectedBasic.Value, (await RunAsync(db, uow)).BasicSalary);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 20)]
    public async Task F06_AbsenceIsDeducted_UnrecordedDaysOnlyWhenChosen(bool deductUnrecorded, int days)
    {
        var (db, uow, emp) = Setup();
        db.AddRange(
            new AttendanceRecord { EmployeeId = emp.Id, Date = new DateOnly(Year, Month, 2), Status = AttendanceStatus.Absent },
            new AttendanceRecord { EmployeeId = emp.Id, Date = new DateOnly(Year, Month, 3), Status = AttendanceStatus.Present },
            new AttendanceRecord { EmployeeId = emp.Id, Date = new DateOnly(Year, Month, 4), Status = AttendanceStatus.Present },
            new AttendanceRecord { EmployeeId = emp.Id, Date = new DateOnly(Year, Month, 7), Status = AttendanceStatus.Absent }); // Saturday
        await db.SaveChangesAsync();

        var row = Assert.Single((await new PayrollService(uow).GetRunPreviewAsync(Month, Year, 0m, default, deductUnrecorded)).Rows);
        Assert.Equal(19m, row.NoRecordDays);
        Assert.Equal(days * 1000m, row.UnpaidDeduction);

        var slip = await RunAsync(db, uow, new RunPayrollRequest(Month, Year, DeductUnrecordedDays: deductUnrecorded));
        Assert.Equal(row.NetSalary, slip.NetPay);
        Assert.Equal(days, slip.UnpaidDays);
        AssertAddsUp(slip);
    }

    [Fact]
    public async Task F10_WeekendsInsideUnpaidLeaveAreNotDeducted_AndHalfDaysCountHalf()
    {
        var (db, uow, emp) = Setup();
        AddLeave(db, emp, paid: false, 5, 10);              // Thu..Tue = 4 working days
        AddLeave(db, emp, paid: false, 12, 12, half: true);
        var slip = await RunAsync(db, uow);
        Assert.Equal(4.5m, slip.UnpaidDays);
        Assert.Equal(4500m, slip.Deductions);
        Assert.Equal(4.5m, Assert.Single(await new PayrollService(uow).GetPayslipsForRunAsync(slip.PayrollRunId)).UnpaidDays);
    }

    [Fact]
    public async Task F11_TheWordUnpaidInAReasonDoesNotCostAnything()
    {
        var (db, uow, emp) = Setup();
        AddLeave(db, emp, paid: true, 3, 4, "Need to sort out an unpaid bill");
        var slip = await RunAsync(db, uow);
        Assert.Equal(0m, slip.Deductions);
        Assert.Equal(2m, slip.PaidLeaveDays);
    }

    [Fact]
    public async Task Payslip_NeverGoesNegative_AndStillAddsUp()
    {
        var (db, uow, emp) = Setup();
        var slip = await RunAsync(db, uow, new RunPayrollRequest(Month, Year, Overrides:
            [new RunPayrollEmployeeOverrideRequest(emp.Id, 1000m, 0m, ExtraDeductions: 99999m)]));
        Assert.Equal(0m, slip.NetPay);
        AssertAddsUp(slip);
    }

    [Fact]
    public async Task F09_F12_F13_LeaveRules()
    {
        var (db, uow, emp) = Setup();
        var type = new LeaveType { Name = "Casual", IsPaid = true, MaxDaysPerYear = 10, Color = "#000" };
        db.Add(type);
        await db.SaveChangesAsync();
        var self = new LeaveService(uow, new TestCurrentUser { Role = "Employee", EmployeeId = emp.Id });
        var monday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(14);
        while (monday.DayOfWeek != DayOfWeek.Monday || monday.AddDays(8).Year != monday.Year) monday = monday.AddDays(1);
        CreateLeaveRequest Req(DateOnly from, DateOnly to, bool half = false, string? session = "FirstHalf") => new(emp.Id, type.Id, from, to, "Trip", half, half ? session : null);

        // Friday to Monday is two working days, not four.
        var first = await self.CreateAsync(Req(monday.AddDays(4), monday.AddDays(7)));
        Assert.Equal(2m, first.Days);
        await Assert.ThrowsAsync<ConflictException>(() => self.CreateAsync(Req(monday.AddDays(7), monday.AddDays(8))));

        var half = await self.CreateAsync(Req(monday, monday, half: true));
        Assert.Equal(0.5m, half.Days);
        await self.CreateAsync(Req(monday, monday, half: true, session: "SecondHalf"));
        await Assert.ThrowsAsync<ConflictException>(() => self.CreateAsync(Req(monday, monday, half: true)));
        await Assert.ThrowsAsync<ValidationException>(() => self.CreateAsync(Req(monday.AddDays(1), monday.AddDays(2), half: true)));

        await Assert.ThrowsAsync<ValidationException>(() => self.CreateAsync(Req(monday.AddDays(5), monday.AddDays(6))));
        await Assert.ThrowsAsync<ValidationException>(() => self.CreateAsync(Req(monday.AddYears(-1), monday.AddYears(-1))));
        await Assert.ThrowsAsync<ValidationException>(() => new LeaveService(uow, Hr).CreateAsync(Req(new DateOnly(2024, 12, 2), new DateOnly(2024, 12, 2))));

        // Old data can hold two pending requests for one day: only one of them can be approved.
        var clash = new LeaveRequest { EmployeeId = emp.Id, LeaveTypeId = type.Id, FromDate = monday.AddDays(4), ToDate = monday.AddDays(4), Days = 1, Reason = "dup" };
        db.Add(clash);
        await db.SaveChangesAsync();
        var hr = new LeaveService(uow, Hr);
        await hr.DecideAsync(first.Id, true, null);
        await Assert.ThrowsAsync<ConflictException>(() => hr.DecideAsync(clash.Id, true, null));
    }

    [Fact]
    public async Task F08_TwoApprovedLeavesOnOneDay_DoNotBreakTheDashboards()
    {
        var (db, uow, emp) = Setup();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var type = new LeaveType { Name = "Casual", IsPaid = true, MaxDaysPerYear = 10, Color = "#000" };
        db.Add(type);
        for (var i = 0; i < 2; i++)
        {
            db.Add(new LeaveRequest { EmployeeId = emp.Id, LeaveTypeId = type.Id, FromDate = today, ToDate = today, Days = 1, Reason = "x", Status = LeaveStatus.Approved });
        }
        await db.SaveChangesAsync();

        Assert.Equal(1, (await new DashboardService(uow).GetTemplateDataAsync(emp.Id)).TodayAttendance.OnLeaveCount);
        Assert.Equal(1, (await new AttendanceService(uow, Hr).GetTodayOverviewAsync()).OnLeaveCount);
        await new AttendanceService(uow, Hr).CloseoutDailyAttendanceAsync(today);
    }

    [Fact]
    public async Task F14_F15_AttendanceDatesMustMakeSense()
    {
        var (_, uow, emp) = Setup(e => e.JoinDate = new DateOnly(Year, Month, 10));
        var service = new AttendanceService(uow, Hr);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        CreateRegularizationRequest Reg(DateOnly date, int from, int to) => new(emp.Id, date, new TimeOnly(from, 0), new TimeOnly(to, 0), "fix");

        await Assert.ThrowsAsync<ValidationException>(() => service.CreateRegularizationAsync(Reg(today.AddDays(2), 9, 18)));
        await Assert.ThrowsAsync<ValidationException>(() => service.CreateRegularizationAsync(Reg(new DateOnly(Year, Month, 12), 18, 9)));
        await Assert.ThrowsAsync<ValidationException>(() => service.CreateRegularizationAsync(Reg(new DateOnly(Year, Month, 9), 9, 18)));
        Assert.Equal("Approved", (await service.CreateRegularizationAsync(Reg(new DateOnly(Year, Month, 12), 22, 7))).Status);

        await Assert.ThrowsAsync<ValidationException>(() => service.RecordManualAttendanceAsync(
            new CreateManualAttendanceRequest(emp.Id, new DateOnly(Year, Month, 9), null, null, "Absent", "x")));
    }

    [Fact]
    public async Task F19_ErpSyncDoesNotClaimSuccess()
    {
        var (db, uow, _) = Setup();
        db.Add(new ErpIntegration { Name = "SAP", Description = "x", Status = ErpStatus.Error, IconKey = "x", LastSyncLabel = "never" });
        await db.SaveChangesAsync();
        await new ErpService(uow).SyncAsync();
        var log = await db.ErpSyncLogs.SingleAsync();
        Assert.False(log.Success);
        Assert.Equal(0, log.RecordsSynced);
        Assert.Equal(ErpStatus.Error, (await db.ErpIntegrations.SingleAsync()).Status);
    }

    [Theory]
    [InlineData(13, 0, false)]
    [InlineData(13, 20, true)]
    public void F20_LatenessUsesTheEmployeesOwnShift(int hour, int minute, bool late)
    {
        var shift = new Shift { Name = "Afternoon", StartTime = new TimeOnly(13, 0), EndTime = new TimeOnly(22, 0), LateGraceMinutes = 10 };
        Assert.Equal(late, AttendanceService.IsLateArrival(shift, new TimeOnly(hour, minute)));
    }

    [Fact]
    public async Task U09_HeadcountIncludesPeopleWhoAreOffToday()
    {
        var (_, uow, _) = Setup();
        var saturday = new DateOnly(Year, Month, 7);
        var overview = await new AttendanceService(uow, Hr).GetTodayOverviewAsync(saturday);
        Assert.Equal(1, overview.TotalEmployees);
        Assert.Empty(overview.Absent);
        Assert.Equal(1, (await new DashboardService(uow).GetTemplateDataAsync(null)).TodayAttendance.TotalEmployees);
    }

    [Fact]
    public async Task U09_DashboardAndAttendancePageAgreeOnAbsences()
    {
        var (_, uow, emp) = Setup();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var muster = await new AttendanceService(uow, Hr).GetMusterAsync(emp.Id, today.Year, today.Month);
        var dashboard = await new DashboardService(uow).GetMyDashboardAsync(emp.Id);
        Assert.Equal(muster.Count(d => d.Status == "Absent"), dashboard.AttendanceSummary.Absent);
    }

    [Theory]
    [InlineData(EmploymentStatus.Active, 0, true)]
    [InlineData(EmploymentStatus.OnLeave, 0, true)]
    [InlineData(EmploymentStatus.Offboarding, 0, true)]
    [InlineData(EmploymentStatus.Offboarding, -1, false)]
    [InlineData(EmploymentStatus.Left, 0, false)]
    [InlineData(EmploymentStatus.Inactive, 0, false)]
    [InlineData(EmploymentStatus.Terminated, 0, false)]
    [InlineData(EmploymentStatus.Resigned, 0, false)]
    public void LoginStaysOnAcrossRestarts_ForEveryoneStillEmployed(EmploymentStatus status, int lastDayOffset, bool expected)
    {
        var today = new DateOnly(2026, 6, 1);
        var exits = status is EmploymentStatus.Offboarding ? new[] { new OffboardingRecord { FinalWorkingDate = today.AddDays(lastDayOffset) } } : [];
        Assert.Equal(expected, EmployeeAccess.MaySignIn(status, exits, today));
    }

    private static float[] Face(int axis, float drift = 0f)
    {
        var v = new float[128];
        for (var i = 0; i < v.Length; i++) v[i] = 0.01f * (i % 7) - 0.03f;
        v[axis] = 1f;
        v[(axis + 1) % 128] += drift;
        return v;
    }

    private static AttendanceService VerifiedPunches(UnitOfWork uow, ICurrentUser user) => new(uow, user, null,
        Microsoft.Extensions.Options.Options.Create(new FaceRecognitionOptions { EnforceOnPunch = true }));

    [Fact]
    public async Task SelfPunch_NeedsTheirOwnFaceAndTheOfficeLocation()
    {
        var (db, uow, emp) = Setup(e => e.FaceDescriptor = FaceBiometricMatcher.SerializeDescriptor(Face(3)));
        var office = await db.CompanySettings.SingleAsync();
        (office.OfficeLatitude, office.OfficeLongitude, office.OfficeRadiusMeters) = (21.2387, 72.8897, 100);
        await db.SaveChangesAsync();
        var svc = VerifiedPunches(uow, new TestCurrentUser { Role = "Employee", EmployeeId = emp.Id });
        Task<EmployeePunchDto> Punch(float[]? face, double? lat, double? lon) =>
            svc.RecordPunchAsync(new CreatePunchRequest(null, "ClockIn", null, "Web Dashboard", FaceDescriptor: face, Latitude: lat, Longitude: lon));

        await Assert.ThrowsAsync<ValidationException>(() => Punch(null, 21.2387, 72.8897));         // no scan
        await Assert.ThrowsAsync<ValidationException>(() => Punch(Face(40), 21.2387, 72.8897));     // someone else
        await Assert.ThrowsAsync<ValidationException>(() => Punch(Face(3), null, null));            // location refused
        await Assert.ThrowsAsync<ValidationException>(() => Punch(Face(3), 21.30, 72.8897));        // kilometres away
        Assert.Empty(db.EmployeePunches);

        await Punch(Face(3, drift: 0.1f), 21.2387, 72.8897);
        var saved = await db.EmployeePunches.SingleAsync();
        Assert.Equal("Face & Location Verified", saved.VerificationStatus);
        Assert.Equal(0, saved.DistanceMeters);
    }

    [Fact]
    public async Task KioskPunch_IgnoresTheClaimedScore_AndChecksTheFace()
    {
        var (db, uow, emp) = Setup(e => e.FaceDescriptor = FaceBiometricMatcher.SerializeDescriptor(Face(3)));
        var svc = VerifiedPunches(uow, Hr);
        FacePunchRequest Scan(float[]? face) => new(emp.EmployeeCode, null, "ClockIn", 0.99, "Office Kiosk Terminal", null, FaceDescriptor: face);
        await Assert.ThrowsAsync<ValidationException>(() => svc.ProcessFacePunchAsync(Scan(null)));
        await Assert.ThrowsAsync<ValidationException>(() => svc.ProcessFacePunchAsync(Scan(Face(40))));
        Assert.Empty(db.EmployeePunches);
        Assert.True((await svc.ProcessFacePunchAsync(Scan(Face(3)))).Success);
    }

    [Fact]
    public async Task OnlyHrCanReplaceARegisteredFace()
    {
        var (db, uow, emp) = Setup(e => e.FaceDescriptor = null);
        var self = VerifiedPunches(uow, new TestCurrentUser { Role = "Employee", EmployeeId = emp.Id });
        EnrollFaceRequest New(int axis) => new(FaceBiometricMatcher.SerializeDescriptor(Face(axis)), null);
        Assert.True(await self.EnrollFaceAsync(emp.Id, New(3)));
        await Assert.ThrowsAsync<ForbiddenException>(() => self.EnrollFaceAsync(emp.Id, New(40)));
        await Assert.ThrowsAsync<ForbiddenException>(() => self.RemoveFaceAsync(emp.Id));
        Assert.True(await VerifiedPunches(uow, Hr).EnrollFaceAsync(emp.Id, New(40)));
    }

    private sealed class LocalDbFactory : ITenantConnectionFactory
    {
        public string BuildTenant(string db) => $@"Server=(localdb)\MSSQLLocalDB;Database={db};Integrated Security=True;TrustServerCertificate=True;";
        public string BuildProvisioning(string db) => BuildTenant(db);
        public string BuildDefault() => throw new NotSupportedException();
    }

    [Fact]
    public async Task DashboardChart_DoesNotMarkDaysOffAsMissing()
    {
        // Joined Mon 2 March; Mon-Sat shift; holiday on the 10th; leave on the 12th; worked Saturday the 14th.
        var (db, uow, emp) = Setup(e =>
        {
            e.JoinDate = new DateOnly(Year, Month, 3);
            e.Shift = new Shift { Name = "Six day", StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(18, 0), DailyHours = 9, WorkingDays = "Mon - Sat" };
        });
        AddLeave(db, emp, paid: true, 12, 12);
        db.Add(new Holiday { Name = "Festival", Date = new DateOnly(Year, Month, 10) });
        db.Add(new AttendanceRecord { EmployeeId = emp.Id, Date = new DateOnly(Year, Month, 14), Status = AttendanceStatus.Present, WorkHours = 8 });
        await db.SaveChangesAsync();

        var days = await new DashboardService(uow).GetAttendanceTrendAsync(Year, Month, emp.Id);
        AttendanceTrendPointDto Day(int d) => days[d - 1];

        foreach (var off in new[] { 2, 8, 10, 12 })
        {
            Assert.Equal(0m, Day(off).MissingHours);
        }
        Assert.True(Day(7).MissingHours > 0);      // a Saturday they should have worked
        Assert.True(Day(14).BeforeBreakHours > 0); // a Saturday they did work
        Assert.True(Day(11).MissingHours > 0);
    }

    [Theory]
    [InlineData("Casual Leave", 38)] // no annual type: every paid type counts (20 + 20 - 2)
    [InlineData("Annual Leave", 18)] // with one, only that type counts
    public async Task LeaveReport_ShowsABalance_WithoutAnAnnualLeaveType(string typeName, int expected)
    {
        var (db, uow, emp) = Setup();
        AddLeave(db, emp, paid: true, 3, 4).Name = typeName;
        AddLeave(db, emp, paid: false, 5, 5);
        db.Add(new LeaveType { Name = "Sick Leave", IsPaid = true, MaxDaysPerYear = 20, Color = "#000" });
        await db.SaveChangesAsync();
        Assert.Equal(expected, (await new ReportService(uow).LeaveAsync(default, Year)).Single().Balance);
    }

    [Fact]
    public async Task Dashboard_CountsPeopleOnLongLeave_LikeTheAttendancePage()
    {
        var (_, uow, _) = Setup(e => e.Status = EmploymentStatus.OnLeave);
        var today = (await new DashboardService(uow).GetTemplateDataAsync(null)).TodayAttendance;
        Assert.Equal(1, today.OnLeaveCount);
        Assert.Equal(0, today.AbsentCount);
    }

    [Fact]
    public async Task NoticePeriod_AccessLastsUntilTheFinalWorkingDay()
    {
        var name = $"Hrms_FuncTest_{Guid.NewGuid():N}";
        var factory = new LocalDbFactory();
        var tenants = new TenantDatabaseService(factory, NullLogger<TenantDatabaseService>.Instance);
        await using var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>().UseSqlServer(factory.BuildTenant(name)).Options);
        try
        {
            await tenants.ProvisionSchemaAsync(name);
            await tenants.BootstrapAsync(name, new TenantBootstrap("Co", "admin@co.test", "Ad Min", "hash"));
            var emp = new Employee
            {
                FirstName = "Asha", LastName = "Rao", EmployeeCode = "EMP-1", Email = "asha@co.test", JobTitle = "Clerk",
                DepartmentId = (await db.Departments.FirstAsync()).Id, Status = EmploymentStatus.Active, JoinDate = new DateOnly(2025, 1, 1),
            };
            db.AddRange(emp, new User
            {
                Email = emp.Email, NormalizedEmail = "ASHA@CO.TEST", FullName = "Asha Rao", PasswordHash = "hash", IsActive = true,
                EmployeeId = emp.Id, RoleId = (await db.Roles.FirstAsync(r => r.Code == "Employee")).Id,
            });
            await db.SaveChangesAsync();

            var uow = new UnitOfWork(db);
            var offboarding = new OffboardingService(uow, Hr);
            var attendance = new AttendanceService(uow, Hr);
            var today = await EmployeeAccess.CompanyTodayAsync(uow);
            async Task<bool> CanSignIn()
            {
                var user = (await tenants.FindUserByEmailAsync(name, emp.Email))!;
                var blocked = await EmployeeAccess.IsBlockedAsync(uow, await db.Employees.AsNoTracking().SingleAsync());
                Assert.Equal(user.IsOffboarded, blocked); // sign-in and the per-request check must agree
                return user.IsActive && !user.IsOffboarded;
            }
            async Task<int> Tracked() => (await attendance.GetTodayOverviewAsync(today)).TotalEmployees;

            var record = await offboarding.InitiateAsync(new InitiateOffboardingRequest(emp.Id, today, today, "Resignation", null, null, null));
            Assert.True(await CanSignIn()); // the final day itself still counts
            Assert.Equal(1, await Tracked());

            Task Save(DateOnly lastDay, bool revoked, string? status = null) => offboarding.UpdateAsync(record.Id, new UpdateOffboardingRequest(
                lastDay, "Resignation", null, null, CompanyAssetsReturned: false, AccessRevoked: revoked, FinalSettlementProcessed: false, Remarks: null, Status: status));

            await Save(today.AddDays(10), revoked: true);
            Assert.False(await CanSignIn());
            await Save(today.AddDays(10), revoked: false);
            Assert.True(await CanSignIn());

            // The day passes with nobody touching anything: only the date decides.
            await db.OffboardingRecords.ExecuteUpdateAsync(s => s.SetProperty(o => o.FinalWorkingDate, today.AddDays(-1)));
            db.ChangeTracker.Clear();
            Assert.False(await CanSignIn());
            Assert.Equal(0, await Tracked());

            await Save(today.AddDays(5), revoked: true, "Cancelled");
            Assert.True(await CanSignIn());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task NewCompany_EmployeesCanUseSelfService_AndLeaveTypesExist_WithoutARestart()
    {
        var name = $"Hrms_FuncTest_{Guid.NewGuid():N}";
        var factory = new LocalDbFactory();
        var tenants = new TenantDatabaseService(factory, NullLogger<TenantDatabaseService>.Instance);
        await using var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>().UseSqlServer(factory.BuildTenant(name)).Options);
        try
        {
            await tenants.ProvisionSchemaAsync(name);
            var bootstrap = new TenantBootstrap("Co", "admin@co.test", "Ad Min", "hash");
            await tenants.BootstrapAsync(name, bootstrap);
            await tenants.BootstrapAsync(name, bootstrap); // a provisioning retry must not duplicate anything

            var access = await db.RoleNavigations.Where(p => p.Role!.Code == "Employee")
                .Select(p => new { p.NavigationItem!.Code, p.IsFull, p.IsView, p.IsCreate, p.IsDelete }).ToListAsync();
            Assert.Equal(["ATTD", "DASH", "LEAV", "PAYS", "PROF"], access.Select(p => p.Code).Order());
            Assert.All(access, p => Assert.True(p.IsView && !p.IsFull && !p.IsDelete));
            Assert.Equal(["ATTD", "LEAV"], access.Where(p => p.IsCreate).Select(p => p.Code).Order());

            Assert.Equal(["Casual Leave", "Sick Leave", "Unpaid Leave"], (await db.LeaveTypes.Select(t => t.Name).ToListAsync()).Order());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>F1, F2, F7 and F16 only show up on a real SQL Server database, so this creates one and drops it again.</summary>
    [Fact]
    public async Task F01_F07_F16_NewCompanyDatabaseIsComplete_AndPayrollCanBeReopenedAndRerun()
    {
        var name = $"Hrms_FuncTest_{Guid.NewGuid():N}";
        var factory = new LocalDbFactory();
        var tenants = new TenantDatabaseService(factory, NullLogger<TenantDatabaseService>.Instance);
        HrmsDbContext Open() => new(new DbContextOptionsBuilder<HrmsDbContext>().UseSqlServer(factory.BuildTenant(name)).Options);
        try
        {
            await tenants.ProvisionSchemaAsync(name);

            await using (var db = Open())
            {
                var actual = (await db.Database.SqlQueryRaw<string>("SELECT TABLE_NAME + '.' + COLUMN_NAME AS Value FROM INFORMATION_SCHEMA.COLUMNS").ToListAsync())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = db.Model.GetEntityTypes()
                    // The schema script removes the old ShiftAssignments table on purpose; nothing reads it.
                    .Where(t => t.GetTableName() is not null and not "ShiftAssignments")
                    .SelectMany(t => t.GetProperties().Select(p =>
                        $"{t.GetTableName()}.{p.GetColumnName(StoreObjectIdentifier.Table(t.GetTableName()!, t.GetSchema()))}"))
                    .Where(c => !actual.Contains(c))
                    .ToList();
                Assert.Empty(missing);
                // Running the script again (as every start does) must change nothing and not fail.
                await db.Database.ExecuteSqlRawAsync(TenantSchema.Sql);

                var emp = Seed(db);
                db.Add(new Employee { FirstName = "Second", LastName = "Person", EmployeeCode = "EMP-2", Email = "s@co.test", JobTitle = "x", DepartmentId = emp.DepartmentId, JoinDate = new DateOnly(2025, 1, 1), BasicSalary = 9000m, AccountNumber = "1", IfscCode = "X" });
                await db.SaveChangesAsync();
            }

            Guid runId;
            await using (var db = Open()) runId = (await new PayrollService(new UnitOfWork(db)).RunPayrollAsync(new RunPayrollRequest(Month, Year))).Id;
            await using (var db = Open())
            {
                var reopened = await new PayrollService(new UnitOfWork(db)).ReopenRunAsync(runId, "Wrong bonus");
                Assert.Equal("Draft", reopened.Status);
            }
            await using (var db = Open())
            {
                var rerun = await new PayrollService(new UnitOfWork(db)).RunPayrollAsync(new RunPayrollRequest(Month, Year));
                Assert.Equal(runId, rerun.Id);
                Assert.Equal("Processed", rerun.Status);
            }
            await using (var db = Open())
            {
                Assert.Equal(2, await db.Payslips.CountAsync());
                Assert.Contains("Wrong bonus", (await db.PayrollRuns.SingleAsync()).ReopenAuditLog);

                // The database refuses a second run for the month; the API turns this exact error into "409 already exists".
                db.Add(new PayrollRun { Month = Month, Year = Year });
                var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.True(error.InnerException is SqlException { Number: 2601 or 2627 });
            }
        }
        finally
        {
            await using var db = Open();
            await db.Database.EnsureDeletedAsync();
        }
    }
}
