using System.ComponentModel.DataAnnotations;

namespace Hrms.Application.DTOs;

public sealed record AttendanceRecordDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeName,
    string EmployeeInitials,
    DateOnly Date,
    string? CheckIn,
    string? CheckOut,
    int BreakMinutes,
    decimal WorkHours,
    string Status);

public sealed record RegularizationDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeName,
    string Reason,
    DateOnly Date,
    string InTime,
    string OutTime,
    string Status,
    string SubmittedLabel,
    string? DayType = null);

public sealed record CreateRegularizationRequest(
    Guid? EmployeeId,
    DateOnly Date,
    TimeOnly InTime,
    TimeOnly OutTime,
    [Required, MaxLength(500)] string Reason,
    string? DayType = null);

public sealed record AttendanceSummaryDto(int Present, int Absent, int Late, int OnLeave);

public sealed record MonthlyMusterDayDto(
    DateOnly Date,
    string DayLabel,
    string? CheckIn,
    string? CheckOut,
    decimal WorkHours,
    string Status,
    int BreakMinutes = 0,
    IReadOnlyList<EmployeePunchDto>? Punches = null,
    bool IsWeekOff = false,
    string? ShiftName = null,
    string? LocationName = null,
    bool IsEarlyOut = false);

public sealed record RegularizationDecisionRequest(string? Note = null);

public sealed record EmployeePunchDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeName,
    string EmployeeCode,
    DateTime PunchTime,
    string PunchType,
    string? Note,
    string? Device,
    double? Latitude = null,
    double? Longitude = null,
    double? DistanceMeters = null,
    string? VerificationStatus = null);

public sealed record CentralizedPunchRequest(
    Guid EmployeeId,
    string PunchType,
    double Latitude,
    double Longitude,
    float[]? FaceDescriptor = null,
    string? PhotoSnapshot = null,
    double? MatchScore = null);

public sealed record CentralizedPunchResultDto(
    bool Success,
    string Message,
    Guid EmployeeId,
    string EmployeeName,
    string EmployeeCode,
    string PunchType,
    DateTime PunchTime,
    double Latitude,
    double Longitude,
    double DistanceMeters,
    bool WithinGeofence,
    double MatchScore,
    bool FaceVerified,
    string Status);

public sealed record CreatePunchRequest(
    Guid? EmployeeId,
    string PunchType,
    string? Note,
    string? Device,
    DateOnly? PunchDate = null,
    TimeOnly? PunchTime = null,
    float[]? FaceDescriptor = null,
    double? Latitude = null,
    double? Longitude = null);

public sealed record CreateManualAttendanceRequest(
    Guid EmployeeId,
    DateOnly Date,
    TimeOnly? CheckIn,
    TimeOnly? CheckOut,
    string Status,
    [Required, MaxLength(500)] string Reason,
    int? BreakMinutes = null);

public sealed record DailyAttendanceCloseoutResult(
    DateOnly TargetDate,
    int ClosedIncompletePunches,
    int MarkedAbsentCount,
    int FinalizedAttendanceCount);


public sealed record EmployeePunchStatusDto(
    bool IsCheckedIn,
    DateTime? LastPunchTimeUtc,
    DateTime ServerTimeUtc,
    string CompanyTimeZone,
    string? FirstCheckInTime,
    decimal WorkedHoursToday,
    long WorkedSecondsToday,
    DateTime? CurrentCheckInTimeUtc,
    IReadOnlyList<EmployeePunchDto> TodayPunches,
    bool HasForgottenCheckOut,
    DateOnly? ForgottenCheckOutDate,
    string? RegularizationMessage,
    bool IsOnBreak = false,
    long BreakSecondsToday = 0,
    string? ShiftName = null,
    string? ShiftTiming = null);

public sealed record AttendancePersonDto(
    Guid EmployeeId,
    string EmployeeName,
    string EmployeeCode,
    string Department,
    string? Designation,
    string? CheckInTime,
    string? LeaveReason,
    string? CheckOutTime = null,
    decimal WorkHours = 0,
    string? Status = null,
    bool IsEarlyOut = false);

/// <summary>One page of the daily punch log. The counts are for the whole day, whatever the search or filter.</summary>
public sealed record DailyAttendancePageDto(
    int PresentCount,
    int AbsentCount,
    int OnLeaveCount,
    int LateCount,
    IReadOnlyList<AttendancePersonDto> Items,
    int Total,
    int Page,
    int PageSize,
    int OnTimeCount = 0,
    int EarlyOutCount = 0);

public sealed record TodayAttendanceOverviewDto(
    int TotalEmployees,
    int PresentCount,
    int AbsentCount,
    int OnLeaveCount,
    int LateCount,
    IReadOnlyList<AttendancePersonDto> Present,
    IReadOnlyList<AttendancePersonDto> Absent,
    IReadOnlyList<AttendancePersonDto> OnLeave,
    IReadOnlyList<AttendancePersonDto> Late,
    int OnTimeCount = 0,
    int EarlyOutCount = 0,
    IReadOnlyList<AttendancePersonDto>? Off = null);

/// <summary>One punch in a batch submitted by a capture source (e.g. the face terminal).</summary>
public sealed record PunchBatchItem(
    string EmployeeCode,
    DateTime PunchTime,
    string? PunchType,
    string? DeviceName,
    string? Note,
    double? Latitude = null,
    double? Longitude = null,
    double? DistanceMeters = null,
    string? VerificationStatus = null);

/// <summary>A batch of punches captured by a device/source and pushed to the API.</summary>
public sealed record PunchBatchRequest(
    string DeviceSerial,
    string? DeviceLocation,
    IReadOnlyList<PunchBatchItem> Punches);

public sealed record PunchBatchResult(
    bool Success,
    int TotalReceived,
    int ProcessedCount,
    int IgnoredDuplicates,
    IReadOnlyList<string> UnmatchedCodes,
    string Message);

public sealed record EnrolledFaceDto(
    Guid EmployeeId,
    string EmployeeCode,
    string FullName,
    string Department,
    string? AvatarUrl,
    string FaceDescriptor,
    DateTime? EnrolledAtUtc);

public sealed record EnrollFaceRequest(
    [Required] string FaceDescriptor,
    string? FacePhotoUrl);

public sealed record FacePunchRequest(
    string? EmployeeCode,
    Guid? EmployeeId,
    string? PunchType,
    double? Confidence,
    string? Device,
    string? SnapshotBase64,
    double? Latitude = null,
    double? Longitude = null,
    float[]? FaceDescriptor = null);

public sealed record FacePunchResultDto(
    bool Success,
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    string PunchType,
    DateTime PunchTime,
    string Status,
    string Message);

/// <param name="Preview">True only counts what would change, for the confirmation step.</param>
/// <param name="IncludeDaysOff">Also change holidays and weekly offs, which are skipped otherwise.</param>
public sealed record BulkAttendanceRequest(
    [Required] IReadOnlyList<Guid> EmployeeIds,
    [Required] IReadOnlyList<DateOnly> Dates,
    [Required] string Action,
    [Required, MaxLength(500)] string Reason,
    bool Preview = false,
    bool IncludeDaysOff = false);

public sealed record BulkAttendanceChangeDto(string EmployeeCode, string EmployeeName, DateOnly Date, string OldStatus, string NewStatus);

public sealed record BulkAttendanceSkipDto(string EmployeeCode, string EmployeeName, DateOnly Date, string Why);

public sealed record BulkAttendanceResultDto(
    bool Preview,
    string Action,
    int EmployeeCount,
    int AppliedCount,
    int SkippedCount,
    IReadOnlyList<BulkAttendanceChangeDto> Changes,
    IReadOnlyList<BulkAttendanceSkipDto> Skipped);

public sealed record BulkAttendanceHistoryDto(
    Guid Id,
    string Action,
    string Reason,
    DateOnly FromDate,
    DateOnly ToDate,
    int EmployeeCount,
    int AppliedCount,
    int SkippedCount,
    string DoneBy,
    DateTime CreatedAtUtc);
