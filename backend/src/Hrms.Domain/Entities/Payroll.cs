using Hrms.Domain.Common;
using Hrms.Domain.Enums;

namespace Hrms.Domain.Entities;

/// <summary>A payroll cycle (one month) covering all employees.</summary>
public class PayrollRun : BaseEntity
{
    public int Month { get; set; }

    public int Year { get; set; }

    public DateOnly PayDate { get; set; }

    public PaymentMode PaymentMethod { get; set; } = PaymentMode.BankTransfer;

    public PayrollStatus Status { get; set; } = PayrollStatus.Processing;

    public int EmployeeCount { get; set; }

    public decimal TotalGross { get; set; }

    public decimal TotalAllowances { get; set; }

    public decimal TotalDeductions { get; set; }

    public decimal TotalNet { get; set; }

    public decimal ReductionPercent { get; set; }

    public DateTime? ProcessedAtUtc { get; set; }

    public DateTime? FinalizedAtUtc { get; set; }

    public string? ReopenAuditLog { get; set; }

    public ICollection<Payslip> Payslips { get; set; } = new List<Payslip>();
}

/// <summary>Per-employee payslip generated for a payroll run.</summary>
public class Payslip : BaseEntity
{
    public Guid PayrollRunId { get; set; }

    public PayrollRun? PayrollRun { get; set; }

    public Guid EmployeeId { get; set; }

    public Employee? Employee { get; set; }

    public int Month { get; set; }

    public int Year { get; set; }

    public decimal BasicSalary { get; set; }

    public decimal Allowances { get; set; }

    public decimal Deductions { get; set; }

    public decimal NetPay { get; set; }

    public decimal ReductionPercent { get; set; }

    public int WorkingDays { get; set; }

    /// <summary>Paid leave days in the month. Null on payslips made before this was recorded.</summary>
    public decimal? PaidLeaveDays { get; set; }

    /// <summary>Days not paid: unpaid leave plus absence. Null on older payslips.</summary>
    public decimal? UnpaidDays { get; set; }

    /// <summary>The part of <see cref="Deductions"/> that is for unpaid days. Null on older payslips.</summary>
    public decimal? UnpaidDeduction { get; set; }

    public PayrollStatus Status { get; set; } = PayrollStatus.Processed;

    public DateOnly PayDate { get; set; }
}

/// <summary>Configurable payroll / salary group with optional percentage deduction.</summary>
public class PayrollGroup : BaseEntity
{
    public string Name { get; set; } = string.Empty;

    public string Code { get; set; } = string.Empty;

    public string? Description { get; set; }

    public decimal DeductionPercent { get; set; }

    public string DeductionType { get; set; } = "Percentage";

    public decimal DeductionAmount { get; set; }

    public string PercentageBase { get; set; } = "Gross";

    public DateOnly? EffectiveFrom { get; set; }

    public decimal DefaultBasicSalary { get; set; }

    public string PayFrequency { get; set; } = "Monthly";

    public bool IsActive { get; set; } = true;
}
