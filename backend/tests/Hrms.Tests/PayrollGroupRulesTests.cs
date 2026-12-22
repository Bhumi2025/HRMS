using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Tests;

public sealed class PayrollGroupRulesTests
{
    [Fact]
    public async Task PayrollGroup_SupportsAmountOrPercentageOnBasicOrGross_AndEffectiveDate()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("pg-c11-" + Guid.NewGuid())
            .Options);

        var dept = new Department { Name = "Engineering", Code = "ENG", IsActive = true };
        db.Departments.Add(dept);
        db.CompanySettings.Add(new CompanySettings { CompanyName = "Test Co", WorkingDaysPerWeek = 5.0m });

        var empBasic = new Employee
        {
            FirstName = "A", LastName = "One", EmployeeCode = "E1", Email = "e1@t.local",
            DepartmentId = dept.Id, JobTitle = "Dev", JoinDate = new DateOnly(2025, 1, 1),
            BasicSalary = 40000m, HousingAllowance = 10000m, Status = EmploymentStatus.Active,
            AccountNumber = "1234567890", IfscCode = "HDFC0000001",
        };
        var empGross = new Employee
        {
            FirstName = "B", LastName = "Two", EmployeeCode = "E2", Email = "e2@t.local",
            DepartmentId = dept.Id, JobTitle = "Dev", JoinDate = new DateOnly(2025, 1, 1),
            BasicSalary = 40000m, HousingAllowance = 10000m, Status = EmploymentStatus.Active,
            AccountNumber = "1234567891", IfscCode = "HDFC0000001",
        };
        var empAmt = new Employee
        {
            FirstName = "C", LastName = "Three", EmployeeCode = "E3", Email = "e3@t.local",
            DepartmentId = dept.Id, JobTitle = "Dev", JoinDate = new DateOnly(2025, 1, 1),
            BasicSalary = 40000m, HousingAllowance = 10000m, Status = EmploymentStatus.Active,
            AccountNumber = "1234567892", IfscCode = "HDFC0000001",
        };
        db.Employees.AddRange(empBasic, empGross, empAmt);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var svc = new PayrollService(uow);

        // Invalid deduction type rejected
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateGroupAsync(new SavePayrollGroupRequest(
            "Bad", "BAD", null, DeductionPercent: 10, DeductionType: "Invalid")));

        // 10% of Basic (40,000 * 10% = 4,000)
        var gBasic = await svc.CreateGroupAsync(new SavePayrollGroupRequest(
            "Basic 10%", "BAS10", null, DeductionPercent: 10, EmployeeIds: new[] { empBasic.Id },
            DeductionType: "Percentage", PercentageBase: "Basic", EffectiveFrom: new DateOnly(2026, 1, 1)));
        Assert.Equal("Basic", gBasic.PercentageBase);

        // 10% of Gross (50,000 * 10% = 5,000)
        var gGross = await svc.CreateGroupAsync(new SavePayrollGroupRequest(
            "Gross 10%", "GRS10", null, DeductionPercent: 10, EmployeeIds: new[] { empGross.Id },
            DeductionType: "Percentage", PercentageBase: "Gross", EffectiveFrom: new DateOnly(2026, 1, 1)));
        Assert.Equal("Gross", gGross.PercentageBase);

        // Fixed Amount 2,500
        var gAmt = await svc.CreateGroupAsync(new SavePayrollGroupRequest(
            "Fixed 2500", "FIX25", null, DeductionPercent: 0, EmployeeIds: new[] { empAmt.Id },
            DeductionType: "Amount", DeductionAmount: 2500m, EffectiveFrom: new DateOnly(2026, 1, 1)));
        Assert.Equal("Amount", gAmt.DeductionType);
        Assert.Equal(2500m, gAmt.DeductionAmount);

        var preview = await svc.GetRunPreviewAsync(2, 2026);
        var rowBasic = preview.Rows.Single(r => r.EmployeeId == empBasic.Id);
        var rowGross = preview.Rows.Single(r => r.EmployeeId == empGross.Id);
        var rowAmt = preview.Rows.Single(r => r.EmployeeId == empAmt.Id);

        Assert.Equal(4000m, rowBasic.GroupReductionAmount);
        Assert.Equal(5000m, rowGross.GroupReductionAmount);
        Assert.Equal(2500m, rowAmt.GroupReductionAmount);

        // Before EffectiveFrom (Dec 2025): group rule does not apply
        var previewBefore = await svc.GetRunPreviewAsync(12, 2025);
        Assert.Equal(0m, previewBefore.Rows.Single(r => r.EmployeeId == empAmt.Id).GroupReductionAmount);
    }
}
