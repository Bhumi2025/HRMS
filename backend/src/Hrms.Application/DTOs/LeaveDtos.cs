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
    [Range(1, 365)] int MaxDaysPerYear,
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
    int Days,
    string Reason,
    string Status,
    DateTime SubmittedAtUtc,
    string SubmittedLabel,
    string? DecisionNote = null,
    DateTime? DecidedAtUtc = null);

public sealed record CreateLeaveRequest(
    Guid? EmployeeId,
    [Required] Guid LeaveTypeId,
    DateOnly FromDate,
    DateOnly ToDate,
    [Required(ErrorMessage = "Enter the reason first"), MaxLength(500)] string Reason);

public sealed record LeaveDecisionRequest(string? Note);

public sealed record LeaveBalanceDto(string Type, int Balance, int Total, int Used, string Color, Guid? LeaveTypeId = null, int AdjustedDays = 0);

public sealed record EmployeeLeaveBalanceRowDto(
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    string Department,
    IReadOnlyList<LeaveBalanceDto> Balances);

public sealed record AdjustLeaveBalanceRequest(
    [Required] Guid EmployeeId,
    [Required] Guid LeaveTypeId,
    [Range(-365, 365)] int AdjustedDays,
    [MaxLength(250)] string? Reason,
    int? Year = null);

public sealed record LeaveSummaryDto(
    int TotalRequests,
    int PendingRequests,
    int ApprovedRequests,
    int RejectedRequests,
    int OnLeaveToday);
