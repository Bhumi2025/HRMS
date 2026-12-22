using Hrms.Application.Abstractions.Security;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Tests;

public sealed class OffboardingTests
{
    [Fact]
    public async Task Offboarding_SupportsLeftInactiveTerminated_EnforcesClearanceBeforeSettlement_AndRevokesAccess()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("offb-c13-c14-" + Guid.NewGuid())
            .Options);

        var dept = new Department { Name = "Operations", Code = "OPS", IsActive = true };
        var empRole = new Role { Code = "Employee", Name = "Employee", IsSystem = true };
        db.Departments.Add(dept);
        db.Roles.Add(empRole);

        var emp = new Employee
        {
            FirstName = "Sonia", LastName = "Gill", EmployeeCode = "EMP-8001", Email = "sonia@test.local",
            DepartmentId = dept.Id, JobTitle = "Coordinator", JoinDate = new DateOnly(2024, 1, 1),
            Status = EmploymentStatus.Active,
        };
        db.Employees.Add(emp);
        var user = new User
        {
            Email = "sonia@test.local", NormalizedEmail = "SONIA@TEST.LOCAL",
            FullName = "Sonia Gill", RoleId = empRole.Id, EmployeeId = emp.Id,
            IsActive = true, PasswordHash = "HASH",
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var svc = new OffboardingService(uow, new StubHrUser());

        // 1. Invalid exit status rejected
        await Assert.ThrowsAsync<ValidationException>(() => svc.InitiateAsync(new InitiateOffboardingRequest(
            emp.Id, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30), "Resigned", null, null, null, "Retired")));

        // 2. Valid exit status "Left" initiates offboarding and revokes login access
        var record = await svc.InitiateAsync(new InitiateOffboardingRequest(
            emp.Id, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30), "Better Opportunity", null, "Handover", null, "Left"));
        Assert.Equal("Left", record.ExitStatus);
        Assert.False((await db.Users.FindAsync(user.Id))!.IsActive);

        // 3. Final settlement blocked until clearance items are complete
        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(record.Id, new UpdateOffboardingRequest(
            new DateOnly(2026, 6, 30), "Better Opportunity", null, "Handover",
            CompanyAssetsReturned: false, AccessRevoked: true, FinalSettlementProcessed: true, Remarks: null, Status: null)));

        // 4. Update clearance checklist -> audit log recorded
        var cleared = await svc.UpdateAsync(record.Id, new UpdateOffboardingRequest(
            new DateOnly(2026, 6, 30), "Better Opportunity", null, "Handover",
            CompanyAssetsReturned: true, AccessRevoked: true, FinalSettlementProcessed: true, Remarks: "All clear", Status: "Completed"));
        Assert.Equal("Completed", cleared.Status);
        Assert.Contains("hr@test.local", cleared.Remarks ?? string.Empty);

        // 5. Employee status reflects chosen ExitStatus ("Left")
        Assert.Equal(EmploymentStatus.Left, (await db.Employees.FindAsync(emp.Id))!.Status);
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
}
