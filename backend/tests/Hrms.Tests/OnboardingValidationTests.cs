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
