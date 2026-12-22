using Hrms.Application.Abstractions.Security;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Tests;

public sealed class AttendanceManualEntryTests
{
    [Fact]
    public async Task ManualAttendance_RequiresPermission_Reason_History_AndBlocksLockedPayrollMonth()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("att-b03-" + Guid.NewGuid())
            .Options);

        var dept = new Department { Name = "Operations", Code = "OPS" };
        db.Departments.Add(dept);

        var shift = new Shift
        {
            Name = "Day Shift",
            StartTime = new TimeOnly(9, 0),
            EndTime = new TimeOnly(18, 0),
            DailyHours = 9,
            LateGraceMinutes = 15,
            WorkingDays = "Mon, Tue, Wed, Thu, Fri",
        };
        db.Shifts.Add(shift);

        var emp = new Employee
        {
            FirstName = "Priya",
            LastName = "Patel",
            EmployeeCode = "EMP-3001",
            Email = "priya@test.local",
            DepartmentId = dept.Id,
            ShiftId = shift.Id,
            JobTitle = "Analyst",
            JoinDate = new DateOnly(2025, 1, 1),
            BasicSalary = 45000,
        };
        db.Employees.Add(emp);

        // Lock August 2026 payroll
        db.PayrollRuns.Add(new PayrollRun
        {
            Month = 8,
            Year = 2026,
            PayDate = new DateOnly(2026, 8, 31),
            Status = PayrollStatus.Processed,
            EmployeeCount = 1,
        });

        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var employeeUser = new StubUser(emp.Id, "priya@test.local", "Employee");
        var hrUser = new StubUser(null, "hr@test.local", "HrManager");

        var empSvc = new AttendanceService(uow, employeeUser);
        var hrSvc = new AttendanceService(uow, hrUser);

        // 1. Non-HR user cannot record manual attendance
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            empSvc.RecordManualAttendanceAsync(new CreateManualAttendanceRequest(
                emp.Id,
                new DateOnly(2026, 9, 10),
                new TimeOnly(9, 0),
                new TimeOnly(18, 0),
                "Present",
                "Forgot punch")));

        // 2. Blank reason is rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            hrSvc.RecordManualAttendanceAsync(new CreateManualAttendanceRequest(
                emp.Id,
                new DateOnly(2026, 9, 10),
                new TimeOnly(9, 0),
                new TimeOnly(18, 0),
                "Present",
                "   ")));

        // 3. Locked payroll month (August 2026) cannot be edited
        await Assert.ThrowsAsync<ConflictException>(() =>
            hrSvc.RecordManualAttendanceAsync(new CreateManualAttendanceRequest(
                emp.Id,
                new DateOnly(2026, 8, 15),
                new TimeOnly(9, 0),
                new TimeOnly(18, 0),
                "Present",
                "Backdated correction")));

        // 4. Valid manual attendance on unlocked month succeeds and records history
        var result = await hrSvc.RecordManualAttendanceAsync(new CreateManualAttendanceRequest(
            emp.Id,
            new DateOnly(2026, 9, 10),
            new TimeOnly(9, 5),
            new TimeOnly(18, 5),
            "Present",
            "Biometric device offline"));

        Assert.Equal("Present", result.Status);
        Assert.Equal(8.0m, result.WorkHours);

        var saved = await db.AttendanceRecords.FirstAsync(a => a.EmployeeId == emp.Id && a.Date == new DateOnly(2026, 9, 10));
        Assert.Contains("hr@test.local", saved.Notes ?? string.Empty);
        Assert.Contains("Biometric device offline", saved.Notes ?? string.Empty);
    }

    private sealed class StubUser : ICurrentUser
    {
        private readonly string _role;
        public StubUser(Guid? empId, string email, string role)
        {
            EmployeeId = empId;
            Email = email;
            _role = role;
            UserId = Guid.NewGuid();
        }
        public Guid? UserId { get; }
        public Guid? EmployeeId { get; }
        public string? Email { get; }
        public string? Role => _role;
        public bool IsAuthenticated => true;
        public Guid? CompanyId => null;
        public bool IsInRole(string role) => string.Equals(_role, role, StringComparison.OrdinalIgnoreCase);
    }
}
