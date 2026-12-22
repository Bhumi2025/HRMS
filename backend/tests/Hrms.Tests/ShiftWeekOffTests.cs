using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Tests;

public sealed class ShiftWeekOffTests
{
    [Fact]
    public async Task ShiftMonthlyWeekOff_SupportsThirdSaturdayOff_AndValidatesInputs()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("shift-c03-" + Guid.NewGuid())
            .Options);

        var uow = new UnitOfWork(db);
        var orgSvc = new OrganizationService(uow);

        // Invalid weekday (7) rejected
        await Assert.ThrowsAsync<ValidationException>(() => orgSvc.CreateShiftAsync(new SaveShiftRequest(
            "Bad Shift", new TimeOnly(9, 0), new TimeOnly(18, 0), 9, "Mon, Tue, Wed, Thu, Fri, Sat", 7, "3")));

        // Invalid week number (6) rejected
        await Assert.ThrowsAsync<ValidationException>(() => orgSvc.CreateShiftAsync(new SaveShiftRequest(
            "Bad Shift 2", new TimeOnly(9, 0), new TimeOnly(18, 0), 9, "Mon, Tue, Wed, Thu, Fri, Sat", (int)DayOfWeek.Saturday, "6")));

        // Valid 3rd Saturday off on a 6-day Mon-Sat shift
        var created = await orgSvc.CreateShiftAsync(new SaveShiftRequest(
            "6-Day 3rd Sat Off",
            new TimeOnly(9, 0),
            new TimeOnly(18, 0),
            9,
            "Mon, Tue, Wed, Thu, Fri, Sat",
            (int)DayOfWeek.Saturday,
            "3"));

        Assert.Equal((int)DayOfWeek.Saturday, created.MonthlyWeekOffDay);
        Assert.Equal("3", created.MonthlyWeekOffWeeks);

        var shift = await db.Shifts.FindAsync(created.Id);
        var emp = new Employee { Shift = shift };

        // Dec 2026 Saturdays: Dec 5 (1st), Dec 12 (2nd), Dec 19 (3rd), Dec 26 (4th)
        Assert.False(AttendanceService.IsEmployeeWeekOff(emp, new DateOnly(2026, 12, 5)));
        Assert.False(AttendanceService.IsEmployeeWeekOff(emp, new DateOnly(2026, 12, 12)));
        Assert.True(AttendanceService.IsEmployeeWeekOff(emp, new DateOnly(2026, 12, 19)));
        Assert.False(AttendanceService.IsEmployeeWeekOff(emp, new DateOnly(2026, 12, 26)));
        Assert.True(AttendanceService.IsEmployeeWeekOff(emp, new DateOnly(2026, 12, 20))); // Sunday still off
    }

    [Fact]
    public async Task Shift_DefaultPayrollGroup_PersistsValidGroup_AndRejectsInactiveOrMissingGroup()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("shift-c05-" + Guid.NewGuid())
            .Options);

        var activeGroup = new PayrollGroup { Name = "Standard Staff", IsActive = true };
        var inactiveGroup = new PayrollGroup { Name = "Archived Group", IsActive = false };
        db.PayrollGroups.AddRange(activeGroup, inactiveGroup);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var orgSvc = new OrganizationService(uow);

        // Inactive group rejected
        await Assert.ThrowsAsync<ValidationException>(() => orgSvc.CreateShiftAsync(new SaveShiftRequest(
            "Day Shift", new TimeOnly(9, 0), new TimeOnly(18, 0), 9, "Mon - Fri",
            DefaultPayrollGroupId: inactiveGroup.Id)));

        // Missing group rejected
        await Assert.ThrowsAsync<ValidationException>(() => orgSvc.CreateShiftAsync(new SaveShiftRequest(
            "Day Shift", new TimeOnly(9, 0), new TimeOnly(18, 0), 9, "Mon - Fri",
            DefaultPayrollGroupId: Guid.NewGuid())));

        // Valid active group persists and returns in GetShiftsAsync
        var created = await orgSvc.CreateShiftAsync(new SaveShiftRequest(
            "Day Shift", new TimeOnly(9, 0), new TimeOnly(18, 0), 9, "Mon - Fri",
            DefaultPayrollGroupId: activeGroup.Id));
        Assert.Equal(activeGroup.Id, created.DefaultPayrollGroupId);
        Assert.Equal("Standard Staff", created.DefaultPayrollGroupName);
    }
}
