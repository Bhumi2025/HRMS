using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Hrms.Tests;

public sealed class CoreModulesFeatureTests
{
    private sealed class TestCurrentUser : ICurrentUser
    {
        public bool IsAuthenticated { get; set; } = true;
        public Guid? UserId { get; set; } = Guid.NewGuid();
        public string? Email { get; set; } = "hr@company.test";
        public string? Role { get; set; } = "CompanyAdmin";
        public Guid? EmployeeId { get; set; }
        public Guid? CompanyId { get; set; } = Guid.NewGuid();
        public bool IsInRole(string role) => string.Equals(Role, role, StringComparison.OrdinalIgnoreCase);
    }

    private static (HrmsDbContext db, UnitOfWork uow, Department dept, Employee emp) SetupTenantDb(decimal workingDaysPerWeek = 5.0m)
    {
        var options = new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var db = new HrmsDbContext(options);

        var dept = new Department { Name = "Engineering", Code = "ENG" };
        db.Departments.Add(dept);
        db.Roles.AddRange(
            new Role { Name = "Employee", Code = "Employee" },
            new Role { Name = "HR Manager", Code = "HrManager" });

        var emp = new Employee
        {
            FirstName = "Priya",
            LastName = "Nair",
            EmployeeCode = "EMP-2001",
            Email = "priya.nair@company.test",
            DepartmentId = dept.Id,
            Department = dept,
            Status = EmploymentStatus.Active,
            JoinDate = new DateOnly(2025, 1, 15),
            BasicSalary = 6000m,
            Currency = "INR",
            JobTitle = "Software Engineer",
        };
        db.Employees.Add(emp);

        db.CompanySettings.Add(new CompanySettings
        {
            CompanyName = "Test HRMS Corp",
            TimeZone = "UTC",
            WorkingDaysPerWeek = workingDaysPerWeek,
        });

        db.SaveChanges();
        return (db, new UnitOfWork(db), dept, emp);
    }

    private static IOptions<JwtOptions> MakeJwtOptions() =>
        Options.Create(new JwtOptions
        {
            Issuer = "Hrms.Api",
            Audience = "Hrms.Client",
            Key = "unit-test-only-signing-key-0123456789-abcdefghijklmnop",
            ExpiryMinutes = 480,
        });

    private static IOptions<AppOptions> MakeAppOptions() =>
        Options.Create(new AppOptions
        {
            FrontendBaseUrl = "http://localhost:4200",
            InvitationExpiryHours = 72,
        });

    [Fact]
    public async Task DesignationAndHolidayAssignment_ValidatesDuplicatesAndBlankNames()
    {
        var (_, uow, dept, _) = SetupTenantDb();
        var org = new OrganizationService(uow);

        await Assert.ThrowsAsync<ValidationException>(() =>
            org.CreateDesignationAsync(new SaveDesignationRequest("   ", null, dept.Id, null)));

        var created = await org.CreateDesignationAsync(new SaveDesignationRequest("Tech Lead", "L4", dept.Id, "Leads squad"));
        Assert.Equal("Tech Lead", created.Name);

        await Assert.ThrowsAsync<ConflictException>(() =>
            org.CreateDesignationAsync(new SaveDesignationRequest("tech lead", "L4", dept.Id, null)));

        var tmpl = await org.CreateHolidayTemplateAsync(new SaveHolidayTemplateRequest("Regional Holidays", "West India", false));
        var assign1 = await org.CreateHolidayTemplateAssignmentAsync(new SaveHolidayTemplateAssignmentRequest(tmpl.Id, dept.Id, null, null));
        Assert.Equal(tmpl.Id, assign1.HolidayTemplateId);

        await Assert.ThrowsAsync<ConflictException>(() =>
            org.CreateHolidayTemplateAssignmentAsync(new SaveHolidayTemplateAssignmentRequest(tmpl.Id, dept.Id, null, null)));

        // Holiday multi-day range creation & validation
        await Assert.ThrowsAsync<ValidationException>(() =>
            org.CreateHolidayAsync(new SaveHolidayRequest(
                "Bad Range", new DateOnly(2026, 11, 10), Description: "Invalid", EndDate: new DateOnly(2026, 11, 8))));

        var ranged = await org.CreateHolidayAsync(new SaveHolidayRequest(
            "Diwali Break", new DateOnly(2026, 11, 8), Description: "3-day festival", EndDate: new DateOnly(2026, 11, 10)));
        Assert.Equal(new DateOnly(2026, 11, 10), ranged.EndDate);
        Assert.Contains("3 days", ranged.DayLabel);
    }

    [Fact]
    public async Task EmployeeOnboarding_ValidatesNamesAndEmails_AndExposesFallbackLinkOnSmtpFailure()
    {
        var (_, uow, dept, _) = SetupTenantDb();
        var sender = new FakeEmailSender { Fail = true };
        var service = new EmployeeService(
            uow,
            new TestCurrentUser(),
            new FakePasswordHasher(),
            sender,
            new StubTenantContext(),
            null,
            new JwtTokenService(MakeJwtOptions()),
            MakeAppOptions());

        // Digits / special symbols rejected in First/Last name
        await Assert.ThrowsAsync<ValidationException>(() => service.CreateAsync(new CreateEmployeeRequest(
            null, "John123", null, "Doe", "john@company.test", "+91 98765 43210",
            dept.Id, null, null, null, null, "Developer", null, EmploymentType.FullTime,
            new DateOnly(2026, 2, 1), 4000m, 0, 0, 0, 0, "INR", SendWelcomeEmail: true)));

        // Double dots in email rejected
        await Assert.ThrowsAsync<ValidationException>(() => service.CreateAsync(new CreateEmployeeRequest(
            null, "Rohan", null, "Mehta", "rohan..mehta@company.test", "+91 98765 43210",
            dept.Id, null, null, null, null, "Developer", null, EmploymentType.FullTime,
            new DateOnly(2026, 2, 1), 4000m, 0, 0, 0, 0, "INR", SendWelcomeEmail: true)));

        // On SMTP failure, WelcomeEmailSent == false & SetPasswordUrl is returned for HR fallback
        var created = await service.CreateAsync(new CreateEmployeeRequest(
            null, "Rohan", null, "Mehta", "rohan.mehta@company.test", "+91 98765 43210",
            dept.Id, null, null, null, null, "Developer", null, EmploymentType.FullTime,
            new DateOnly(2026, 2, 1), 4000m, 0, 0, 0, 0, "INR", SendWelcomeEmail: true));

        Assert.False(created.WelcomeEmailSent);
        Assert.Contains("http://localhost:4200/set-password?token=", created.SetPasswordUrl);

        // Resend succeeds when SMTP recovers
        sender.Fail = false;
        var resend = await service.ResendWelcomeEmailAsync(created.Id);
        Assert.True(resend.Sent);
    }

    [Fact]
    public async Task LeaveService_AdjustsBalanceAndClampsCrossYearRequests()
    {
        var (db, uow, _, emp) = SetupTenantDb();
        var user = new TestCurrentUser { EmployeeId = emp.Id, Role = "CompanyAdmin" };
        var leaveSvc = new LeaveService(uow, user);

        var lt = await leaveSvc.CreateLeaveTypeAsync(new SaveLeaveTypeRequest("Annual Leave", 12, true, "#2563eb", null));

        // Approved cross-year leave Dec 30 2026 .. Jan 2 2027 -> only 2 days belong to 2026
        db.LeaveRequests.Add(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = lt.Id,
            FromDate = new DateOnly(2026, 12, 30),
            ToDate = new DateOnly(2027, 1, 2),
            Days = 4,
            Reason = "New Year Break",
            Status = LeaveStatus.Approved,
            SubmittedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();

        await leaveSvc.AdjustBalanceAsync(new AdjustLeaveBalanceRequest(emp.Id, lt.Id, 2026, 3, "Carry forward"));

        var all2026 = await leaveSvc.GetAllBalancesAsync(2026, emp.Id);
        var bal = Assert.Single(Assert.Single(all2026).Balances);
        Assert.Equal(12, bal.BaseQuota);
        Assert.Equal(3, bal.Adjustments);
        Assert.Equal(15, bal.Total);
        Assert.Equal(2, bal.Used); // Clamped to 2026 only (Dec 30 + Dec 31)
        Assert.Equal(13, bal.Balance);
        Assert.False(bal.IsUnlimited);

        // Applying 14 working days (weekends are not charged) of Paid Annual Leave against 13 remaining -> blocked with ValidationException
        await Assert.ThrowsAsync<ValidationException>(() =>
            leaveSvc.CreateAsync(new CreateLeaveRequest(
                emp.Id, lt.Id, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 18), "Extended trip")));

        // Applying 13 working days succeeds and brings remaining + pending down to 0
        await leaveSvc.CreateAsync(new CreateLeaveRequest(
            emp.Id, lt.Id, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 17), "Planned leave"));

        // Second paid request of 1 day against exhausted quota (allocated 15 - 2 approved - 13 pending = 0) -> blocked
        await Assert.ThrowsAsync<ValidationException>(() =>
            leaveSvc.CreateAsync(new CreateLeaveRequest(
                emp.Id, lt.Id, new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 1), "Extra day")));

        // Unpaid Leave (IsPaid = false) is unlimited even for a long absence: Aug 1 - Sep 9 has 28 working days
        var unpaidLt = await leaveSvc.CreateLeaveTypeAsync(new SaveLeaveTypeRequest("Unpaid Leave", 0, false, "#9333ea", "LOP"));
        var unpaidReq = await leaveSvc.CreateAsync(new CreateLeaveRequest(
            emp.Id, unpaidLt.Id, new DateOnly(2026, 8, 1), new DateOnly(2026, 9, 9), "Long unpaid leave"));
        Assert.Equal(28, unpaidReq.Days);

        var updatedBalances = await leaveSvc.GetBalancesAsync(emp.Id);
        var unpaidBal = Assert.Single(updatedBalances, b => b.Type == "Unpaid Leave");
        Assert.True(unpaidBal.IsUnlimited);
        Assert.False(unpaidBal.IsPaid);
        Assert.Equal(0, unpaidBal.Total);

        // Holidays covering Dec 25..31 must reject leave inside that period, and exclude holiday days on partial overlap
        db.Holidays.Add(new Holiday
        {
            Name = "Year-End Break",
            Date = new DateOnly(2026, 12, 25),
            EndDate = new DateOnly(2026, 12, 31),
        });
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<ValidationException>(() =>
            leaveSvc.CreateAsync(new CreateLeaveRequest(
                emp.Id, unpaidLt.Id, new DateOnly(2026, 12, 25), new DateOnly(2026, 12, 31), "Holiday dates")));

        await Assert.ThrowsAsync<ValidationException>(() =>
            leaveSvc.CreateAsync(new CreateLeaveRequest(
                emp.Id, unpaidLt.Id, new DateOnly(2026, 12, 26), new DateOnly(2026, 12, 28), "Inside holiday")));

        var partialReq = await leaveSvc.CreateAsync(new CreateLeaveRequest(
            emp.Id, unpaidLt.Id, new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 27), "Eve + break"));
        Assert.Equal(1, partialReq.Days);
    }

    [Fact]
    public async Task PayrollService_PayrollGroupCrud_WorksAndPreventsDuplicateCodes()
    {
        var (_, uow, _, emp) = SetupTenantDb();
        var payroll = new PayrollService(uow);

        await Assert.ThrowsAsync<ValidationException>(() =>
            payroll.CreateGroupAsync(new SavePayrollGroupRequest("Invalid", "INV", null, DeductionPercent: 120)));

        var group = await payroll.CreateGroupAsync(new SavePayrollGroupRequest(
            "Senior Faculty", "SRFAC", "No deduction group", 0m, "Monthly", true, DeductionPercent: 0m, EmployeeIds: new[] { emp.Id }));
        Assert.Equal("SRFAC", group.Code);
        Assert.Equal(1, group.EmployeeCount);

        await Assert.ThrowsAsync<ConflictException>(() =>
            payroll.CreateGroupAsync(new SavePayrollGroupRequest("Senior 2", "srfac", null, 0m)));

        var updated = await payroll.UpdateGroupAsync(group.Id, new SavePayrollGroupRequest(
            "Trainee Staff", "SRFAC", "Updated", 0m, "Monthly", false, DeductionPercent: 15m, EmployeeIds: Array.Empty<Guid>()));
        Assert.Equal(15m, updated.DeductionPercent);
        Assert.False(updated.IsActive);
        Assert.Equal(0, updated.EmployeeCount);

        Assert.Single(await payroll.GetGroupsAsync());
        await payroll.DeleteGroupAsync(group.Id);
        Assert.Empty(await payroll.GetGroupsAsync());
    }

    [Fact]
    public async Task PayrollService_GroupDeductions_EditableOverrides_AndMonthRestrictions_WorkEndToEnd()
    {
        var (db, uow, dept, empSenior) = SetupTenantDb();
        empSenior.AccountNumber = "1234567890";
        empSenior.IfscCode = "HDFC0001234";
        empSenior.BasicSalary = 10000m;
        db.Employees.Update(empSenior);

        var empTrainee = new Employee
        {
            FirstName = "Karan",
            LastName = "Patel",
            EmployeeCode = "EMP-2002",
            Email = "karan.patel@company.test",
            DepartmentId = dept.Id,
            Department = dept,
            Status = EmploymentStatus.Active,
            JoinDate = new DateOnly(2026, 1, 10),
            BasicSalary = 10000m,
            Currency = "INR",
            JobTitle = "Trainee Engineer",
            AccountNumber = "9876543210",
            IfscCode = "ICIC0005678",
        };
        db.Employees.Add(empTrainee);
        await db.SaveChangesAsync();

        var payroll = new PayrollService(uow);
        await payroll.CreateGroupAsync(new SavePayrollGroupRequest(
            "Senior Faculty", "SRFAC", "Zero cut", DeductionPercent: 0m, EmployeeIds: new[] { empSenior.Id }));
        await payroll.CreateGroupAsync(new SavePayrollGroupRequest(
            "Trainees", "TRN", "10% reduction", DeductionPercent: 10m, EmployeeIds: new[] { empTrainee.Id }));

        // 1. Current month payroll must be blocked (can only run from next month onward)
        var now = DateTime.UtcNow;
        var currentPreview = await payroll.GetRunPreviewAsync(now.Month, now.Year, 0m);
        Assert.False(currentPreview.CanRun);
        Assert.Contains("next month onwards", currentPreview.BlockReason, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<ValidationException>(() => payroll.RunPayrollAsync(
            new RunPayrollRequest(now.Month, now.Year, PaymentMethod: PaymentMode.BankTransfer)));

        // 2. Prior completed month (3 months back so safely in past)
        var past = now.AddMonths(-2);
        var preview = await payroll.GetRunPreviewAsync(past.Month, past.Year, 5m);
        Assert.True(preview.CanRun);
        Assert.Equal(2, preview.Rows.Count);

        var seniorRow = Assert.Single(preview.Rows, r => r.EmployeeId == empSenior.Id);
        var traineeRow = Assert.Single(preview.Rows, r => r.EmployeeId == empTrainee.Id);
        Assert.Equal(0m, seniorRow.ReductionPercent);
        Assert.Equal(10000m, seniorRow.NetSalary);
        Assert.Equal(10m, traineeRow.ReductionPercent);
        Assert.Equal(9000m, traineeRow.NetSalary);

        // 3. HR customizes Bonus (+1000 for senior) without specifying PayDate and finalizes
        var run = await payroll.RunPayrollAsync(new RunPayrollRequest(
            past.Month,
            past.Year,
            PayDate: null,
            PaymentMethod: PaymentMode.BankTransfer,
            ReductionPercent: 0m,
            Overrides: new[]
            {
                new RunPayrollEmployeeOverrideRequest(empSenior.Id, 10000m, 0m, Bonus: 1000m, ExtraDeductions: 0m),
                new RunPayrollEmployeeOverrideRequest(empTrainee.Id, 10000m, 20m, Bonus: 0m, ExtraDeductions: 0m),
            }));

        Assert.Equal(1000m, run.TotalAllowances);
        Assert.Equal(2000m, run.TotalDeductions);
        Assert.Equal(19000m, run.TotalNet);

        var slips = await payroll.GetPayslipsForRunAsync(run.Id);
        var seniorSlip = Assert.Single(slips, s => s.EmployeeId == empSenior.Id);
        Assert.Equal(1000m, seniorSlip.Allowances);
        Assert.Equal(11000m, seniorSlip.NetPay);

        // Verify notifications created for HR & employees
        Assert.True(await db.Notifications.CountAsync() >= 3);

        // 4. Re-running same finalized month without deleting -> ConflictException
        var dupPreview = await payroll.GetRunPreviewAsync(past.Month, past.Year, 0m);
        Assert.False(dupPreview.CanRun);
        Assert.Contains("already been processed", dupPreview.BlockReason, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<ConflictException>(() => payroll.RunPayrollAsync(
            new RunPayrollRequest(past.Month, past.Year, PaymentMethod: PaymentMode.BankTransfer)));
    }

    [Fact]
    public async Task AttendanceService_CustomManualPunch_OvernightRegularization_WeekOffAndMobileAccess()
    {
        var (db, uow, _, emp) = SetupTenantDb(workingDaysPerWeek: 6.0m);
        var hrCaller = new TestCurrentUser { Role = "CompanyAdmin", EmployeeId = null };
        var att = new AttendanceService(uow, hrCaller);

        // 1. HR custom manual punch timestamp on 2026-10-05
        var inPunch = await att.RecordPunchAsync(new CreatePunchRequest(
            emp.Id, "ClockIn", "Manual HR Entry", "HR Console", new DateOnly(2026, 10, 5), new TimeOnly(9, 10)));
        var outPunch = await att.RecordPunchAsync(new CreatePunchRequest(
            emp.Id, "ClockOut", "Manual HR Entry", "HR Console", new DateOnly(2026, 10, 5), new TimeOnly(18, 10)));

        Assert.Equal("ClockIn", inPunch.PunchType);
        Assert.Equal(9, inPunch.PunchTime.Hour);
        Assert.Equal(18, outPunch.PunchTime.Hour);

        // 2. Non-HR employee submission stays Pending -> HR approves (overnight 9h -> 8h net)
        var empCaller = new TestCurrentUser { Role = "Employee", EmployeeId = emp.Id };
        var empAtt = new AttendanceService(uow, empCaller);
        var pendingReg = await empAtt.CreateRegularizationAsync(new CreateRegularizationRequest(
            emp.Id, new DateOnly(2026, 10, 6), new TimeOnly(22, 0), new TimeOnly(7, 0), "Night shift patch"));
        Assert.Equal("Pending", pendingReg.Status);

        var approved = await att.DecideRegularizationAsync(pendingReg.Id, approved: true);
        Assert.Equal("Approved", approved.Status);

        var nightRec = await db.AttendanceRecords.SingleAsync(a => a.EmployeeId == emp.Id && a.Date == new DateOnly(2026, 10, 6));
        Assert.Equal(8m, nightRec.WorkHours);
        Assert.Equal(60, nightRec.BreakMinutes);

        // 2b. HR direct regularization applies IMMEDIATELY as Approved without entering Pending queue
        var hrDirectReg = await att.CreateRegularizationAsync(new CreateRegularizationRequest(
            emp.Id, new DateOnly(2026, 10, 7), new TimeOnly(9, 0), new TimeOnly(18, 0), "HR direct update"));
        Assert.Equal("Approved", hrDirectReg.Status);
        var hrDirectRec = await db.AttendanceRecords.SingleAsync(a => a.EmployeeId == emp.Id && a.Date == new DateOnly(2026, 10, 7));
        Assert.Equal(8m, hrDirectRec.WorkHours);

        // 2b-ii. HalfDay and Weekend shift modes apply directly via DayType
        var halfDayReg = await att.CreateRegularizationAsync(new CreateRegularizationRequest(
            emp.Id, new DateOnly(2026, 10, 8), new TimeOnly(9, 0), new TimeOnly(13, 30), "Half day shift", DayType: "HalfDay"));
        Assert.Equal("Approved", halfDayReg.Status);
        var halfDayRec = await db.AttendanceRecords.SingleAsync(a => a.EmployeeId == emp.Id && a.Date == new DateOnly(2026, 10, 8));
        Assert.Equal(AttendanceStatus.HalfDay, halfDayRec.Status);
        Assert.Equal(4.5m, halfDayRec.WorkHours);

        var weekendReg = await att.CreateRegularizationAsync(new CreateRegularizationRequest(
            emp.Id, new DateOnly(2026, 10, 7), TimeOnly.MinValue, TimeOnly.MinValue, "Marked as Weekend", DayType: "Weekend"));
        Assert.Equal("Approved", weekendReg.Status);
        var clearedRec = await db.AttendanceRecords.SingleAsync(a => a.EmployeeId == emp.Id && a.Date == new DateOnly(2026, 10, 7));
        Assert.Equal(AttendanceStatus.Weekend, clearedRec.Status);
        Assert.Null(clearedRec.CheckIn);
        Assert.Null(clearedRec.CheckOut);
        Assert.Equal(0m, clearedRec.WorkHours);

        // 2c. HR direct Leave & Approval creation apply immediately as Approved
        var lt = new LeaveType { Name = "Casual Leave", MaxDaysPerYear = 10, IsPaid = true, Color = "#16a34a" };
        db.LeaveTypes.Add(lt);
        await db.SaveChangesAsync();
        var hrLeave = await new LeaveService(uow, hrCaller).CreateAsync(new CreateLeaveRequest(
            emp.Id, lt.Id, new DateOnly(2026, 10, 12), new DateOnly(2026, 10, 12), "HR direct entry"));
        Assert.Equal("Approved", hrLeave.Status);

        var hrApproval = await new ApprovalService(uow, hrCaller, att).CreateAsync(new CreateApprovalRequest(
            emp.Id, ApprovalType.Overtime, "Overtime Grant", "2 hrs extra", ApprovalPriority.Low));
        Assert.Equal("Approved", hrApproval.Status);

        // 3. WorkingDaysPerWeek = 6 -> Saturday is working/absent, ONLY Sunday is Week Off (IsWeekOff == true)
        var muster = await att.GetMusterAsync(emp.Id, 2026, 10);
        var sat = muster.Single(d => d.Date == new DateOnly(2026, 10, 3)); // Saturday
        var sun = muster.Single(d => d.Date == new DateOnly(2026, 10, 4)); // Sunday
        Assert.False(sat.IsWeekOff);
        Assert.True(sun.IsWeekOff);
        Assert.Equal("Weekend", sun.Status);
    }

    [Fact]
    public async Task ReportService_ReturnsDailyPunch_Muster_AndEmployeeFilteredAttendanceLeaveReports()
    {
        var (db, uow, _, emp) = SetupTenantDb();
        var lt = new LeaveType { Name = "Annual Leave", MaxDaysPerYear = 15, IsPaid = true, Color = "#2563eb", IsActive = true };
        db.LeaveTypes.Add(lt);
        db.AttendanceRecords.Add(new AttendanceRecord
        {
            EmployeeId = emp.Id,
            Date = new DateOnly(2026, 10, 5),
            CheckIn = new TimeOnly(9, 0),
            CheckOut = new TimeOnly(18, 0),
            BreakMinutes = 30,
            WorkHours = 8.5m,
            Status = AttendanceStatus.Present,
        });
        db.LeaveRequests.Add(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = lt.Id,
            FromDate = new DateOnly(2026, 10, 8),
            ToDate = new DateOnly(2026, 10, 9),
            Days = 2,
            Reason = "Family trip",
            Status = LeaveStatus.Approved,
            SubmittedAtUtc = DateTime.UtcNow,
        });
        db.LeaveBalanceAdjustments.Add(new LeaveBalanceAdjustment
        {
            EmployeeId = emp.Id,
            LeaveTypeId = lt.Id,
            Year = 2026,
            Days = 3,
            Reason = "Bonus grant",
        });
        await db.SaveChangesAsync();

        var reports = new ReportService(uow);

        var daily = await reports.DailyPunchesAsync(new DateOnly(2026, 10, 5), emp.Id);
        var dailyRow = Assert.Single(daily);
        Assert.Equal("EMP-2001", dailyRow.EmployeeCode);
        Assert.Equal(8.5m, dailyRow.WorkHours);

        var muster = await reports.MusterSummaryAsync(2026, 10, emp.Id);
        var musterRow = Assert.Single(muster);
        Assert.Equal(1, musterRow.Present);
        Assert.Equal(2, musterRow.Leave);
        Assert.Equal(8.5m, musterRow.TotalHours);

        var att = await reports.AttendanceAsync(2026, 10, default, emp.Id);
        Assert.Equal(8.5m, Assert.Single(att).TotalHours);

        var leave = await reports.LeaveAsync(default, 2026, emp.Id);
        var leaveRow = Assert.Single(leave);
        Assert.Equal(2, leaveRow.AnnualUsed);
        Assert.Equal(3, leaveRow.Adjustments);
        Assert.Equal(16, leaveRow.Balance);

        // Verify LeaveRequests SearchAsync returns Pending items first
        db.LeaveRequests.Add(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = lt.Id,
            FromDate = new DateOnly(2026, 11, 2),
            ToDate = new DateOnly(2026, 11, 2),
            Days = 1,
            Reason = "Pending errand",
            Status = LeaveStatus.Pending,
            SubmittedAtUtc = DateTime.UtcNow.AddDays(-5),
        });
        await db.SaveChangesAsync();

        var searchPage = await new LeaveService(uow, new TestCurrentUser { EmployeeId = emp.Id }).SearchAsync(null, null, 1, 10);
        Assert.Equal("Pending", searchPage.Items[0].Status);
    }
}
