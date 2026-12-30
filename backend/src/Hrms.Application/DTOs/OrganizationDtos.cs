using System.ComponentModel.DataAnnotations;
using Hrms.Application.Common;
using Hrms.Domain.Enums;

namespace Hrms.Application.DTOs;

public sealed record DepartmentDto(Guid Id, string Name, string Code, string? Description, bool IsActive, int EmployeeCount);

public sealed record SaveDepartmentRequest(
    [Required, MaxLength(80)] string Name,
    [Required, MaxLength(20)] string Code,
    [MaxLength(250)] string? Description,
    bool IsActive = true);

public sealed record DesignationDto(Guid Id, string Name, string Grade, Guid? DepartmentId, string? Department, string? Description, int EmployeeCount = 0);

public sealed record SaveDesignationRequest(
    [Required, MaxLength(80)] string Name,
    [MaxLength(10)] string? Grade,
    Guid? DepartmentId,
    [MaxLength(250)] string? Description);

public sealed record BranchDto(Guid Id, string Name, string Location, string ManagerName, int EmployeeCount, bool IsActive,
    string? City = null, string? State = null, string? StateCode = null, string? Country = null, string? CountryCode = null);

public sealed record SaveBranchRequest(
    [Required, MaxLength(80)] string Name,
    [Required, MaxLength(120)] string Location,
    [Required, MaxLength(120)] string ManagerName,
    int EmployeeCount,
    [MaxLength(80)] string? City = null,
    [MaxLength(80)] string? State = null,
    [StateCode] string? StateCode = null,
    [MaxLength(80)] string? Country = null,
    [CountryCode] string? CountryCode = null);

public sealed record HolidayDto(
    Guid Id,
    string Name,
    DateOnly Date,
    string DayLabel,
    string Type = "Holiday",
    Guid? HolidayTemplateId = null,
    string? TemplateName = null,
    string? Description = null,
    string? Icon = null,
    DateOnly? EndDate = null,
    Guid? DepartmentId = null,
    string? DepartmentName = null,
    Guid? BranchId = null,
    string? BranchName = null,
    string? Location = null);

public sealed record SaveHolidayRequest(
    [Required, MaxLength(120)] string Name,
    DateOnly Date,
    HolidayType Type = HolidayType.National,
    Guid? HolidayTemplateId = null,
    string? Description = null,
    string? Icon = null,
    DateOnly? EndDate = null,
    Guid? DepartmentId = null,
    Guid? BranchId = null,
    [MaxLength(120)] string? Location = null);

public sealed record HolidayTemplateDto(
    Guid Id,
    string Name,
    string? Description,
    bool IsDefault,
    int HolidayCount,
    int AssignmentCount,
    IReadOnlyList<HolidayDto>? Holidays = null);

public sealed record SaveHolidayTemplateRequest(
    [Required, MaxLength(80)] string Name,
    [MaxLength(250)] string? Description,
    bool IsDefault = false);

public sealed record HolidayTemplateAssignmentDto(
    Guid Id,
    Guid HolidayTemplateId,
    string TemplateName,
    Guid? DepartmentId,
    string? DepartmentName,
    Guid? BranchId,
    string? BranchName,
    Guid? EmployeeId,
    string? EmployeeName);

public sealed record SaveHolidayTemplateAssignmentRequest(
    Guid HolidayTemplateId,
    Guid? DepartmentId,
    Guid? BranchId,
    Guid? EmployeeId);

public sealed record ShiftDto(
    Guid Id,
    string Name,
    string StartTime,
    string EndTime,
    int DailyHours,
    string WorkingDays,
    int? MonthlyWeekOffDay = null,
    string? MonthlyWeekOffWeeks = null,
    Guid? DefaultPayrollGroupId = null,
    string? DefaultPayrollGroupName = null,
    int LateGraceMinutes = 15,
    IReadOnlyList<WeekOffRuleDto>? WeekOffRules = null);

/// <param name="Day">0 (Sunday) to 6 (Saturday).</param>
/// <param name="Weeks">Weeks of the month, 1 to 5.</param>
public sealed record WeekOffRuleDto(int Day, IReadOnlyList<int> Weeks);

public sealed record SaveShiftRequest(
    [Required, MaxLength(80)] string Name,
    TimeOnly StartTime,
    TimeOnly EndTime,
    [Range(1, 24)] int DailyHours,
    [Required, MaxLength(60)] string WorkingDays,
    int? MonthlyWeekOffDay = null,
    [MaxLength(20)] string? MonthlyWeekOffWeeks = null,
    Guid? DefaultPayrollGroupId = null,
    [Range(0, 240)] int? LateGraceMinutes = null,
    [MaxLength(7)] IReadOnlyList<WeekOffRuleDto>? WeekOffRules = null);
