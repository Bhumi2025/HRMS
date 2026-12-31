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

/// <summary>S18: nobody below an administrator approves their own leave, correction, overtime or loan.</summary>
public sealed class OwnRequestApprovalTests
{
    private sealed class Caller(string role, Guid? employeeId, string email = "other@x.test") : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId { get; } = Guid.NewGuid();
        public string? Email => email;
        public string? Role => role;
        public Guid? EmployeeId => employeeId;
        public Guid? CompanyId => null;
        public bool IsInRole(string r) => string.Equals(role, r, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly DateOnly Yesterday = Today.AddDays(-1);

    private readonly HrmsDbContext _db = new(new DbContextOptionsBuilder<HrmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly UnitOfWork _uow;
    private readonly Employee _hr, _staff;
    private readonly LeaveType _casual = new() { Name = "Casual Leave", MaxDaysPerYear = 12, IsPaid = true };
    private readonly Shift _shift = new() { Name = "Every day", StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(18, 0), DailyHours = 8, WorkingDays = "Sun, Mon, Tue, Wed, Thu, Fri, Sat" };

    public OwnRequestApprovalTests()
    {
        _uow = new UnitOfWork(_db);
        _db.Add(new CompanySettings { CompanyName = "Test", TimeZone = "UTC" });
        var dept = new Department { Name = "Ops", Code = "OPS" };
        _db.AddRange(_casual, _shift, dept);
        _hr = Add("Hema", dept);
        _staff = Add("Sunil", dept);
        _db.SaveChanges();
    }

    private Employee Add(string name, Department dept)
    {
        var e = new Employee
        {
            EmployeeCode = "E-" + name, FirstName = name, LastName = "Patel", Email = name.ToLowerInvariant() + "@x.test", JobTitle = "Worker",
            Department = dept, Shift = _shift, JoinDate = new DateOnly(Today.Year - 3, 1, 1), Status = EmploymentStatus.Active,
        };
        _db.Add(e);
        return e;
    }

    private ICurrentUser Hr => new Caller("HR Manager", _hr.Id);
    private ICurrentUser OtherHr => new Caller("HR Manager", Guid.NewGuid());
    private ICurrentUser Admin => new Caller("Company Admin", _hr.Id);

    private LeaveService Leave(ICurrentUser c) => new(_uow, c);
    private AttendanceService Attendance(ICurrentUser c) => new(_uow, c);
    private ApprovalService Approvals(ICurrentUser c) => new(_uow, c, Attendance(c));
    private LoanService Loans(ICurrentUser c) => new(_uow, c);
    private CreateLeaveRequest LeaveFor(Employee e) => new(e.Id, _casual.Id, Today.AddDays(10), Today.AddDays(10), "Family");
    private static CreateRegularizationRequest CorrectionFor(Employee e) => new(e.Id, Yesterday, new TimeOnly(9, 0), new TimeOnly(18, 0), "Forgot");

    [Fact]
    public async Task Leave_OwnWaitsForSomeoneElse()
    {
        var own = await Leave(Hr).CreateAsync(LeaveFor(_hr));
        Assert.Equal("Pending", own.Status);
        await Assert.ThrowsAsync<ForbiddenException>(() => Leave(Hr).DecideAsync(own.Id, true, null));
        await Assert.ThrowsAsync<ForbiddenException>(() => Approvals(Hr).DecideAsync(own.Id, true, null));
        Assert.Equal("Approved", (await Leave(OtherHr).DecideAsync(own.Id, true, null)).Status);
        // HR does not apply for other people. An administrator can still record leave for them.
        await Assert.ThrowsAsync<ForbiddenException>(() => Leave(Hr).CreateAsync(LeaveFor(_staff)));
        Assert.Equal("Approved", (await Leave(Admin).CreateAsync(LeaveFor(_staff))).Status);
    }

    [Fact]
    public async Task Correction_OwnWaitsForSomeoneElse_AndAttendanceStaysUnchanged()
    {
        var own = await Attendance(Hr).CreateRegularizationAsync(CorrectionFor(_hr));
        Assert.Equal("Pending", own.Status);
        await Assert.ThrowsAsync<ForbiddenException>(() => Attendance(Hr).DecideRegularizationAsync(own.Id, true));
        await Assert.ThrowsAsync<ForbiddenException>(() => Approvals(Hr).DecideAsync(own.Id, true, null));
        Assert.False(await _db.Set<AttendanceRecord>().AnyAsync(a => a.EmployeeId == _hr.Id));
        Assert.Equal("Approved", (await Attendance(OtherHr).DecideRegularizationAsync(own.Id, true)).Status);
        Assert.Equal("Approved", (await Attendance(Hr).CreateRegularizationAsync(CorrectionFor(_staff))).Status);
    }

    [Fact]
    public async Task Correction_CannotBeBypassedByAddingOrBulkChangingOwnAttendance()
    {
        CreateManualAttendanceRequest Manual(Employee e) => new(e.Id, Yesterday, new TimeOnly(9, 0), new TimeOnly(18, 0), "Present", "Forgot");
        await Assert.ThrowsAsync<ForbiddenException>(() => Attendance(Hr).RecordManualAttendanceAsync(Manual(_hr)));
        await Attendance(Hr).RecordManualAttendanceAsync(Manual(_staff));

        var bulk = await Attendance(Hr).ApplyBulkAttendanceAsync(new BulkAttendanceRequest([_hr.Id, _staff.Id], [Yesterday], "Absent", "System was down"));
        Assert.Equal(1, bulk.AppliedCount);
        Assert.Equal("Your own attendance", Assert.Single(bulk.Skipped).Why);
        Assert.False(await _db.Set<AttendanceRecord>().AnyAsync(a => a.EmployeeId == _hr.Id));
    }

    [Fact]
    public async Task Loan_OwnWaitsForSomeoneElse()
    {
        var own = await Loans(Hr).CreateAsync(new CreateLoanRequest(_hr.Id, LoanType.PersonalLoan, 1000, 5, null));
        await Assert.ThrowsAsync<ForbiddenException>(() => Loans(Hr).DecideAsync(own.Id, true));
        Assert.Equal("Active", (await Loans(OtherHr).DecideAsync(own.Id, true)).Status);
    }

    [Fact]
    public async Task LeaveBalance_OwnCanOnlyBeChangedBySomeoneElse()
    {
        AdjustLeaveBalanceRequest Change(Employee e, int days) => new(e.Id, _casual.Id, Today.Year, days, "Extra days");
        await Assert.ThrowsAsync<ForbiddenException>(() => Leave(Hr).AdjustBalanceAsync(Change(_hr, 5)));
        await Assert.ThrowsAsync<ForbiddenException>(() => Leave(Hr).AdjustBalanceAsync(Change(_hr, -1)));
        await Assert.ThrowsAsync<ForbiddenException>(() => Leave(new Caller("Team Lead", _hr.Id)).AdjustBalanceAsync(Change(_hr, 5)));
        await Assert.ThrowsAsync<ForbiddenException>(() => Leave(new Caller("HR Manager", null, "HEMA@x.test")).AdjustBalanceAsync(Change(_hr, 5)));
        Assert.False(await _db.Set<LeaveBalanceAdjustment>().AnyAsync());

        await Leave(Hr).AdjustBalanceAsync(Change(_staff, 2));
        await Leave(OtherHr).AdjustBalanceAsync(Change(_hr, 3));
        await Leave(Admin).AdjustBalanceAsync(Change(_hr, 1));
        Assert.Equal(3, await _db.Set<LeaveBalanceAdjustment>().CountAsync());
    }

    [Fact]
    public async Task ApproveAll_LeavesTheCallersOwnRequestsPending()
    {
        await Leave(Hr).CreateAsync(LeaveFor(_hr));
        await Attendance(Hr).CreateRegularizationAsync(CorrectionFor(_hr));
        var overtime = await Approvals(Hr).CreateAsync(new CreateApprovalRequest(_hr.Id, ApprovalType.Overtime, "Overtime", "2 hours", ApprovalPriority.Low));
        Assert.Equal("Pending", overtime.Status);
        await Assert.ThrowsAsync<ForbiddenException>(() => Approvals(Hr).DecideAsync(overtime.Id, true, null));
        await Leave(new Caller("Employee", _staff.Id)).CreateAsync(LeaveFor(_staff));

        Assert.Equal(1, await Approvals(Hr).ApproveAllAsync());
        Assert.Equal(3, await Approvals(OtherHr).ApproveAllAsync());
    }

    [Fact]
    public async Task ALoginNotLinkedToItsEmployeeRecord_IsRecognisedByEmail()
    {
        var own = await Leave(new Caller("Employee", _hr.Id)).CreateAsync(LeaveFor(_hr));
        await Assert.ThrowsAsync<ForbiddenException>(() => Leave(new Caller("HR Manager", null, "HEMA@x.test")).DecideAsync(own.Id, true, null));
    }

    [Fact]
    public async Task ACustomRoleIsLimitedToo_OwnRequestsCannotBeRejectedEither_AndAdministratorsAreNotLimited()
    {
        var own = await Leave(Hr).CreateAsync(LeaveFor(_hr));
        await Assert.ThrowsAsync<ForbiddenException>(() => Leave(new Caller("Team Lead", _hr.Id)).DecideAsync(own.Id, true, null));
        await Assert.ThrowsAsync<ForbiddenException>(() => Leave(Hr).DecideAsync(own.Id, false, new LeaveDecisionRequest("Not needed")));
        await Assert.ThrowsAsync<ForbiddenException>(() => Approvals(Hr).DecideAsync(own.Id, false, null));
        Assert.Equal("Rejected", (await Leave(OtherHr).DecideAsync(own.Id, false, new LeaveDecisionRequest("Not needed"))).Status);
        Assert.Equal("Approved", (await Leave(Admin).CreateAsync(LeaveFor(_hr))).Status);
    }
}
