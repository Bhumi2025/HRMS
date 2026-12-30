using System.ComponentModel.DataAnnotations;
using Hrms.Application.Common;
using Hrms.Domain.Enums;

namespace Hrms.Application.DTOs;

// ── Company settings ──
public sealed record CompanySettingsDto(
    string CompanyName,
    string? TradeLicense,
    string? Trn,
    string? Industry,
    int? FoundedYear,
    string? Website,
    string? Address,
    string? City,
    string? Country,
    string? Phone,
    string HrEmail,
    string? PayrollCurrency,
    string? LogoUrl,
    string? TimeZone,
    string? TaxNumberLabel,
    string? RegistrationNumberLabel,
    decimal WorkingDaysPerWeek = 5.0m,
    double? OfficeLatitude = null,
    double? OfficeLongitude = null,
    int? OfficeRadiusMeters = null,
    string? State = null,
    string? CountryCode = null,
    string? StateCode = null);

public sealed record SaveCompanySettingsRequest(
    [Required, MaxLength(160)] string CompanyName,
    [Required, EmailAddress] string HrEmail,
    [Required] string TimeZone,
    string? TradeLicense = null,
    string? Trn = null,
    string? Industry = null,
    int? FoundedYear = null,
    string? Website = null,
    string? Address = null,
    [MaxLength(80)] string? City = null,
    [MaxLength(80)] string? Country = null,
    string? Phone = null,
    string? PayrollCurrency = null,
    string? LogoUrl = null,
    string? TaxNumberLabel = null,
    string? RegistrationNumberLabel = null,
    [Range(1.0, 7.0)] decimal? WorkingDaysPerWeek = 5.0m,
    [Range(-90.0, 90.0)] double? OfficeLatitude = null,
    [Range(-180.0, 180.0)] double? OfficeLongitude = null,
    [Range(20, 5000)] int? OfficeRadiusMeters = null,
    bool UpdateOfficeLocation = false,
    [MaxLength(80)] string? State = null,
    [CountryCode] string? CountryCode = null,
    [StateCode] string? StateCode = null);

public sealed record CompanyLogoResponse(string LogoUrl);

// ── Tasks ──
public sealed record TaskDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeName,
    string Title,
    string? Description,
    DateOnly DueDate,
    string DueLabel,
    string Status,
    string Priority,
    string? AssignedBy);

public sealed record CreateTaskRequest(
    Guid? EmployeeId,
    [Required, MaxLength(160)] string Title,
    string? Description,
    DateOnly DueDate,
    TaskItemPriority Priority,
    string? AssignedBy);

public sealed record UpdateTaskStatusRequest(TaskItemStatus Status);

// ── Performance ──
public sealed record PerformanceMetricDto(string Name, int Score);

public sealed record PerformanceFeedbackDto(string FromName, string FromRole, string Message, string DateLabel, int Rating);

public sealed record PerformanceReviewDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeName,
    string Period,
    decimal OverallRating,
    int GoalsAchieved,
    int GoalsTotal,
    int FeedbackScore,
    string Rank,
    IReadOnlyList<PerformanceMetricDto> Metrics,
    IReadOnlyList<PerformanceFeedbackDto> Feedbacks);

// ── ERP ──
public sealed record ErpIntegrationDto(
    Guid Id,
    string Name,
    string Description,
    string Status,
    string LastSyncLabel,
    string IconKey);

public sealed record ErpSyncLogDto(Guid Id, string Message, string TimeLabel, bool Success);

public sealed record ErpOverviewDto(
    int ConnectedSystems,
    string LastSyncLabel,
    int SyncErrors,
    int RecordsSynced,
    IReadOnlyList<ErpIntegrationDto> Integrations,
    IReadOnlyList<ErpSyncLogDto> Logs);

// ── Notification preferences ──
public sealed record NotificationPreferenceDto(string Id, string Key, string Name, string Description, bool Enabled);

public sealed record UpdateNotificationPreferenceRequest(bool Enabled);

// ── Reports ──
public sealed record PayrollReportRowDto(
    string Month,
    int Employees,
    decimal Gross,
    decimal Allowances,
    decimal Deductions,
    decimal Net,
    string Status);

public sealed record PayrollDetailReportRowDto(
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    string Department,
    int Month,
    int Year,
    decimal BasicSalary,
    decimal Allowances,
    decimal GrossPay,
    decimal Deductions,
    decimal NetPay,
    string Status);

public sealed record AttendanceReportRowDto(
    string Employee,
    string Department,
    int Present,
    int Absent,
    int Late,
    decimal AverageHours,
    string Rating,
    decimal TotalHours = 0m,
    string? EmployeeCode = null);

public sealed record LeaveReportRowDto(
    string Employee,
    decimal AnnualUsed,
    decimal SickUsed,
    decimal EmergencyUsed,
    decimal UnpaidUsed,
    decimal Balance,
    decimal OtherUsed = 0,
    decimal TotalAllocated = 0,
    int Adjustments = 0,
    string? Department = null);

public sealed record DailyPunchReportRowDto(
    DateOnly Date,
    string EmployeeName,
    string EmployeeCode,
    string Department,
    string? CheckIn,
    string? CheckOut,
    int BreakMinutes,
    decimal WorkHours,
    string Status,
    int PunchCount,
    string Devices);

public sealed record MusterReportRowDto(
    string EmployeeName,
    string EmployeeCode,
    string Department,
    int Present,
    int Late,
    int HalfDay,
    int Absent,
    int Leave,
    int Weekend,
    int Holiday,
    decimal TotalHours,
    decimal PayableDays = 0m,
    IReadOnlyList<string>? DailyStatuses = null);

public sealed record OvertimeReportRowDto(
    string Employee,
    decimal Hours,
    string Rate,
    decimal Amount,
    string Status);

// ── Employee self-service dashboard ──
public sealed record EmployeeDashboardDto(
    Guid EmployeeId,
    string FullName,
    string Initials,
    string JobTitle,
    string Department,
    string Status,
    string DateLabel,
    string CheckInLabel,
    AttendanceSummaryDto AttendanceSummary,
    IReadOnlyList<LeaveBalanceDto> LeaveBalances,
    IReadOnlyList<RecentLeaveDto> RecentLeaves,
    IReadOnlyList<AnnouncementDto> Announcements,
    IReadOnlyList<HolidayDto> UpcomingHolidays,
    IReadOnlyList<ActivityDto> Activity,
    IReadOnlyList<AttendanceTrendPointDto> AttendanceTrend,
    decimal WorkingHoursThisWeek);
