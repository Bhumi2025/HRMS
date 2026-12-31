using System.ComponentModel.DataAnnotations;
using Hrms.Domain.Enums;

namespace Hrms.Application.DTOs;

public sealed record LeaveTypeDto(
    Guid Id,
    string Name,
    int MaxDaysPerYear,
    bool IsPaid,
    string Color,
    string? Description,
    string CreditFrequency = "Yearly",
    decimal CarryForwardMaxDays = 0,
    decimal? MaxBalance = null,
    int? CarryForwardFromYear = null);

public sealed record SaveLeaveTypeRequest(
    [Required, MaxLength(80)] string Name,
    [Range(0, 365)] int MaxDaysPerYear,
    bool IsPaid,
    string Color,
    string? Description,
    string CreditFrequency = "Yearly",
    [Range(0, 365)] decimal CarryForwardMaxDays = 0,
    [Range(0.5, 1000)] decimal? MaxBalance = null);

public sealed record LeaveRequestDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeName,
    string EmployeeInitials,
    string LeaveType,
    DateOnly FromDate,
    DateOnly ToDate,
    decimal Days,
    string Reason,
    string Status,
    DateTime SubmittedAtUtc,
    string SubmittedLabel,
    string? DecisionNote = null,
    DateTime? DecidedAtUtc = null,
    bool IsHalfDay = false,
    string? HalfDaySession = null,
    Guid? LeaveTypeId = null,
    string? ChangeLog = null);

public sealed record CreateLeaveRequest(
    Guid? EmployeeId,
    [Required] Guid LeaveTypeId,
    DateOnly FromDate,
    DateOnly ToDate,
    [Required(ErrorMessage = "Enter the reason first"), MaxLength(500)] string Reason,
    bool IsHalfDay = false,
    string? HalfDaySession = null);

public sealed record UpdateLeaveRequest(
    [Required] Guid LeaveTypeId,
    DateOnly FromDate,
    DateOnly ToDate,
    [Required(ErrorMessage = "Enter the reason first"), MaxLength(500)] string Reason,
    bool IsHalfDay = false,
    string? HalfDaySession = null);

public sealed record LeaveDecisionRequest(string? Note);

public sealed record LeaveBalanceDto(
    string Type,
    decimal Balance,
    decimal Total,
    decimal Used,
    string Color,
    int BaseQuota = 0,
    int Adjustments = 0,
    Guid? LeaveTypeId = null,
    bool IsPaid = true,
    bool IsUnlimited = false,
    decimal CarriedForward = 0,
    decimal Credited = 0,
    int Year = 0,
    decimal UsedNextYear = 0);

/// <summary>How many days a leave really takes: holidays and the employee's own week offs are not counted.</summary>
public sealed record LeaveDaysDto(
    int TotalDays, int HolidayDays, int WeekOffDays, int LeaveDays, bool AllHolidays, IReadOnlyList<string> OverlappingHolidayLabels);

public sealed record AdjustLeaveBalanceRequest(
    [Required] Guid EmployeeId,
    [Required] Guid LeaveTypeId,
    [Range(2000, 2100)] int Year,
    [Range(-365, 365)] int Days,
    [Required, MaxLength(500)] string Reason);

public sealed record EmployeeLeaveBalanceSummaryDto(
    Guid EmployeeId,
    string EmployeeCode,
    string FullName,
    string Department,
    IReadOnlyList<LeaveBalanceDto> Balances);

public sealed record LeaveSummaryDto(
    int TotalRequests,
    int PendingRequests,
    int ApprovedRequests,
    int RejectedRequests,
    int OnLeaveToday);
