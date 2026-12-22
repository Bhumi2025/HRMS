using Hrms.Application.Abstractions.Security;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Tests;

public sealed class OnboardingValidationTests
{
    private static EmployeeService CreateService(HrmsDbContext db)
    {
        var uow = new UnitOfWork(db);
        return new EmployeeService(uow, new StubHrUser(), new StubHasher());
    }

    [Fact]
    public async Task CreateAsync_RejectsInvalidShiftId_AndAcceptsValidShiftId()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("onb-b04-" + Guid.NewGuid())
            .Options);

        var role = new Role { Code = "Employee", Name = "Employee", IsSystem = true };
        var dept = new Department { Name = "Engineering", Code = "ENG", IsActive = true };
        var shift = new Shift
        {
            Name = "Morning Shift",
            StartTime = new TimeOnly(9, 0),
            EndTime = new TimeOnly(18, 0),
            DailyHours = 9,
            WorkingDays = "Mon - Fri",
        };
        db.Roles.Add(role);
        db.Departments.Add(dept);
        db.Shifts.Add(shift);
        await db.SaveChangesAsync();

        var svc = CreateService(db);

        // Invalid ShiftId should fail with ValidationException
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(new CreateEmployeeRequest(
            null, "Riya", null, "Verma", "riya.verma@test.local", "9876543210",
            dept.Id, null, null, Guid.NewGuid(), null, "Engineer", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(1998, 5, 10))));

        // Valid ShiftId should succeed and persist
        var created = await svc.CreateAsync(new CreateEmployeeRequest(
            null, "Riya", null, "Verma", "riya.verma@test.local", "9876543210",
            dept.Id, null, null, shift.Id, null, "Engineer", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(1998, 5, 10)));

        var saved = await db.Employees.FirstAsync(e => e.Id == created.Id);
        Assert.Equal(shift.Id, saved.ShiftId);
    }

    [Fact]
    public async Task CreateAsync_RejectsShiftIdFromAnotherCompany()
    {
        var dbA = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("onb-b04-compA-" + Guid.NewGuid())
            .Options);
        var dbB = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("onb-b04-compB-" + Guid.NewGuid())
            .Options);

        var shiftA = new Shift
        {
            Name = "Company A Shift",
            StartTime = new TimeOnly(9, 0),
            EndTime = new TimeOnly(18, 0),
            DailyHours = 9,
            WorkingDays = "Mon - Fri",
        };
        dbA.Shifts.Add(shiftA);
        await dbA.SaveChangesAsync();

        var roleB = new Role { Code = "Employee", Name = "Employee", IsSystem = true };
        var deptB = new Department { Name = "Engineering", Code = "ENG", IsActive = true };
        dbB.Roles.Add(roleB);
        dbB.Departments.Add(deptB);
        await dbB.SaveChangesAsync();

        var svcB = CreateService(dbB);

        await Assert.ThrowsAsync<ValidationException>(() => svcB.CreateAsync(new CreateEmployeeRequest(
            null, "Aman", null, "Singh", "aman.singh@compb.local", "9876543299",
            deptB.Id, null, null, shiftA.Id, null, "Engineer", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(1998, 5, 10))));
    }

    [Fact]
    public async Task CreateAsync_RejectsMissingOrCrossDepartmentDesignation_AndAcceptsValidDesignation()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("onb-b05-" + Guid.NewGuid())
            .Options);

        var role = new Role { Code = "Employee", Name = "Employee", IsSystem = true };
        var eng = new Department { Name = "Engineering", Code = "ENG", IsActive = true };
        var hr = new Department { Name = "Human Resources", Code = "HR", IsActive = true };
        var hrDesig = new Designation { Name = "HR Executive", Grade = "L1", DepartmentId = hr.Id };
        var engDesig = new Designation { Name = "Software Engineer", Grade = "L2", DepartmentId = eng.Id };

        db.Roles.Add(role);
        db.Departments.AddRange(eng, hr);
        db.Designations.AddRange(hrDesig, engDesig);
        await db.SaveChangesAsync();

        var svc = CreateService(db);

        // Non-existent DesignationId
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(new CreateEmployeeRequest(
            null, "Kiran", null, "Nair", "kiran.nair1@test.local", "9876543211",
            eng.Id, Guid.NewGuid(), null, null, null, "Software Engineer", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(1997, 3, 15))));

        // Cross-department DesignationId (HR designation assigned to Engineering dept)
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(new CreateEmployeeRequest(
            null, "Kiran", null, "Nair", "kiran.nair2@test.local", "9876543212",
            eng.Id, hrDesig.Id, null, null, null, "HR Executive", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(1997, 3, 15))));

        // Valid matching DesignationId
        var created = await svc.CreateAsync(new CreateEmployeeRequest(
            null, "Kiran", null, "Nair", "kiran.nair3@test.local", "9876543213",
            eng.Id, engDesig.Id, null, null, null, "Software Engineer", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(1997, 3, 15)));

        var saved = await db.Employees.FirstAsync(e => e.Id == created.Id);
        Assert.Equal(engDesig.Id, saved.DesignationId);
    }

    [Fact]
    public async Task CreateAsync_RejectsInvalidDateOfBirthAndJoinDateOrdering()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("onb-b06-" + Guid.NewGuid())
            .Options);

        var role = new Role { Code = "Employee", Name = "Employee", IsSystem = true };
        var dept = new Department { Name = "Engineering", Code = "ENG", IsActive = true };
        db.Roles.Add(role);
        db.Departments.Add(dept);
        await db.SaveChangesAsync();

        var svc = CreateService(db);
        var futureDob = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));

        // 1. Future DOB rejected
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(new CreateEmployeeRequest(
            null, "Meera", null, "Joshi", "meera1@test.local", "9876543221",
            dept.Id, null, null, null, null, "Engineer", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: futureDob)));

        // 2. DOB >= JoinDate rejected
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(new CreateEmployeeRequest(
            null, "Meera", null, "Joshi", "meera2@test.local", "9876543222",
            dept.Id, null, null, null, null, "Engineer", null,
            EmploymentType.FullTime, new DateOnly(2020, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(2021, 1, 1))));

        // 3. Underage (< 18 years old at JoinDate; 17 years old) rejected
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(new CreateEmployeeRequest(
            null, "Meera", null, "Joshi", "meera3@test.local", "9876543223",
            dept.Id, null, null, null, null, "Engineer", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(2008, 1, 1))));

        // 4. Valid DOB and JoinDate accepted
        var created = await svc.CreateAsync(new CreateEmployeeRequest(
            null, "Meera", null, "Joshi", "meera4@test.local", "9876543224",
            dept.Id, null, null, null, null, "Engineer", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(1998, 5, 10)));

        Assert.Equal("meera4@test.local", created.Email);
    }

    [Fact]
    public async Task CreateAsync_RejectsInactiveDepartment_AndAcceptsActiveDepartment()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("onb-b07-" + Guid.NewGuid())
            .Options);

        var role = new Role { Code = "Employee", Name = "Employee", IsSystem = true };
        var inactiveDept = new Department { Name = "Archived Dept", Code = "ARC", IsActive = false };
        var activeDept = new Department { Name = "Finance", Code = "FIN", IsActive = true };
        db.Roles.Add(role);
        db.Departments.AddRange(inactiveDept, activeDept);
        await db.SaveChangesAsync();

        var svc = CreateService(db);

        // Inactive department must be rejected
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(new CreateEmployeeRequest(
            null, "Dev", null, "Patel", "dev.patel1@test.local", "9876543231",
            inactiveDept.Id, null, null, null, null, "Accountant", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(1996, 4, 12))));

        // Active department succeeds
        var created = await svc.CreateAsync(new CreateEmployeeRequest(
            null, "Dev", null, "Patel", "dev.patel2@test.local", "9876543232",
            activeDept.Id, null, null, null, null, "Accountant", null,
            EmploymentType.FullTime, new DateOnly(2025, 6, 1), 50000, 0, 0, 0, 0, "INR",
            DateOfBirth: new DateOnly(1996, 4, 12)));

        Assert.Equal(activeDept.Id, created.DepartmentId);
    }

    private sealed class StubHrUser : ICurrentUser
    {
        public Guid? UserId => Guid.NewGuid();
        public Guid? EmployeeId => null;
        public string? Email => "hr@test.local";
        public string? Role => "HrManager";
        public bool IsAuthenticated => true;
        public Guid? CompanyId => null;
        public bool IsInRole(string role) => role == "HrManager";
    }

    private sealed class StubHasher : IPasswordHasher
    {
        public string Hash(string password) => "HASH:" + password;
        public bool Verify(string password, string hash) => hash == "HASH:" + password;
    }
}
