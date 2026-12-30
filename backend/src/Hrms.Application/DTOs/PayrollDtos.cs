using System.ComponentModel.DataAnnotations;
using Hrms.Domain.Enums;

namespace Hrms.Application.DTOs;

public sealed record PayrollRunDto(
    Guid Id,
    int Month,
    int Year,
    DateOnly PayDate,
    string Status,
    int EmployeeCount,
    decimal TotalGross,
    decimal TotalAllowances,
    decimal TotalDeductions,
    decimal TotalNet,
    decimal ReductionPercent = 0m);

public sealed record PayslipDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeName,
    string Department,
    int Month,
    int Year,
    decimal BasicSalary,
    decimal Allowances,
    decimal Deductions,
    decimal NetPay,
    int WorkingDays,
    string Status,
    DateOnly PayDate,
    string? EmployeeCode = null,
    string? Designation = null,
    string? BankName = null,
    string? AccountNumber = null,
    string? IfscCode = null,
    int WorkedDays = 0,
    decimal PaidLeaveDays = 0,
    decimal UnpaidDays = 0,
    int WeeklyOffDays = 0,
    string? Email = null,
    decimal ReductionPercent = 0m,
    decimal UnpaidDeduction = 0m);

public sealed record RunPayrollEmployeeOverrideRequest(
    Guid EmployeeId,
    [Range(0, 100000000)] decimal BasicSalary,
    [Range(0, 100)] decimal ReductionPercent,
    [Range(0, 100000000)] decimal Bonus = 0,
    [Range(0, 100000000)] decimal ExtraDeductions = 0);

public sealed record RunPayrollRequest(
    [Range(1, 12)] int Month,
    [Range(2000, 2100)] int Year,
    DateOnly? PayDate = null,
    PaymentMode PaymentMethod = PaymentMode.BankTransfer,
    [Range(0, 100)] decimal? ReductionPercent = 0,
    IReadOnlyList<RunPayrollEmployeeOverrideRequest>? Overrides = null,
    bool DeductUnrecordedDays = false);

public sealed record PayrollRunPreviewRowDto(
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    string JobTitle,
    string Department,
    string? PayrollGroupName,
    decimal BasicSalary,
    decimal ReductionPercent,
    int WorkingDays,
    decimal PaidLeaveDays,
    decimal UnpaidLeaveDays,
    decimal UnpaidDeduction,
    decimal GroupReductionAmount,
    decimal Bonus,
    decimal ExtraDeductions,
    decimal TotalDeductions,
    decimal NetSalary,
    decimal Allowances = 0m,
    decimal MonthDays = 0m,
    decimal EmployedDays = 0m,
    decimal AbsentDays = 0m,
    decimal NoRecordDays = 0m,
    decimal LossOfPayDays = 0m,
    string DeductionType = "Percentage",
    decimal DeductionAmount = 0m,
    string PercentageBase = "Gross");

public sealed record PayrollRunPreviewDto(
    int Month,
    int Year,
    bool CanRun,
    string? BlockReason,
    int WorkingDaysInMonth,
    int HolidayCount,
    decimal DefaultReductionPercent,
    IReadOnlyList<PayrollRunPreviewRowDto> Rows,
    int Total = 0,
    decimal TotalGross = 0,
    decimal TotalDeductions = 0,
    decimal TotalNet = 0);

public sealed record PayrollSummaryDto(
    decimal GrossPayroll,
    decimal TotalAllowances,
    decimal TotalDeductions,
    decimal NetPayable,
    int EmployeeCount,
    decimal BasicSalary = 0m);

public sealed record PayrollPreflightCheckDto(
    bool CanRun,
    int PendingLeavesCount,
    string Message,
    IReadOnlyList<string> PendingEmployeeNames,
    int MissingBankDetailsCount = 0,
    IReadOnlyList<string>? MissingBankEmployeeNames = null);

public sealed record SendPayslipsRequest(
    IReadOnlyList<Guid> EmployeeIds,
    int Month,
    int Year,
    string? CustomMessage = null);

public sealed record SendPayslipsResultDto(
    int TotalRequested,
    int SuccessfullySent,
    string Message);

public sealed record ReopenPayrollRunRequest(
    [Required, MaxLength(500)] string Reason);

public sealed record PayrollGroupDto(
    Guid Id,
    string Name,
    string Code,
    string? Description,
    decimal DefaultBasicSalary,
    string PayFrequency,
    bool IsActive,
    int EmployeeCount = 0,
    decimal DeductionPercent = 0m,
    IReadOnlyList<Guid>? EmployeeIds = null,
    string DeductionType = "Percentage",
    decimal DeductionAmount = 0m,
    string PercentageBase = "Gross",
    DateOnly? EffectiveFrom = null);

public sealed record SavePayrollGroupRequest(
    [Required, MaxLength(100)] string Name,
    [Required, MaxLength(30)] string Code,
    [MaxLength(300)] string? Description,
    [Range(0, 100000000)] decimal DefaultBasicSalary = 0,
    [MaxLength(30)] string PayFrequency = "Monthly",
    bool IsActive = true,
    [Range(0, 100)] decimal DeductionPercent = 0,
    IReadOnlyList<Guid>? EmployeeIds = null,
    [MaxLength(20)] string DeductionType = "Percentage",
    [Range(0, 100000000)] decimal DeductionAmount = 0,
    [MaxLength(20)] string PercentageBase = "Gross",
    DateOnly? EffectiveFrom = null);
