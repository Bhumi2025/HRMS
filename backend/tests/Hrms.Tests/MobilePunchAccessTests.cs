using Hrms.Application.Abstractions.Security;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Tests;

public sealed class MobilePunchAccessTests
{
    [Fact]
    public async Task MobilePunch_IsBlockedByDefault_AndAllowedWithAuditLogAfterHrApproval()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("mob-c08-" + Guid.NewGuid())
            .Options);

        var dept = new Department { Name = "Sales", Code = "SLS", IsActive = true };
        var emp = new Employee
        {
            FirstName = "Kunal",
            LastName = "Desai",
            EmployeeCode = "EMP-5001",
            Email = "kunal@test.local",
            DepartmentId = dept.Id,
            JobTitle = "Sales Exec",
            JoinDate = new DateOnly(2025, 1, 1),
            Status = EmploymentStatus.Active,
        };
        db.Departments.Add(dept);
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        Assert.False(emp.MobilePunchAllowed);

        var uow = new UnitOfWork(db);
        var empUser = new StubUser(emp.Id, "kunal@test.local", "Employee");
        var hrUser = new StubUser(null, "hr@test.local", "HrManager");

        var attSvc = new AttendanceService(uow, empUser);
        var empSvcAsEmployee = new EmployeeService(uow, empUser, new StubHasher());
        var empSvcAsHr = new EmployeeService(uow, hrUser, new StubHasher());

        // 1. Mobile punch is blocked by default
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            attSvc.RecordPunchAsync(new CreatePunchRequest(emp.Id, "ClockIn", "On field", "Mobile App")));

        // 1b. Spoofing Device = "Web" with a mobile User-Agent header is STILL blocked
        var mobileUaUser = new StubUser(emp.Id, "kunal@test.local", "Employee", "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Mobile/15E148");
        var mobileUaAttSvc = new AttendanceService(uow, mobileUaUser);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            mobileUaAttSvc.RecordPunchAsync(new CreatePunchRequest(emp.Id, "ClockIn", "Spoofed device", "Web")));

        // 1c. Spoofing Device/Note = "HR Console" as an Employee does NOT bypass self-service rules
        await Assert.ThrowsAsync<ConflictException>(() =>
            attSvc.RecordPunchAsync(new CreatePunchRequest(emp.Id, "ClockOut", "HR Console", "HR Console")));

        // 2. Non-HR cannot grant mobile punch access
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            empSvcAsEmployee.SetMobilePunchAccessAsync(emp.Id, true, "Self-approve"));

        // 3. HR grants mobile punch access -> logged with actor & reason
        var updated = await empSvcAsHr.SetMobilePunchAccessAsync(emp.Id, true, "Field sales duty");
        Assert.True(updated.MobilePunchAllowed);
        Assert.Contains("hr@test.local", updated.MobilePunchAuditLog ?? string.Empty);
        Assert.Contains("Field sales duty", updated.MobilePunchAuditLog ?? string.Empty);

        // 4. Mobile punch now succeeds
        var punch = await attSvc.RecordPunchAsync(new CreatePunchRequest(emp.Id, "ClockIn", "On field", "Mobile App"));
        Assert.Equal("ClockIn", punch.PunchType);
    }

    private sealed class StubUser : ICurrentUser
    {
        private readonly string _role;
        public StubUser(Guid? empId, string email, string role, string? userAgent = null)
        {
            EmployeeId = empId;
            Email = email;
            _role = role;
            ClientUserAgent = userAgent;
            UserId = Guid.NewGuid();
        }
        public Guid? UserId { get; }
        public Guid? EmployeeId { get; }
        public string? Email { get; }
        public string? Role => _role;
        public bool IsAuthenticated => true;
        public Guid? CompanyId => null;
        public string? ClientUserAgent { get; }
        public bool IsInRole(string role) => string.Equals(_role, role, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubHasher : IPasswordHasher
    {
        public string Hash(string password) => "HASH:" + password;
        public bool Verify(string password, string hash) => hash == "HASH:" + password;
    }
}
