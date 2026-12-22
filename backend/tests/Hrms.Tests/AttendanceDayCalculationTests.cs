using Hrms.Application.Abstractions.Security;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Tests;

public sealed class AttendanceDayCalculationTests
{
    [Fact]
    public async Task GetMusterAsync_RespectsHalfDayLeave_HolidayPrecedence_WeekOff_AndOvernightHours()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("att-b02-" + Guid.NewGuid())
            .Options);

        var dept = new Department { Name = "Engineering", Code = "ENG" };
        db.Departments.Add(dept);

        var shift = new Shift
        {
            Name = "6-Day Shift",
            StartTime = new TimeOnly(9, 0),
            EndTime = new TimeOnly(18, 0),
            DailyHours = 9,
            LateGraceMinutes = 15,
            WorkingDays = "Mon, Tue, Wed, Thu, Fri, Sat",
        };
        db.Shifts.Add(shift);

        var emp = new Employee
        {
            FirstName = "Aarav",
            LastName = "Sharma",
            EmployeeCode = "EMP-2001",
            Email = "aarav@test.local",
            DepartmentId = dept.Id,
            ShiftId = shift.Id,
            JobTitle = "Engineer",
            JoinDate = new DateOnly(2025, 1, 1),
            BasicSalary = 50000,
        };
        db.Employees.Add(emp);

        var leaveType = new LeaveType { Name = "Casual Leave", MaxDaysPerYear = 12, IsPaid = true };
        db.LeaveTypes.Add(leaveType);

        // Month: 2026-08 (Aug 1 = Sat, Aug 2 = Sun, Aug 3 = Mon, Aug 4 = Tue, Aug 5 = Wed)
        // Approved leave spanning Aug 2 (Sun) .. Aug 4 (Tue), with Aug 3 (Mon) being a Holiday
        db.LeaveRequests.Add(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = leaveType.Id,
            FromDate = new DateOnly(2026, 8, 2),
            ToDate = new DateOnly(2026, 8, 4),
            Days = 3,
            IsHalfDay = false,
            Status = LeaveStatus.Approved,
            Reason = "Family trip",
        });

        // Approved Half-Day leave on Aug 5 (Wed)
        db.LeaveRequests.Add(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = leaveType.Id,
            FromDate = new DateOnly(2026, 8, 5),
            ToDate = new DateOnly(2026, 8, 5),
            Days = 1,
            IsHalfDay = true,
            Status = LeaveStatus.Approved,
            Reason = "Doctor visit",
        });

        // Holiday on Aug 3 (Mon)
        db.Holidays.Add(new Holiday
        {
            Name = "Company Day",
            Date = new DateOnly(2026, 8, 3),
            Type = HolidayType.National,
        });

        // Overnight manual attendance record on Aug 6 (Thu): 22:00 -> 06:00 (8h gross, 1h break = 7h net)
        db.AttendanceRecords.Add(new AttendanceRecord
        {
            EmployeeId = emp.Id,
            Date = new DateOnly(2026, 8, 6),
            CheckIn = new TimeOnly(22, 0),
            CheckOut = new TimeOnly(6, 0),
            WorkHours = 0,
            BreakMinutes = 0,
            Status = AttendanceStatus.Present,
        });

        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var svc = new AttendanceService(uow, new StubUser(emp.Id));
        var muster = await svc.GetMusterAsync(emp.Id, 2026, 8);

        var aug1Sat = muster.Single(d => d.Date == new DateOnly(2026, 8, 1));
        var aug2Sun = muster.Single(d => d.Date == new DateOnly(2026, 8, 2));
        var aug3Mon = muster.Single(d => d.Date == new DateOnly(2026, 8, 3));
        var aug4Tue = muster.Single(d => d.Date == new DateOnly(2026, 8, 4));
        var aug5Wed = muster.Single(d => d.Date == new DateOnly(2026, 8, 5));
        var aug6Thu = muster.Single(d => d.Date == new DateOnly(2026, 8, 6));

        Assert.NotEqual("Weekend", aug1Sat.Status); // Saturday is working day in Mon..Sat
        Assert.Equal("Weekend", aug2Sun.Status); // Sunday week off takes precedence over leave
        Assert.Equal("Holiday", aug3Mon.Status); // Holiday takes precedence over leave
        Assert.Equal("OnLeave", aug4Tue.Status); // Working day on full leave
        Assert.Equal("HalfDay", aug5Wed.Status); // Half-day leave
        Assert.Equal(7.0m, aug6Thu.WorkHours);   // Overnight 22:00..06:00 = 8h - 1h break = 7h
    }

    private sealed class StubUser : ICurrentUser
    {
        public StubUser(Guid empId) { EmployeeId = empId; UserId = Guid.NewGuid(); }
        public Guid? UserId { get; }
        public Guid? EmployeeId { get; }
        public string? Email => "aarav@test.local";
        public string? Role => "HrManager";
        public bool IsAuthenticated => true;
        public Guid? CompanyId => null;
        public bool IsInRole(string role) => role == "HrManager";
    }
}
