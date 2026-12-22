using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Tests;

public sealed class ReportsTests
{
    [Fact]
    public async Task Reports_PayrollDetailAndMusterSummary_FilterByDeptEmployeeMonthYear_AndComputePayableDays()
    {
        var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("rep-c15-" + Guid.NewGuid())
            .Options);

        var eng = new Department { Name = "Engineering", Code = "ENG", IsActive = true };
        var hr = new Department { Name = "HR", Code = "HR", IsActive = true };
        db.Departments.AddRange(eng, hr);
        db.CompanySettings.Add(new CompanySettings { CompanyName = "Test Co", WorkingDaysPerWeek = 5.0m, TimeZone = "Asia/Kolkata" });

        var emp1 = new Employee
        {
            FirstName = "Ananya", LastName = "Roy", EmployeeCode = "EMP-9001", Email = "ananya@test.local",
            DepartmentId = eng.Id, JobTitle = "Dev", JoinDate = new DateOnly(2025, 1, 1),
            BasicSalary = 50000m, Status = EmploymentStatus.Active,
        };
        var emp2 = new Employee
        {
            FirstName = "Raj", LastName = "Mehta", EmployeeCode = "EMP-9002", Email = "raj@test.local",
            DepartmentId = hr.Id, JobTitle = "HR", JoinDate = new DateOnly(2025, 1, 1),
            BasicSalary = 40000m, Status = EmploymentStatus.Active,
        };
        db.Employees.AddRange(emp1, emp2);

        var run = new PayrollRun { Month = 2, Year = 2026, PayDate = new DateOnly(2026, 2, 28), Status = PayrollStatus.Processed };
        db.PayrollRuns.Add(run);
        db.Payslips.AddRange(
            new Payslip { PayrollRunId = run.Id, EmployeeId = emp1.Id, Month = 2, Year = 2026, BasicSalary = 50000m, Allowances = 2000m, Deductions = 5000m, NetPay = 47000m, Status = PayrollStatus.Processed },
            new Payslip { PayrollRunId = run.Id, EmployeeId = emp2.Id, Month = 2, Year = 2026, BasicSalary = 40000m, Allowances = 0m, Deductions = 2000m, NetPay = 38000m, Status = PayrollStatus.Processed });

        db.AttendanceRecords.Add(new AttendanceRecord
        {
            EmployeeId = emp1.Id,
            Date = new DateOnly(2026, 2, 2),
            CheckIn = new TimeOnly(9, 0),
            CheckOut = new TimeOnly(18, 0),
            WorkHours = 8m,
            Status = AttendanceStatus.Present,
        });
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var svc = new ReportService(uow);

        // Payroll detail filtered by department Engineering
        var engPayroll = await svc.PayrollDetailAsync(2, 2026, eng.Id, null);
        Assert.Single(engPayroll);
        Assert.Equal("Ananya Roy", engPayroll[0].EmployeeName);
        Assert.Equal(52000m, engPayroll[0].GrossPay);
        Assert.Equal(5000m, engPayroll[0].Deductions);
        Assert.Equal(47000m, engPayroll[0].NetPay);

        // Muster filtered by Engineering for Feb 2026 (28 days)
        var muster = await svc.MusterSummaryAsync(2026, 2, null, eng.Id);
        Assert.Single(muster);
        Assert.Equal(1, muster[0].Present);
        Assert.Equal(28, muster[0].DailyStatuses?.Count);
        Assert.True(muster[0].PayableDays >= 1m);
    }
}
