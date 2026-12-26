using System.ComponentModel.DataAnnotations;
using Hrms.Domain.Enums;

namespace Hrms.Application.DTOs;

public sealed record LeaveTypeDto(
    Guid Id,
    string Name,
    int MaxDaysPerYear,
    bool IsPaid,
    string Color,
    string? Description);

public sealed record SaveLeaveTypeRequest(
    [Required, MaxLength(80)] string Name,
    [Range(0, 365)] int MaxDaysPerYear,
    bool IsPaid,
    string Color,
    string? Description);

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
    bool IsHalfDay = false);

public sealed record CreateLeaveRequest(
    Guid? EmployeeId,
    [Required] Guid LeaveTypeId,
    DateOnly FromDate,
    DateOnly ToDate,
    [Required(ErrorMessage = "Enter the reason first"), MaxLength(500)] string Reason,
    bool IsHalfDay = false);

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
    bool IsUnlimited = false);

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
