using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Tests;

public sealed class HolidayTests
{
    [Fact]
    public async Task CreateHoliday_AppliesToAllEmployeesByDefault_OrFiltersByDepartmentAndLocation()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("hol-c02-" + Guid.NewGuid())
            .Options);

        var eng = new Department { Name = "Engineering", Code = "ENG", IsActive = true };
        var hr = new Department { Name = "HR", Code = "HR", IsActive = true };
        var mumbaiBranch = new Branch { Name = "Mumbai HQ" };
        var delhiBranch = new Branch { Name = "Delhi Office" };
        db.Departments.AddRange(eng, hr);
        db.Branches.AddRange(mumbaiBranch, delhiBranch);

        var empEngMumbai = new Employee
        {
            FirstName = "A", LastName = "B", EmployeeCode = "E1", Email = "e1@t.local",
            DepartmentId = eng.Id, BranchId = mumbaiBranch.Id, Branch = mumbaiBranch, City = "Mumbai",
            JobTitle = "Dev", JoinDate = new DateOnly(2025, 1, 1), Status = EmploymentStatus.Active
        };
        var empHrDelhi = new Employee
        {
            FirstName = "C", LastName = "D", EmployeeCode = "E2", Email = "e2@t.local",
            DepartmentId = hr.Id, BranchId = delhiBranch.Id, Branch = delhiBranch, City = "Delhi",
            JobTitle = "HR", JoinDate = new DateOnly(2025, 1, 1), Status = EmploymentStatus.Active
        };
        db.Employees.AddRange(empEngMumbai, empHrDelhi);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var svc = new OrganizationService(uow);

        // 1. Default holiday (no dept/location) applies to all active employees
        var globalHoliday = await svc.CreateHolidayAsync(new SaveHolidayRequest(
            "Republic Day", new DateOnly(2026, 1, 26), HolidayType.National));
        var hGlobal = await db.Holidays.FindAsync(globalHoliday.Id);
        Assert.True(OrganizationService.HolidayAppliesToEmployee(hGlobal!, empEngMumbai));
        Assert.True(OrganizationService.HolidayAppliesToEmployee(hGlobal!, empHrDelhi));

        // 2. Department-filtered holiday applies only to Engineering
        var engHoliday = await svc.CreateHolidayAsync(new SaveHolidayRequest(
            "Eng Hackathon Day", new DateOnly(2026, 3, 15), HolidayType.National, DepartmentId: eng.Id));
        var hEng = await db.Holidays.FindAsync(engHoliday.Id);
        Assert.True(OrganizationService.HolidayAppliesToEmployee(hEng!, empEngMumbai));
        Assert.False(OrganizationService.HolidayAppliesToEmployee(hEng!, empHrDelhi));

        // 3. Location-filtered holiday applies only to Mumbai
        var mumbaiHoliday = await svc.CreateHolidayAsync(new SaveHolidayRequest(
            "Mumbai Foundation Day", new DateOnly(2026, 5, 1), HolidayType.National, Location: "Mumbai"));
        var hMumbai = await db.Holidays.FindAsync(mumbaiHoliday.Id);
        Assert.True(OrganizationService.HolidayAppliesToEmployee(hMumbai!, empEngMumbai));
        Assert.False(OrganizationService.HolidayAppliesToEmployee(hMumbai!, empHrDelhi));

        // 4. Invalid department ID is rejected
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateHolidayAsync(new SaveHolidayRequest(
            "Bad Holiday", new DateOnly(2026, 6, 1), DepartmentId: Guid.NewGuid())));
    }
}
