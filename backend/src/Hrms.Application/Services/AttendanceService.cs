using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace Hrms.Application.Services;

public sealed class AttendanceService : IAttendanceService
{
    private readonly IUnitOfWork _uow;
    private readonly ICurrentUser _currentUser;
    private readonly ITenantContext? _tenantContext;
    private readonly FaceRecognitionOptions _faceOptions;
    private readonly TimeProvider _timeProvider;

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    public AttendanceService(
        IUnitOfWork uow,
        ICurrentUser currentUser,
        ITenantContext? tenantContext = null,
        IOptions<FaceRecognitionOptions>? faceOptions = null,
        TimeProvider? timeProvider = null)
    {
        _uow = uow;
        _currentUser = currentUser;
        _tenantContext = tenantContext;
        _faceOptions = faceOptions?.Value ?? new FaceRecognitionOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<AttendanceSummaryDto> GetSummaryAsync(CancellationToken ct = default)
    {
        var scope = _currentUser.TeamScope();
        var records = (await LoadLatestDayAsync(ct)).Where(r => scope is null || scope.Contains(r.EmployeeId)).ToList();
        return new AttendanceSummaryDto(
            records.Count(r => r.Status == AttendanceStatus.Present || r.Status == AttendanceStatus.HalfDay),
            records.Count(r => r.Status == AttendanceStatus.Absent),
            records.Count(r => r.Status == AttendanceStatus.Late),
            records.Count(r => r.Status == AttendanceStatus.OnLeave));
    }

    public async Task<IReadOnlyList<AttendanceRecordDto>> GetForEmployeeMonthAsync(
        Guid employeeId,
        int year,
        int month,
        CancellationToken ct = default)
    {
        _currentUser.EnsureCanViewEmployee(employeeId);
        var records = await _uow.Attendance.ListForEmployeeMonthAsync(employeeId, year, month, ct);
        return records.Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<AttendanceRecordDto>> GetTodayAsync(CancellationToken ct = default)
    {
        var scope = _currentUser.TeamScope();
        var records = await LoadLatestDayAsync(ct);
        return records.Where(r => scope is null || scope.Contains(r.EmployeeId)).Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<MonthlyMusterDayDto>> GetMusterAsync(
        Guid employeeId,
        int year,
        int month,
        CancellationToken ct = default)
    {
        _currentUser.EnsureCanViewEmployee(employeeId);
        var (tz, _, maxPunchDurationHours) = await GetCompanyTimeZoneAsync(ct);
        var settings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        var workingDaysPerWeek = settings?.WorkingDaysPerWeek ?? 5.0m;
        var first = new DateOnly(year, month, 1);
        var daysInMonth = DateTime.DaysInMonth(year, month);
        var lastDay = new DateOnly(year, month, daysInMonth);
        var records = await _uow.Attendance.ListForEmployeeMonthAsync(employeeId, year, month, ct);
        var byDate = records.GroupBy(r => r.Date).ToDictionary(g => g.Key, g => g.First());
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(UtcNow, tz));

        var leaves = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query().Where(l => l.EmployeeId == employeeId && l.Status == LeaveStatus.Approved && l.FromDate <= lastDay && l.ToDate >= first),
            ct);

        var emp = await _uow.Employees.GetWithDetailsAsync(employeeId, ct)
               ?? await _uow.Employees.GetByIdAsync(employeeId, ct);
        var empName = emp is null ? "—" : $"{emp.FirstName} {emp.LastName}".Trim();
        var empCode = emp?.EmployeeCode ?? "—";

        var holidays = (await _uow.Holidays.ToListAsync(
            _uow.Holidays.Query().Where(h => h.Date <= lastDay && (h.EndDate ?? h.Date) >= first),
            ct)).Where(h => OrganizationService.HolidayAppliesToEmployee(h, emp)).ToList();
        var holidayByDate = OrganizationService.ExpandHolidayMap(holidays, first, lastDay);

        var monthStartUtc = TimeZoneInfo.ConvertTimeToUtc(first.ToDateTime(TimeOnly.MinValue), tz);
        var monthEndUtc = TimeZoneInfo.ConvertTimeToUtc(lastDay.AddDays(1).ToDateTime(TimeOnly.MinValue), tz);

        var (maxAllowedHours, targetDailyHours, lateGraceMinutes, shiftStart, isOvernight) = GetShiftParameters(emp?.Shift, maxPunchDurationHours);
        var shiftTemplates = await _uow.ShiftTemplates.ToListAsync(
            _uow.ShiftTemplates.Query().OrderBy(t => t.Name), ct);
        var matchedTemplate = (emp?.DepartmentId is Guid empDeptId
                ? shiftTemplates.FirstOrDefault(t => t.DepartmentId == empDeptId)
                : null)
            ?? shiftTemplates.FirstOrDefault(t => t.IsDefault);
        var employeeShiftName = !string.IsNullOrWhiteSpace(emp?.Shift?.Name)
            ? emp!.Shift!.Name
            : matchedTemplate?.Name;
        var employeeLocationName = !string.IsNullOrWhiteSpace(emp?.Branch?.Name)
            ? emp!.Branch!.Name
            : (!string.IsNullOrWhiteSpace(settings?.City)
                ? settings!.City
                : (!string.IsNullOrWhiteSpace(emp?.City) ? emp!.City : "—"));

        var allMonthPunches = await _uow.Punches.ToListAsync(
            _uow.Punches.Query()
                .Where(p => p.EmployeeId == employeeId && p.PunchTime >= monthStartUtc && p.PunchTime < monthEndUtc)
                .OrderBy(p => p.PunchTime),
            ct);

        var punchesByDate = allMonthPunches
            .GroupBy(p => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(p.PunchTime, tz)))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<EmployeePunchDto>)g.Select(p => new EmployeePunchDto(
                p.Id,
                p.EmployeeId,
                empName,
                empCode,
                p.PunchTime,
                p.PunchType.ToString(),
                p.Note,
                p.Device
            )).ToList());

        var result = new List<MonthlyMusterDayDto>();

        for (var day = 1; day <= daysInMonth; day++)
        {
            var date = first.AddDays(day - 1);
            var weekend = IsEmployeeWeekOff(emp, date, workingDaysPerWeek);
            punchesByDate.TryGetValue(date, out var dayPunches);
            var hasPunches = dayPunches != null && dayPunches.Count > 0;
            var hasRecord = byDate.TryGetValue(date, out var record);

            // Step 4: Daily Attendance Calculation (Total duration, breaks, net working hours, late arrival, status)
            if (hasRecord || hasPunches)
            {
                TimeOnly? inTime = record?.CheckIn;
                TimeOnly? outTime = record?.CheckOut;
                decimal workHours = record?.WorkHours ?? 0m;
                int breakMins = record?.BreakMinutes ?? 0;
                string status = record?.Status.ToString() ?? "Present";

                if (hasPunches)
                {
                    var sortedPunches = dayPunches!.OrderBy(p => p.PunchTime).ToList();
                    var firstInPunch = sortedPunches.FirstOrDefault(p => p.PunchType == "ClockIn");
                    var lastOutPunch = sortedPunches.LastOrDefault(p => p.PunchType == "ClockOut");
                    var lastPunch = sortedPunches.Last();
                    var isCurrentlyCheckedIn = (lastPunch.PunchType == "ClockIn" || lastPunch.PunchType == "BreakIn" || lastPunch.PunchType == "BreakOut");

                    if (firstInPunch != null && inTime == null)
                    {
                        var localIn = TimeZoneInfo.ConvertTimeFromUtc(firstInPunch.PunchTime, tz);
                        inTime = TimeOnly.FromDateTime(localIn);
                    }
                    if (isCurrentlyCheckedIn)
                    {
                        outTime = null;
                    }
                    else if (lastOutPunch != null && outTime == null)
                    {
                        var localOut = TimeZoneInfo.ConvertTimeFromUtc(lastOutPunch.PunchTime, tz);
                        outTime = TimeOnly.FromDateTime(localOut);
                    }

                    // Calculate net working seconds and break seconds across all intervals
                    long totalWorkSec = 0;
                    long totalBreakSec = 0;
                    DateTime? wOpen = null;
                    DateTime? bOpen = null;
                    DateTime? lastClockOutUtc = null;

                    foreach (var p in sortedPunches)
                    {
                        if (p.PunchType == "ClockIn")
                        {
                            if (bOpen.HasValue)
                            {
                                var diff = p.PunchTime - bOpen.Value;
                                if (diff.TotalSeconds > 0) totalBreakSec += (long)diff.TotalSeconds;
                                bOpen = null;
                            }
                            else if (lastClockOutUtc.HasValue)
                            {
                                var diff = p.PunchTime - lastClockOutUtc.Value;
                                if (diff.TotalSeconds > 0) totalBreakSec += (long)diff.TotalSeconds;
                                lastClockOutUtc = null;
                            }
                            wOpen = p.PunchTime;
                        }
                        else if (p.PunchType == "BreakIn")
                        {
                            if (wOpen.HasValue)
                            {
                                var diff = p.PunchTime - wOpen.Value;
                                if (diff.TotalSeconds > 0) totalWorkSec += (long)diff.TotalSeconds;
                                wOpen = null;
                            }
                            bOpen = p.PunchTime;
                        }
                        else if (p.PunchType == "BreakOut")
                        {
                            if (bOpen.HasValue)
                            {
                                var diff = p.PunchTime - bOpen.Value;
                                if (diff.TotalSeconds > 0) totalBreakSec += (long)diff.TotalSeconds;
                                bOpen = null;
                            }
                            wOpen = p.PunchTime;
                        }
                        else if (p.PunchType == "ClockOut")
                        {
                            if (wOpen.HasValue)
                            {
                                var diff = p.PunchTime - wOpen.Value;
                                if (diff.TotalSeconds > 0) totalWorkSec += (long)diff.TotalSeconds;
                                wOpen = null;
                            }
                            if (bOpen.HasValue)
                            {
                                var diff = p.PunchTime - bOpen.Value;
                                if (diff.TotalSeconds > 0) totalBreakSec += (long)diff.TotalSeconds;
                                bOpen = null;
                            }
                            lastClockOutUtc = p.PunchTime;
                        }
                    }

                    // If active today and still open
                    if (date == today)
                    {
                        var lastP = sortedPunches.Last();
                        var nowUtc = UtcNow;
                        if ((lastP.PunchType == "ClockIn" || lastP.PunchType == "BreakOut") && wOpen.HasValue)
                        {
                            var diff = nowUtc - wOpen.Value;
                            if (diff.TotalSeconds > 0) totalWorkSec += (long)diff.TotalSeconds;
                        }
                        else if (lastP.PunchType == "BreakIn" && bOpen.HasValue)
                        {
                            var diff = nowUtc - bOpen.Value;
                            if (diff.TotalSeconds > 0) totalBreakSec += (long)diff.TotalSeconds;
                        }
                    }

                    var calcHours = Math.Round((decimal)totalWorkSec / 3600m, 2);
                    var calcBreak = (int)Math.Round((double)totalBreakSec / 60.0);

                    if (date == today && isCurrentlyCheckedIn)
                    {
                        workHours = calcHours;
                        breakMins = calcBreak;
                    }
                    else if (record != null && record.WorkHours > 0)
                    {
                        workHours = record.WorkHours;
                        breakMins = record.BreakMinutes > 0 ? record.BreakMinutes : calcBreak;
                    }
                    else
                    {
                        if (calcHours > 0) workHours = calcHours;
                        if (calcBreak > 0) breakMins = calcBreak;
                    }

                    // The saved record decides, so this page, the daily log and the employee's own page always agree.
                    // Only punches without a record are worked out here.
                    var isLate = inTime.HasValue && inTime.Value > shiftStart.AddMinutes(lateGraceMinutes);

                    if (record != null)
                    {
                        status = record.Status.ToString();
                    }
                    else if (outTime.HasValue)
                    {
                        if (workHours >= targetDailyHours * 0.9m || workHours >= 7.5m)
                        {
                            status = isLate ? "Late" : "Present";
                        }
                        else if (workHours >= targetDailyHours * 0.5m || workHours >= 4.0m)
                        {
                            status = "HalfDay";
                        }
                        else if (workHours > 0)
                        {
                            status = "HalfDay";
                        }
                    }
                    else if (date == today)
                    {
                        status = isLate ? "Late" : "Present";
                    }
                    else
                    {
                        status = isLate ? "Late" : "Present";
                    }
                }
                else if (inTime.HasValue && outTime.HasValue && workHours == 0)
                {
                    var span = outTime.Value.ToTimeSpan() - inTime.Value.ToTimeSpan();
                    if (span < TimeSpan.Zero)
                    {
                        span = span.Add(TimeSpan.FromHours(24));
                    }
                    var durHours = (decimal)Math.Max(0, span.TotalHours);
                    if (durHours >= 5.0m && breakMins == 0) breakMins = 60;
                    workHours = Math.Max(0, durHours - (breakMins / 60m));

                    var isLate = inTime.Value > shiftStart.AddMinutes(lateGraceMinutes);
                    if (workHours >= targetDailyHours * 0.9m || workHours >= 7.5m)
                    {
                        status = isLate ? "Late" : "Present";
                    }
                    else if (workHours >= targetDailyHours * 0.5m || workHours >= 4.0m)
                    {
                        status = "HalfDay";
                    }
                }

                var isWeekendRecord = string.Equals(status, nameof(AttendanceStatus.Weekend), StringComparison.OrdinalIgnoreCase);
                result.Add(new MonthlyMusterDayDto(
                    date,
                    date.ToString("MMM d"),
                    inTime?.ToString("HH:mm"),
                    outTime?.ToString("HH:mm"),
                    workHours,
                    status,
                    breakMins,
                    dayPunches,
                    weekend || isWeekendRecord,
                    isWeekendRecord ? null : employeeShiftName,
                    employeeLocationName,
                    LeftEarly(emp?.Shift, status, outTime)));
            }
            else if (holidayByDate.TryGetValue(date, out var hol))
            {
                result.Add(new MonthlyMusterDayDto(
                    date,
                    hol.Name,
                    null,
                    null,
                    0,
                    AttendanceStatus.Holiday.ToString(),
                    0,
                    null,
                    weekend,
                    null,
                    employeeLocationName));
            }
            else if (weekend)
            {
                result.Add(new MonthlyMusterDayDto(
                    date,
                    date.ToString("MMM d"),
                    null,
                    null,
                    0,
                    AttendanceStatus.Weekend.ToString(),
                    0,
                    null,
                    true,
                    null,
                    employeeLocationName));
            }
            else if (leaves.FirstOrDefault(l => l.FromDate <= date && l.ToDate >= date) is { } matchedLeave)
            {
                result.Add(new MonthlyMusterDayDto(
                    date,
                    date.ToString("MMM d"),
                    null,
                    null,
                    matchedLeave.IsHalfDay ? targetDailyHours / 2m : 0m,
                    matchedLeave.IsHalfDay ? AttendanceStatus.HalfDay.ToString() : AttendanceStatus.OnLeave.ToString(),
                    0,
                    null,
                    weekend,
                    matchedLeave.IsHalfDay ? employeeShiftName : null,
                    employeeLocationName));
            }
            else if (date >= today || (emp is not null && date < emp.JoinDate))
            {
                result.Add(new MonthlyMusterDayDto(
                    date,
                    date.ToString("MMM d"),
                    null,
                    null,
                    0,
                    "Scheduled",
                    0,
                    null,
                    false,
                    employeeShiftName,
                    employeeLocationName));
            }
            else
            {
                result.Add(new MonthlyMusterDayDto(
                    date,
                    date.ToString("MMM d"),
                    null,
                    null,
                    0,
                    AttendanceStatus.Absent.ToString(),
                    0,
                    null,
                    false,
                    employeeShiftName,
                    employeeLocationName));
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<RegularizationDto>> GetRegularizationsAsync(CancellationToken ct = default, ApprovalStatus? status = null)
    {
        var (items, _) = await _uow.Regularizations.SearchAsync(status, 1, int.MaxValue, ct, _currentUser.TeamScope());
        return items.Select(ToRegularizationDto).ToList();
    }

    public async Task<PagedResult<RegularizationDto>> SearchRegularizationsAsync(
        ApprovalStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var (safePage, safeSize) = Paging.Normalise(page, pageSize);
        var (items, total) = await _uow.Regularizations.SearchAsync(status, safePage, safeSize, ct, _currentUser.TeamScope());
        return new PagedResult<RegularizationDto>(items.Select(ToRegularizationDto).ToList(), total, safePage, safeSize);
    }

    public async Task<DailyAttendancePageDto> GetDailyPageAsync(
        DateOnly? date, string? search, string? status, int page, int pageSize, CancellationToken ct = default, bool everyone = false)
    {
        var day = await GetTodayOverviewAsync(date, search, ct);
        static string Key(string? text) => (text ?? "").Replace(" ", "").ToLowerInvariant();
        var wanted = Key(status);
        var (safePage, safeSize) = Paging.Normalise(page, pageSize);
        IReadOnlyList<AttendancePersonDto> rows = day.Present.Concat(day.OnLeave).Concat(day.Absent)
            .Where(p => wanted.Length == 0 || Key(p.Status) == wanted)
            .ToList();
        // The list beside the monthly muster also shows people who are off that day or have left.
        if (everyone) rows = rows.Concat(day.Off ?? []).OrderBy(p => p.EmployeeCode, StringComparer.OrdinalIgnoreCase).ToList();
        var shown = rows.ToPage(safePage, safeSize);
        return new DailyAttendancePageDto(
            day.PresentCount, day.AbsentCount, day.OnLeaveCount, day.LateCount, shown.Items, shown.Total, safePage, safeSize,
            day.OnTimeCount, day.EarlyOutCount);
    }

    /// <summary>Left before the end of their own shift. A half day ends earlier by nature.</summary>
    private static bool LeftEarly(Shift? shift, string status, TimeOnly? outTime) =>
        outTime is { } left && status != nameof(AttendanceStatus.HalfDay) && !GetShiftParameters(shift).IsOvernight
        && left < (shift?.EndTime ?? new TimeOnly(18, 0));

    private static string? NormalizeDayType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim().Replace(" ", "").Replace("-", "").Replace("_", "").ToLowerInvariant();
        return clean switch
        {
            "fullday" => "FullDay",
            "halfday" => "HalfDay",
            "present" => "Present",
            "absent" => "Absent",
            "weekend" => "Weekend",
            _ => null
        };
    }

    public async Task<RegularizationDto> CreateRegularizationAsync(
        CreateRegularizationRequest request,
        CancellationToken ct = default)
    {
        var dayType = NormalizeDayType(request.DayType);
        var isWeekendType = string.Equals(dayType, "Weekend", StringComparison.OrdinalIgnoreCase);
        var isAbsentType = string.Equals(dayType, "Absent", StringComparison.OrdinalIgnoreCase);
        var isNoTimingType = isWeekendType || isAbsentType;

        if (!isNoTimingType && request.OutTime == request.InTime)
        {
            throw new ValidationException("The out time cannot be identical to the in time.");
        }

        var employeeId = await ResolveEmployeeIdAsync(request.EmployeeId, ct);
        var emp = await _uow.Employees.GetWithDetailsAsync(employeeId, ct)
                  ?? await _uow.Employees.GetByIdAsync(employeeId, ct);
        var empName = emp != null ? $"{emp.FirstName} {emp.LastName}".Trim() : "Employee";

        var (tz, _, _) = await GetCompanyTimeZoneAsync(ct);
        if (request.Date > DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(UtcNow, tz)))
        {
            throw new ValidationException("Attendance cannot be corrected for a future date.");
        }
        if (emp is not null && request.Date < emp.JoinDate)
        {
            throw new ValidationException($"{empName} joined on {emp.JoinDate:MMM d, yyyy}. Choose a date on or after that.");
        }
        if (!isNoTimingType && request.OutTime < request.InTime && !GetShiftParameters(emp?.Shift).IsOvernight
            && (TimeSpan.FromHours(24) - (request.InTime - request.OutTime)).TotalHours > 12)
        {
            // Finishing after midnight is fine (22:00 to 07:00); 18:00 to 09:00 is almost certainly swapped.
            throw new ValidationException("The out time must be after the in time.");
        }
        await EnsurePayrollMonthNotLockedAsync(request.Date, ct);

        var isHrDirect = _currentUser.IsHrOrAdmin() && !await RoleGuard.IsOwnRequestAsync(_uow, _currentUser, employeeId, ct);

        var entity = new RegularizationRequest
        {
            EmployeeId = employeeId,
            Date = request.Date,
            InTime = isNoTimingType ? TimeOnly.MinValue : request.InTime,
            OutTime = isNoTimingType ? TimeOnly.MinValue : request.OutTime,
            DayType = dayType,
            Reason = request.Reason.Trim(),
            Status = isHrDirect ? ApprovalStatus.Approved : ApprovalStatus.Pending,
            SubmittedAtUtc = DateTime.UtcNow,
            DecidedAtUtc = isHrDirect ? DateTime.UtcNow : null,
            DecidedByUserId = isHrDirect ? _currentUser.UserId : null,
            SetByHr = isHrDirect,
        };

        await _uow.Regularizations.AddAsync(entity, ct);

        if (isHrDirect)
        {
            await ApplyRegularizationToAttendanceAsync(entity, emp, ct);

            var empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.EmployeeId == employeeId), ct);
            if (empUser == null && emp != null && !string.IsNullOrWhiteSpace(emp.Email))
            {
                empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.Email == emp.Email), ct);
            }

            await _uow.Notifications.AddAsync(new Notification
            {
                UserId = empUser?.Id,
                IconKey = "check",
                Title = "Attendance Updated",
                Message = isWeekendType
                    ? $"HR marked attendance for {empName} on {request.Date:MMM d, yyyy} as Weekend (Day Off)."
                    : isAbsentType
                        ? $"HR marked attendance for {empName} on {request.Date:MMM d, yyyy} as Absent."
                        : $"HR directly updated attendance for {empName} on {request.Date:MMM d, yyyy} ({request.InTime:hh:mm tt} - {request.OutTime:hh:mm tt}).",
                TimeLabel = "Just now",
                IsRead = false,
                CreatedAtUtc = DateTime.UtcNow,
            }, ct);
        }
        else
        {
            await TeamAccess.NotifyManagerAsync(_uow, emp, "Team Attendance Correction",
                $"{empName} asked to correct their attendance for {request.Date:MMM d, yyyy}: {request.Reason}", ct);
            await _uow.Notifications.AddAsync(new Notification
            {
                IconKey = "clock",
                Title = "Attendance Regularization",
                Message = isWeekendType
                    ? $"{empName} requested Weekend status for {request.Date:MMM d, yyyy}: {request.Reason}"
                    : isAbsentType
                        ? $"{empName} requested Absent status for {request.Date:MMM d, yyyy}: {request.Reason}"
                        : $"{empName} submitted a regularization request for {request.Date:MMM d, yyyy}: {request.Reason}",
                TimeLabel = "Just now",
                IsRead = false,
                CreatedAtUtc = DateTime.UtcNow,
            }, ct);
        }

        await _uow.SaveChangesAsync(ct);

        var loaded = await _uow.Regularizations.GetWithEmployeeAsync(entity.Id, ct)
                     ?? throw NotFoundException.For("Regularization request", entity.Id);

        return ToRegularizationDto(loaded);
    }

    private async Task ApplyRegularizationToAttendanceAsync(RegularizationRequest entity, Employee? emp, CancellationToken ct)
    {
        emp ??= entity.Employee ?? await _uow.Employees.GetWithDetailsAsync(entity.EmployeeId, ct)
                ?? await _uow.Employees.GetByIdAsync(entity.EmployeeId, ct);
        var (tz, _, _) = await GetCompanyTimeZoneAsync(ct);

        var dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(entity.Date.ToDateTime(TimeOnly.MinValue), tz);
        var dayEndUtc = TimeZoneInfo.ConvertTimeToUtc(entity.Date.AddDays(1).ToDateTime(TimeOnly.MinValue), tz);
        var existingDayPunches = await _uow.Punches.ToListAsync(
            _uow.Punches.Query().Where(p => p.EmployeeId == entity.EmployeeId && p.PunchTime >= dayStartUtc && p.PunchTime < dayEndUtc),
            ct);
        var record = await _uow.Attendance.GetForEmployeeDateAsync(entity.EmployeeId, entity.Date, ct);
        await WriteDayAsync(entity, emp, record, existingDayPunches, tz, null, ct);
    }

    private const int NoteLength = 250;

    /// <summary>The column holds 250 characters, so the oldest text goes first and the newest reason always stays.</summary>
    private static string AppendNote(string? existing, string note)
    {
        note = note.Length > NoteLength ? note[..NoteLength] : note;
        var all = string.IsNullOrWhiteSpace(existing) ? note : $"{existing} | {note}";
        return all.Length > NoteLength ? all[^NoteLength..] : all;
    }

    /// <summary>Writes one corrected day. The caller loads the day's record and punches, so many days can be loaded at once.</summary>
    private async Task WriteDayAsync(
        RegularizationRequest entity, Employee? emp, AttendanceRecord? record, IReadOnlyList<EmployeePunch> dayPunches,
        TimeZoneInfo tz, string? note, CancellationToken ct)
    {
        var (_, targetDailyHours, lateGraceMinutes, shiftStart, _) = GetShiftParameters(emp?.Shift);
        if (dayPunches.Count > 0)
        {
            _uow.Punches.RemoveRange(dayPunches);
        }

        var notes = note is null ? null : AppendNote(record?.Notes, note);
        var isWeekendDay = string.Equals(entity.DayType, "Weekend", StringComparison.OrdinalIgnoreCase);
        var isAbsentDay = string.Equals(entity.DayType, "Absent", StringComparison.OrdinalIgnoreCase);

        if (isWeekendDay || isAbsentDay)
        {
            var targetStatus = isAbsentDay ? AttendanceStatus.Absent : AttendanceStatus.Weekend;
            var statusPrefix = isAbsentDay ? "Absent" : "Weekend";
            if (record == null)
            {
                record = new AttendanceRecord
                {
                    EmployeeId = entity.EmployeeId,
                    Date = entity.Date,
                    CheckIn = null,
                    CheckOut = null,
                    BreakMinutes = 0,
                    WorkHours = 0m,
                    Status = targetStatus,
                    Notes = notes ?? AppendNote(null, $"{statusPrefix}: {entity.Reason}"),
                };
                await _uow.Attendance.AddAsync(record, ct);
            }
            else
            {
                record.CheckIn = null;
                record.CheckOut = null;
                record.BreakMinutes = 0;
                record.WorkHours = 0m;
                record.Status = targetStatus;
                record.Notes = notes ?? AppendNote(null, $"{statusPrefix}: {entity.Reason}");
                _uow.Attendance.Update(record);
            }
            return;
        }

        var span = entity.OutTime > entity.InTime
            ? entity.OutTime.ToTimeSpan() - entity.InTime.ToTimeSpan()
            : (TimeSpan.FromHours(24) - entity.InTime.ToTimeSpan()) + entity.OutTime.ToTimeSpan();
        var totalDurationHours = (decimal)Math.Max(0, span.TotalHours);
        var breakMinutes = totalDurationHours >= 5.0m ? 60 : 0;
        var netWorkHours = Math.Max(0, Math.Round(totalDurationHours - (breakMinutes / 60m), 2));

        var isLate = entity.InTime > shiftStart.AddMinutes(lateGraceMinutes);
        var status = AttendanceStatus.Present;

        if (string.Equals(entity.DayType, "HalfDay", StringComparison.OrdinalIgnoreCase))
        {
            status = AttendanceStatus.HalfDay;
        }
        else if (string.Equals(entity.DayType, "Present", StringComparison.OrdinalIgnoreCase))
        {
            status = AttendanceStatus.Present;
        }
        else if (string.Equals(entity.DayType, "FullDay", StringComparison.OrdinalIgnoreCase))
        {
            status = isLate ? AttendanceStatus.Late : AttendanceStatus.Present;
        }
        else if (netWorkHours >= targetDailyHours * 0.9m || netWorkHours >= 7.5m)
        {
            status = isLate ? AttendanceStatus.Late : AttendanceStatus.Present;
        }
        else if (netWorkHours > 0)
        {
            status = AttendanceStatus.HalfDay;
        }

        if (record == null)
        {
            record = new AttendanceRecord
            {
                EmployeeId = entity.EmployeeId,
                Date = entity.Date,
                CheckIn = entity.InTime,
                CheckOut = entity.OutTime,
                BreakMinutes = breakMinutes,
                WorkHours = netWorkHours,
                Status = status,
                Notes = notes ?? AppendNote(null, $"Regularized: {entity.Reason}")
            };
            await _uow.Attendance.AddAsync(record, ct);
        }
        else
        {
            record.CheckIn = entity.InTime;
            record.CheckOut = entity.OutTime;
            record.BreakMinutes = breakMinutes;
            record.WorkHours = netWorkHours;
            record.Status = status;
            record.Notes = notes ?? AppendNote(record.Notes, $"Regularized: {entity.Reason}");
            _uow.Attendance.Update(record);
        }

        // Sync punches into EmployeePunches so punch timeline and kiosk queries reflect finalized times
        var localInDateTime = entity.Date.ToDateTime(entity.InTime);
        var inUtc = TimeZoneInfo.ConvertTimeToUtc(localInDateTime, tz);
        var outDate = entity.OutTime > entity.InTime ? entity.Date : entity.Date.AddDays(1);
        var localOutDateTime = outDate.ToDateTime(entity.OutTime);
        var outUtc = TimeZoneInfo.ConvertTimeToUtc(localOutDateTime, tz);

        await _uow.Punches.AddAsync(new EmployeePunch
        {
            EmployeeId = entity.EmployeeId,
            PunchTime = inUtc,
            PunchType = PunchType.ClockIn,
            Note = AppendNote(null, note ?? $"Regularized: {entity.Reason}"),
            Device = note is null ? "Regularization Approved" : "Bulk Attendance (HR)",
            IsOpen = false
        }, ct);

        await _uow.Punches.AddAsync(new EmployeePunch
        {
            EmployeeId = entity.EmployeeId,
            PunchTime = outUtc,
            PunchType = PunchType.ClockOut,
            Note = AppendNote(null, note ?? $"Regularized: {entity.Reason}"),
            Device = note is null ? "Regularization Approved" : "Bulk Attendance (HR)",
            IsOpen = false
        }, ct);
    }

    private const int MaxBulkDays = 5000;

    public async Task<BulkAttendanceResultDto> ApplyBulkAttendanceAsync(BulkAttendanceRequest request, CancellationToken ct = default)
    {
        if (!IsHrOrAdminCaller())
        {
            throw new ForbiddenException("Only HR or an administrator can change attendance in bulk.");
        }

        // A half day is worked in the first or the second half of the shift. A plain "HalfDay" means the first half.
        var action = request.Action?.Trim() switch
        {
            "FirstHalf" => "FirstHalf",
            "SecondHalf" => "SecondHalf",
            var other => NormalizeDayType(other),
        };
        if (action is not ("Present" or "HalfDay" or "FirstHalf" or "SecondHalf" or "Absent" or "Weekend"))
        {
            throw new ValidationException("Choose an action: Present, First Half, Second Half, Absent or Week Off.");
        }
        var isHalfDay = action is "HalfDay" or "FirstHalf" or "SecondHalf";
        var dayType = isHalfDay ? "HalfDay" : action;
        var actionText = action switch
        {
            "HalfDay" => "Half Day",
            "FirstHalf" => "Half Day (First Half)",
            "SecondHalf" => "Half Day (Second Half)",
            "Weekend" => "Week Off",
            _ => action,
        };
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length < 3)
        {
            throw new ValidationException("A reason is required to change attendance in bulk.");
        }

        var dates = (request.Dates ?? []).Distinct().Order().ToList();
        var employeeIds = (request.EmployeeIds ?? []).Distinct().ToList();
        if (dates.Count == 0 || employeeIds.Count == 0)
        {
            throw new ValidationException("Select at least one date and one employee.");
        }
        if ((long)dates.Count * employeeIds.Count > MaxBulkDays)
        {
            throw new ValidationException($"That is too much for one change. Choose up to {MaxBulkDays:N0} days (employees times dates).");
        }

        // One finalized month stops the whole change, so nobody believes a paid month was altered.
        foreach (var month in dates.Select(d => new DateOnly(d.Year, d.Month, 1)).Distinct())
        {
            await EnsurePayrollMonthNotLockedAsync(month, ct);
        }

        var (tz, _, _) = await GetCompanyTimeZoneAsync(ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(UtcNow, tz));
        var from = dates[0];
        var to = dates[^1];

        var shifts = (await _uow.Shifts.ListAsync(ct)).ToDictionary(s => s.Id);
        var employees = await _uow.Employees.ToListAsync(_uow.Employees.Query().Where(e => employeeIds.Contains(e.Id)), ct);
        if (employees.Count != employeeIds.Count)
        {
            throw new NotFoundException("One or more selected employees no longer exist. Refresh the page and try again.");
        }
        foreach (var e in employees)
        {
            if (e.Shift is null && e.ShiftId is { } shiftId) e.Shift = shifts.GetValueOrDefault(shiftId);
        }

        var workingDaysPerWeek = (await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct))?.WorkingDaysPerWeek ?? 5.0m;
        var holidays = await _uow.Holidays.ToListAsync(
            _uow.Holidays.Query().Where(h => h.Date <= to && (h.EndDate ?? h.Date) >= from), ct);
        var leaves = (await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query().Where(l => employeeIds.Contains(l.EmployeeId) && l.Status == LeaveStatus.Approved && l.FromDate <= to && l.ToDate >= from), ct))
            .ToLookup(l => l.EmployeeId);
        var records = (await _uow.Attendance.ToListAsync(
            _uow.Attendance.Query().Where(a => employeeIds.Contains(a.EmployeeId) && a.Date >= from && a.Date <= to), ct))
            .GroupBy(a => (a.EmployeeId, a.Date)).ToDictionary(g => g.Key, g => g.First());
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(from.ToDateTime(TimeOnly.MinValue), tz);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue), tz);
        var punches = (await _uow.Punches.ToListAsync(
            _uow.Punches.Query().Where(p => employeeIds.Contains(p.EmployeeId) && p.PunchTime >= startUtc && p.PunchTime < endUtc), ct))
            .ToLookup(p => (p.EmployeeId, DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(p.PunchTime, tz))));

        var actor = _currentUser.Email ?? _currentUser.Role ?? "HR";
        var note = $"[Bulk {action} by {actor} on {UtcNow:yyyy-MM-dd HH:mm} UTC] Reason: {reason}";
        var changes = new List<BulkAttendanceChangeDto>();
        var skipped = new List<BulkAttendanceSkipDto>();

        foreach (var emp in employees.OrderBy(e => e.EmployeeCode))
        {
            var empHolidays = OrganizationService.ExpandHolidayMap(
                holidays.Where(h => OrganizationService.HolidayAppliesToEmployee(h, emp)).ToList(), from, to);
            var (_, dailyHours, _, shiftStart, _) = GetShiftParameters(emp.Shift);
            var shiftEnd = emp.Shift?.EndTime ?? shiftStart.AddHours((double)dailyHours + 1);
            var halfHours = (double)dailyHours / 2;
            var inTime = action == "SecondHalf" ? shiftEnd.AddHours(-halfHours) : shiftStart;
            var outTime = isHalfDay && action != "SecondHalf" ? shiftStart.AddHours(halfHours) : shiftEnd;
            var applied = 0;
            var isOwn = await RoleGuard.IsOwnRequestAsync(_uow, _currentUser, emp.Id, ct);

            foreach (var date in dates)
            {
                var skip = isOwn ? "Your own attendance"
                    : date > today ? "Future date"
                    : date < emp.JoinDate ? "Before joining date"
                    : leaves[emp.Id].Any(l => l.FromDate <= date && l.ToDate >= date) ? "Approved leave"
                    : request.IncludeDaysOff || action == "Weekend" ? null
                    : empHolidays.ContainsKey(date) ? "Holiday"
                    : IsEmployeeWeekOff(emp, date, workingDaysPerWeek) ? "Week off"
                    : null;
                if (skip is not null)
                {
                    skipped.Add(new BulkAttendanceSkipDto(emp.EmployeeCode, emp.FullName, date, skip));
                    continue;
                }

                records.TryGetValue((emp.Id, date), out var record);
                changes.Add(new BulkAttendanceChangeDto(emp.EmployeeCode, emp.FullName, date, record?.Status.ToString() ?? "No record", action));
                applied++;
                if (request.Preview) continue;

                await WriteDayAsync(
                    new RegularizationRequest { EmployeeId = emp.Id, Date = date, DayType = dayType, InTime = inTime, OutTime = outTime, Reason = reason },
                    emp, record, punches[(emp.Id, date)].ToList(), tz, note, ct);
            }

            if (request.Preview || applied == 0) continue;
            var user = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.EmployeeId == emp.Id), ct);
            if (user is null) continue;
            var message = $"HR set {applied} day(s) between {from:MMM d} and {to:MMM d, yyyy} to {actionText}. Reason: {reason}";
            await _uow.Notifications.AddAsync(new Notification
            {
                UserId = user.Id,
                IconKey = "clock",
                Title = "Attendance Updated",
                Message = message.Length > 490 ? message[..490] : message,
                TimeLabel = "Just now",
            }, ct);
        }

        if (!request.Preview && changes.Count > 0)
        {
            await _uow.AttendanceBulkActions.AddAsync(new AttendanceBulkAction
            {
                Action = action,
                Reason = reason,
                FromDate = from,
                ToDate = to,
                EmployeeCount = changes.Select(c => c.EmployeeCode).Distinct().Count(),
                AppliedCount = changes.Count,
                SkippedCount = skipped.Count,
                DoneByUserId = _currentUser.UserId,
                DoneBy = actor,
                Details = System.Text.Json.JsonSerializer.Serialize(changes),
            }, ct);
            await _uow.SaveChangesAsync(ct);
        }

        return new BulkAttendanceResultDto(request.Preview, action, employees.Count, changes.Count, skipped.Count, changes, skipped);
    }

    public async Task<IReadOnlyList<BulkAttendanceHistoryDto>> GetBulkAttendanceHistoryAsync(CancellationToken ct = default)
    {
        if (!IsHrOrAdminCaller())
        {
            throw new ForbiddenException("Only HR or an administrator can see bulk attendance history.");
        }

        return await _uow.AttendanceBulkActions.ToListAsync(
            _uow.AttendanceBulkActions.Query()
                .OrderByDescending(a => a.CreatedAtUtc)
                .Take(100)
                .Select(a => new BulkAttendanceHistoryDto(a.Id, a.Action, a.Reason, a.FromDate, a.ToDate, a.EmployeeCount, a.AppliedCount, a.SkippedCount, a.DoneBy, a.CreatedAtUtc)),
            ct);
    }

    public async Task<IReadOnlyList<BulkAttendanceChangeDto>> GetBulkAttendanceChangesAsync(Guid id, CancellationToken ct = default)
    {
        if (!IsHrOrAdminCaller())
        {
            throw new ForbiddenException("Only HR or an administrator can see bulk attendance history.");
        }

        var entry = await _uow.AttendanceBulkActions.GetByIdAsync(id, ct) ?? throw NotFoundException.For("Bulk attendance change", id);
        return System.Text.Json.JsonSerializer.Deserialize<List<BulkAttendanceChangeDto>>(entry.Details) ?? [];
    }

    public async Task<RegularizationDto> DecideRegularizationAsync(Guid id, bool approved, CancellationToken ct = default, string? note = null)
    {
        var entity = await _uow.Regularizations.GetWithEmployeeAsync(id, ct)
                     ?? throw NotFoundException.For("Regularization request", id);
        _currentUser.EnsureCanDecideFor(entity.EmployeeId);

        if (entity.Status != ApprovalStatus.Pending)
        {
            throw new ConflictException("This regularization request has already been decided.");
        }

        await RoleGuard.EnsureNotOwnRequestAsync(_uow, _currentUser, entity.EmployeeId, ct);
        if (approved)
        {
            await EnsurePayrollMonthNotLockedAsync(entity.Date, ct);
        }

        entity.Status = approved ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        entity.DecidedAtUtc = DateTime.UtcNow;
        entity.DecidedByUserId = _currentUser.UserId;

        _uow.Regularizations.Update(entity);

        if (approved)
        {
            await ApplyRegularizationToAttendanceAsync(entity, entity.Employee, ct);
        }

        var empName = entity.Employee != null ? $"{entity.Employee.FirstName} {entity.Employee.LastName}".Trim() : "Employee";
        var noteSuffix = !approved && !string.IsNullOrWhiteSpace(note) ? $" Reason: {note.Trim()}" : string.Empty;
        await _uow.Notifications.AddAsync(new Notification
        {
            IconKey = approved ? "check" : "x",
            Title = approved ? "Regularization Approved" : "Regularization Rejected",
            Message = $"Attendance regularization for {empName} on {entity.Date:MMM d, yyyy} was {(approved ? "approved" : "rejected")}.{noteSuffix}",
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        await _uow.SaveChangesAsync(ct);
        return ToRegularizationDto(entity);
    }

    private async Task<(TimeZoneInfo TimeZone, string TimeZoneName, int MaxPunchDurationHours)> GetCompanyTimeZoneAsync(CancellationToken ct)
    {
        var settings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        var timeZoneName = !string.IsNullOrWhiteSpace(settings?.TimeZone) ? settings.TimeZone : "Asia/Kolkata";
        var maxDuration = (settings?.MaxPunchDurationHours ?? 0) > 0 ? settings!.MaxPunchDurationHours : 16;
        return (ResolveTimeZone(timeZoneName), timeZoneName, maxDuration);
    }

    internal static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            return TimeZoneInfo.Utc;
        }

        var trimmed = timeZoneId.Trim();

        // 1. Direct TryFindSystemTimeZoneById on raw string
        if (TimeZoneInfo.TryFindSystemTimeZoneById(trimmed, out var tz))
        {
            return tz;
        }

        // 2. If it's UTC or starts with UTC (e.g. "UTC (+00:00)", "UTC")
        if (trimmed.StartsWith("UTC", StringComparison.OrdinalIgnoreCase))
        {
            return TimeZoneInfo.Utc;
        }

        // 3. Extract base identifier if formatted with display label like "Asia/Dubai (GST +04:00)"
        var cleanId = trimmed;
        var parenIdx = cleanId.IndexOf('(');
        if (parenIdx > 0)
        {
            cleanId = cleanId.Substring(0, parenIdx).Trim();
        }

        if (TimeZoneInfo.TryFindSystemTimeZoneById(cleanId, out tz))
        {
            return tz;
        }

        // 4. Common Windows vs IANA cross-mappings
        var lower = cleanId.ToLowerInvariant();
        if (lower.Contains("dubai") || lower.Contains("arabian") || lower.Contains("uae") || cleanId.Equals("GST", StringComparison.OrdinalIgnoreCase) || cleanId.Contains("(GST", StringComparison.OrdinalIgnoreCase))
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById("Arabian Standard Time", out tz) ||
                TimeZoneInfo.TryFindSystemTimeZoneById("Asia/Dubai", out tz))
            {
                return tz;
            }
        }
        else if (lower.Contains("kolkata") || lower.Contains("india") || lower.Contains("calcutta") || cleanId.Equals("IST", StringComparison.OrdinalIgnoreCase) || cleanId.Contains("(IST", StringComparison.OrdinalIgnoreCase))
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById("India Standard Time", out tz) ||
                TimeZoneInfo.TryFindSystemTimeZoneById("Asia/Kolkata", out tz) ||
                TimeZoneInfo.TryFindSystemTimeZoneById("Asia/Calcutta", out tz))
            {
                return tz;
            }
        }
        else if (lower.Contains("riyadh") || lower.Contains("saudi") || cleanId.Equals("AST", StringComparison.OrdinalIgnoreCase) || cleanId.Contains("(AST", StringComparison.OrdinalIgnoreCase))
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById("Arab Standard Time", out tz) ||
                TimeZoneInfo.TryFindSystemTimeZoneById("Asia/Riyadh", out tz))
            {
                return tz;
            }
        }
        else if (lower.Contains("london") || cleanId.Equals("GMT", StringComparison.OrdinalIgnoreCase) || cleanId.Equals("BST", StringComparison.OrdinalIgnoreCase) || cleanId.Contains("(GMT", StringComparison.OrdinalIgnoreCase) || cleanId.Contains("(BST", StringComparison.OrdinalIgnoreCase))
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById("GMT Standard Time", out tz) ||
                TimeZoneInfo.TryFindSystemTimeZoneById("Europe/London", out tz))
            {
                return tz;
            }
        }
        else if (lower.Contains("new_york") || cleanId.Equals("EST", StringComparison.OrdinalIgnoreCase) || cleanId.Contains("(EST", StringComparison.OrdinalIgnoreCase))
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById("Eastern Standard Time", out tz) ||
                TimeZoneInfo.TryFindSystemTimeZoneById("America/New_York", out tz))
            {
                return tz;
            }
        }
        else if (lower.Contains("singapore") || cleanId.Equals("SGT", StringComparison.OrdinalIgnoreCase) || cleanId.Contains("(SGT", StringComparison.OrdinalIgnoreCase))
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById("Singapore Standard Time", out tz) ||
                TimeZoneInfo.TryFindSystemTimeZoneById("Asia/Singapore", out tz))
            {
                return tz;
            }
        }

        // If unrecognized timezone string, throw BadRequestException
        throw new BadRequestException($"Company timezone '{timeZoneId}' is not recognized by the server.");
    }

    public static bool IsLateArrival(Shift? shift, TimeOnly checkIn)
    {
        var (_, _, lateGraceMinutes, shiftStart, _) = GetShiftParameters(shift);
        return checkIn > shiftStart.AddMinutes(lateGraceMinutes);
    }

    private static (double MaxAllowedHours, decimal TargetDailyHours, int LateGraceMinutes, TimeOnly ShiftStart, bool IsOvernight) GetShiftParameters(Shift? shift, int maxPunchDurationHours = 16)
    {
        var targetHours = shift?.DailyHours > 0 ? (decimal)shift.DailyHours : 8.0m;
        var lateGrace = shift is not null && shift.LateGraceMinutes >= 0 ? shift.LateGraceMinutes : 15;
        var shiftStart = shift?.StartTime ?? new TimeOnly(9, 0);

        if (shift == null)
        {
            return (Math.Max((double)maxPunchDurationHours, 16.0), targetHours, lateGrace, shiftStart, false);
        }

        bool isOvernight = shift.EndTime <= shift.StartTime;
        TimeSpan shiftDuration = isOvernight
            ? (shift.EndTime.ToTimeSpan() + TimeSpan.FromHours(24)) - shift.StartTime.ToTimeSpan()
            : shift.EndTime.ToTimeSpan() - shift.StartTime.ToTimeSpan();

        // One unified rule: Shift duration + 4 hours buffer, bounded by company-configured max punch duration (default 16 hours)
        double maxHours = Math.Max(shiftDuration.TotalHours + 4.0, (double)maxPunchDurationHours);
        return (maxHours, targetHours, lateGrace, shiftStart, isOvernight);
    }

    /// <summary>For showing punches only; recording one checks the employee itself.</summary>
    private async Task<Guid?> ResolveSelfOrExplicitEmployeeIdOrNullAsync(Guid? explicitId, CancellationToken ct)
    {
        if (explicitId is { } id && id != Guid.Empty)
        {
            _currentUser.EnsureCanViewEmployee(id);
            return id;
        }
        if (_currentUser.EmployeeId is { } own && own != Guid.Empty) return own;
        return null;
    }

    private async Task<Guid> ResolveSelfOrExplicitEmployeeIdAsync(Guid? explicitId, CancellationToken ct)
    {
        if (explicitId is { } id && id != Guid.Empty) return id;
        if (_currentUser.EmployeeId is { } own && own != Guid.Empty) return own;

        throw new ValidationException("User is not linked to an employee record.");
    }

    private bool IsHrOrAdminCaller() => _currentUser.IsHrOrAdmin();

    private static bool IsMobileClient(string? device, string? userAgent)
    {
        if (!string.IsNullOrWhiteSpace(device) &&
            (device.Contains("Mobile", StringComparison.OrdinalIgnoreCase) ||
             device.Contains("Android", StringComparison.OrdinalIgnoreCase) ||
             device.Contains("iOS", StringComparison.OrdinalIgnoreCase) ||
             device.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ||
             device.Contains("iPad", StringComparison.OrdinalIgnoreCase) ||
             device.Contains("App", StringComparison.OrdinalIgnoreCase) ||
             device.Contains("Tablet", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(userAgent) &&
            (userAgent.Contains("Mobi", StringComparison.OrdinalIgnoreCase) ||
             userAgent.Contains("Android", StringComparison.OrdinalIgnoreCase) ||
             userAgent.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ||
             userAgent.Contains("iPad", StringComparison.OrdinalIgnoreCase) ||
             userAgent.Contains("iPod", StringComparison.OrdinalIgnoreCase) ||
             userAgent.Contains("Windows Phone", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private async Task EnsurePayrollMonthNotLockedAsync(DateOnly date, CancellationToken ct)
    {
        var lockedRun = await _uow.PayrollRuns.FirstOrDefaultAsync(
            _uow.PayrollRuns.Query().Where(p => p.Month == date.Month && p.Year == date.Year && p.Status == PayrollStatus.Processed),
            ct);
        if (lockedRun != null)
        {
            throw new ConflictException($"Payroll for {date:MMMM yyyy} is finalized and locked. Attendance for this month cannot be edited.");
        }
    }

    public async Task<AttendanceRecordDto> RecordManualAttendanceAsync(CreateManualAttendanceRequest request, CancellationToken ct = default)
    {
        if (!IsHrOrAdminCaller())
        {
            throw new ForbiddenException("Only HR or Admin users can manually add or update attendance records.");
        }
        if (request.EmployeeId == Guid.Empty)
        {
            throw new ValidationException("Employee is required.");
        }
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new ValidationException("A reason is required for manual attendance entry.");
        }
        if (await RoleGuard.IsOwnRequestAsync(_uow, _currentUser, request.EmployeeId, ct))
        {
            throw new ForbiddenException("You cannot change your own attendance. Send a correction request so someone else can approve it.");
        }

        var (tz, _, _) = await GetCompanyTimeZoneAsync(ct);
        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(UtcNow, tz));
        if (request.Date > localToday)
        {
            throw new ValidationException("Cannot record manual attendance for a future date.");
        }

        await EnsurePayrollMonthNotLockedAsync(request.Date, ct);

        var employee = await _uow.Employees.GetWithDetailsAsync(request.EmployeeId, ct)
                       ?? await _uow.Employees.GetByIdAsync(request.EmployeeId, ct)
                       ?? throw NotFoundException.For("Employee", request.EmployeeId);
        if (request.Date < employee.JoinDate)
        {
            throw new ValidationException($"{employee.FullName} joined on {employee.JoinDate:MMM d, yyyy}. Attendance cannot be added before that.");
        }

        if (!Enum.TryParse<AttendanceStatus>(request.Status, true, out var status) ||
            (status != AttendanceStatus.Present &&
             status != AttendanceStatus.Late &&
             status != AttendanceStatus.HalfDay &&
             status != AttendanceStatus.Absent &&
             status != AttendanceStatus.Weekend))
        {
            throw new ValidationException("Invalid attendance status. Allowed values: Present, Late, HalfDay, Absent, Weekend.");
        }

        TimeOnly? checkIn = null;
        TimeOnly? checkOut = null;
        int breakMinutes = 0;
        decimal workHours = 0m;

        if (status != AttendanceStatus.Absent && status != AttendanceStatus.Weekend)
        {
            if (!request.CheckIn.HasValue || !request.CheckOut.HasValue)
            {
                throw new ValidationException("Check-in and check-out times are required for Present, Late, or HalfDay attendance.");
            }
            checkIn = request.CheckIn.Value;
            checkOut = request.CheckOut.Value;
            var span = checkOut.Value > checkIn.Value
                ? checkOut.Value.ToTimeSpan() - checkIn.Value.ToTimeSpan()
                : (TimeSpan.FromHours(24) - checkIn.Value.ToTimeSpan()) + checkOut.Value.ToTimeSpan();
            var totalHours = (decimal)Math.Max(0, span.TotalHours);
            breakMinutes = request.BreakMinutes ?? (totalHours >= 5.0m ? 60 : 0);
            workHours = Math.Max(0, Math.Round(totalHours - (breakMinutes / 60m), 2));
        }

        var actor = _currentUser.Email ?? _currentUser.Role ?? "HR";
        var reasonText = request.Reason.Trim();
        var historyEntry = $"[Manual Entry by {actor} on {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC: {status}] Reason: {reasonText}";

        var record = await _uow.Attendance.GetForEmployeeDateAsync(employee.Id, request.Date, ct);
        if (record is null)
        {
            record = new AttendanceRecord
            {
                EmployeeId = employee.Id,
                Date = request.Date,
                CheckIn = checkIn,
                CheckOut = checkOut,
                BreakMinutes = breakMinutes,
                WorkHours = workHours,
                Status = status,
                Notes = AppendNote(null, historyEntry)
            };
            await _uow.Attendance.AddAsync(record, ct);
        }
        else
        {
            record.CheckIn = checkIn;
            record.CheckOut = checkOut;
            record.BreakMinutes = breakMinutes;
            record.WorkHours = workHours;
            record.Status = status;
            record.Notes = AppendNote(record.Notes, historyEntry);
            _uow.Attendance.Update(record);
        }

        var dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(request.Date.ToDateTime(TimeOnly.MinValue), tz);
        var dayEndUtc = TimeZoneInfo.ConvertTimeToUtc(request.Date.AddDays(1).ToDateTime(TimeOnly.MinValue), tz);
        var existingPunches = await _uow.Punches.ToListAsync(
            _uow.Punches.Query().Where(p => p.EmployeeId == employee.Id && p.PunchTime >= dayStartUtc && p.PunchTime < dayEndUtc),
            ct);
        if (existingPunches.Count > 0)
        {
            _uow.Punches.RemoveRange(existingPunches);
        }

        if (checkIn.HasValue && checkOut.HasValue)
        {
            var inUtc = TimeZoneInfo.ConvertTimeToUtc(request.Date.ToDateTime(checkIn.Value), tz);
            var outDate = checkOut.Value > checkIn.Value ? request.Date : request.Date.AddDays(1);
            var outUtc = TimeZoneInfo.ConvertTimeToUtc(outDate.ToDateTime(checkOut.Value), tz);

            await _uow.Punches.AddAsync(new EmployeePunch
            {
                EmployeeId = employee.Id,
                PunchTime = inUtc,
                PunchType = PunchType.ClockIn,
                Note = AppendNote(null, historyEntry),
                Device = "Manual Attendance (HR)",
                IsOpen = false
            }, ct);
            await _uow.Punches.AddAsync(new EmployeePunch
            {
                EmployeeId = employee.Id,
                PunchTime = outUtc,
                PunchType = PunchType.ClockOut,
                Note = AppendNote(null, historyEntry),
                Device = "Manual Attendance (HR)",
                IsOpen = false
            }, ct);
        }

        var targetUser = await _uow.Users.FirstOrDefaultAsync(
            _uow.Users.Query().Where(u => u.EmployeeId == employee.Id || (employee.Email != null && u.Email == employee.Email)), ct);
        var manualNotifMsg = $"Attendance for {employee.FirstName} {employee.LastName} on {request.Date:MMM d, yyyy} was set to {status}. Reason: {reasonText}";
        if (manualNotifMsg.Length > 490) manualNotifMsg = manualNotifMsg[..490];
        await _uow.Notifications.AddAsync(new Notification
        {
            UserId = targetUser?.Id,
            IconKey = "clock",
            Title = "Manual Attendance Updated",
            Message = manualNotifMsg,
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        await _uow.SaveChangesAsync(ct);

        var name = $"{employee.FirstName} {employee.LastName}".Trim();
        var initials = $"{(employee.FirstName.Length > 0 ? employee.FirstName[0] : ' ')}{(employee.LastName.Length > 0 ? employee.LastName[0] : ' ')}".Trim().ToUpperInvariant();
        return new AttendanceRecordDto(
            record.Id,
            employee.Id,
            name,
            initials,
            record.Date,
            record.CheckIn?.ToString("HH:mm"),
            record.CheckOut?.ToString("HH:mm"),
            record.BreakMinutes,
            record.WorkHours,
            record.Status.ToString());
    }

    public async Task<EmployeePunchDto> RecordPunchAsync(CreatePunchRequest request, CancellationToken ct = default)
    {
        var isHrOrAdmin = IsHrOrAdminCaller();
        if (request.EmployeeId.HasValue && request.EmployeeId.Value != Guid.Empty && request.EmployeeId.Value != _currentUser.EmployeeId)
        {
            if (!isHrOrAdmin)
            {
                throw new ForbiddenException("You can only record attendance punches for yourself.");
            }
        }

        var employeeId = await ResolveSelfOrExplicitEmployeeIdAsync(request.EmployeeId, ct);
        var isOwnPunch = await RoleGuard.IsOwnRequestAsync(_uow, _currentUser, employeeId, ct);
        if (isHrOrAdmin && isOwnPunch && (request.PunchDate.HasValue || request.PunchTime.HasValue))
        {
            throw new ForbiddenException("You cannot change your own attendance. Send a correction request so someone else can approve it.");
        }
        var employee = await _uow.Employees.GetWithDetailsAsync(employeeId, ct)
                       ?? await _uow.Employees.GetByIdAsync(employeeId, ct)
                       ?? throw NotFoundException.For("Employee", employeeId);

        if (!Enum.TryParse<PunchType>(request.PunchType, true, out var punchType))
        {
            punchType = PunchType.ClockIn;
        }

        var (tz, tzName, maxPunchDurationHours) = await GetCompanyTimeZoneAsync(ct);
        var nowUtc = UtcNow;
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
        var localToday = DateOnly.FromDateTime(localNow);

        var hasCustomTimestamp = isHrOrAdmin && (request.PunchDate.HasValue || request.PunchTime.HasValue);
        var targetLocalDate = hasCustomTimestamp ? (request.PunchDate ?? localToday) : localToday;
        if (hasCustomTimestamp)
        {
            await EnsurePayrollMonthNotLockedAsync(targetLocalDate, ct);
            if (targetLocalDate > localToday)
            {
                throw new ValidationException("A punch cannot be recorded for a future date.");
            }
        }
        var targetLocalTime = hasCustomTimestamp ? (request.PunchTime ?? TimeOnly.FromDateTime(localNow)) : TimeOnly.FromDateTime(localNow);
        var effectiveLocalDt = hasCustomTimestamp ? targetLocalDate.ToDateTime(targetLocalTime) : localNow;
        var effectiveUtc = hasCustomTimestamp ? TimeZoneInfo.ConvertTimeToUtc(effectiveLocalDt, tz) : nowUtc;
        var isHistoricalDate = hasCustomTimestamp && targetLocalDate != localToday;

        var (maxAllowedHours, targetDailyHours, lateGraceMinutes, shiftStart, isOvernight) = GetShiftParameters(employee.Shift, maxPunchDurationHours);

        var existingOpenPunches = isHistoricalDate
            ? new List<EmployeePunch>()
            : await _uow.Punches.ToListAsync(
                _uow.Punches.Query().Where(p => p.EmployeeId == employeeId && p.IsOpen),
                ct);

        var shiftDayStartUtc = TimeZoneInfo.ConvertTimeToUtc(targetLocalDate.ToDateTime(TimeOnly.MinValue), tz);
        // The whole day, or an evening clock-out would be left out when HR adds a punch before it.
        var shiftDayEndUtc = shiftDayStartUtc.AddHours(isOvernight ? 36 : 24);

        EmployeePunch? staleOpenForClockOut = null;
        if (!isHistoricalDate)
        {
            foreach (var open in existingOpenPunches.Where(p => (nowUtc - p.PunchTime).TotalHours > maxAllowedHours || (!isOvernight && p.PunchTime < shiftDayStartUtc)))
            {
                open.IsOpen = false;
                open.Note = string.IsNullOrWhiteSpace(open.Note)
                    ? "Incomplete shift - missing check-out (auto-closed, needs regularization)"
                    : $"{open.Note} | Incomplete shift (auto-closed, needs regularization)";
                _uow.Punches.Update(open);
                staleOpenForClockOut = open;

                var staleLocalDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(open.PunchTime, tz));
                var staleRecord = await _uow.Attendance.GetForEmployeeDateAsync(employeeId, staleLocalDate, ct);
                if (staleRecord != null)
                {
                    staleRecord.Notes = string.IsNullOrWhiteSpace(staleRecord.Notes)
                        ? "Incomplete shift - missing check-out (auto-closed, needs regularization)"
                        : $"{staleRecord.Notes} | Incomplete shift (auto-closed, needs regularization)";
                    _uow.Attendance.Update(staleRecord);
                }
            }
        }

        var activeOpenPunch = isHistoricalDate
            ? null
            : existingOpenPunches.FirstOrDefault(p => p.IsOpen && (nowUtc - p.PunchTime).TotalHours <= maxAllowedHours);
        var queryStartUtc = (activeOpenPunch != null && activeOpenPunch.PunchTime < shiftDayStartUtc)
            ? activeOpenPunch.PunchTime
            : shiftDayStartUtc;

        var todayPunches = await _uow.Punches.ToListAsync(
            _uow.Punches.Query()
                .Where(p => p.EmployeeId == employeeId && p.PunchTime >= queryStartUtc && p.PunchTime <= shiftDayEndUtc)
                .OrderBy(p => p.PunchTime),
            ct);

        if (!hasCustomTimestamp && punchType == PunchType.ClockOut && staleOpenForClockOut != null && todayPunches.Count == 0)
        {
            await _uow.SaveChangesAsync(ct);
            var priorLocalTime = TimeZoneInfo.ConvertTimeFromUtc(staleOpenForClockOut.PunchTime, tz);
            throw new ConflictException(
                $"Your check-in from {priorLocalTime:MMM dd, yyyy hh:mm tt} exceeded the allowable shift limit ({maxAllowedHours:F0} hours) and has been closed as incomplete. Please submit an attendance regularization request.");
        }

        var lastPunch = todayPunches.LastOrDefault();

        bool isHrConsole = isHrOrAdmin;

        if (!isHrConsole && IsMobileClient(request.Device, _currentUser.ClientUserAgent) && !employee.MobilePunchAllowed)
        {
            throw new ForbiddenException("Mobile punch is not enabled for your account. Please request approval from HR.");
        }

        double? punchDistance = null;
        string? punchVerification = null;
        if (_faceOptions.EnforceOnPunch && (!isHrConsole || request.FaceDescriptor is { Length: > 0 }))
        {
            EnsureFaceMatches(employee, request.FaceDescriptor);
            // Reaching here on a phone means HR approved mobile punch, which is meant for work away from the office.
            var isApprovedMobile = IsMobileClient(request.Device, _currentUser.ClientUserAgent);
            punchDistance = await EnsureInsideOfficeAsync(request.Latitude, request.Longitude, 100, isApprovedMobile, ct);
            punchVerification = isApprovedMobile ? "Face Verified (approved mobile punch)"
                : punchDistance.HasValue ? "Face & Location Verified"
                : "Face Verified (office location not set)";
        }

        if (!isHrConsole || isOwnPunch)
        {
            if (lastPunch == null || lastPunch.PunchType == PunchType.ClockOut)
            {
                if (punchType == PunchType.BreakIn)
                {
                    throw new ValidationException("Cannot start a break without checking in first.");
                }
                if (punchType == PunchType.BreakOut)
                {
                    throw new ValidationException("Cannot end a break without checking in first.");
                }
                if (punchType == PunchType.ClockOut)
                {
                    throw new ConflictException("Cannot check out without an active check-in.");
                }
            }
            else if (lastPunch.PunchType == PunchType.ClockIn || lastPunch.PunchType == PunchType.BreakOut)
            {
                if (punchType == PunchType.ClockIn)
                {
                    throw new ConflictException("You are already checked in. Please check out or start a break.");
                }
                if (punchType == PunchType.BreakOut)
                {
                    throw new ValidationException("You are not currently on a break. You can start a break with Break In.");
                }
            }
            else if (lastPunch.PunchType == PunchType.BreakIn)
            {
                if (punchType == PunchType.ClockIn)
                {
                    throw new ConflictException("You are currently on break. Please end break (Break Out) before checking in.");
                }
                if (punchType == PunchType.BreakIn)
                {
                    throw new ConflictException("You are already on a break. Record Break Out when your break ends.");
                }
            }
        }

        if (!isHistoricalDate)
        {
            foreach (var open in existingOpenPunches)
            {
                open.IsOpen = false;
                _uow.Punches.Update(open);
            }
        }

        var punch = new EmployeePunch
        {
            EmployeeId = employeeId,
            PunchTime = effectiveUtc,
            PunchType = punchType,
            Note = request.Note,
            Device = request.Device ?? (isHrOrAdmin ? "HR Console" : "Web Browser"),
            Latitude = request.Latitude,
            Longitude = request.Longitude,
            DistanceMeters = punchDistance,
            VerificationStatus = punchVerification,
        };

        await _uow.Punches.AddAsync(punch, ct);

        var allPunches = todayPunches.Concat(new[] { punch }).OrderBy(p => p.PunchTime).ToList();
        var latestChronPunch = allPunches.Last();
        var effectivePunchType = latestChronPunch.PunchType;
        // A break added before the clock-out of a finished day does not open the day again.
        if (!isHistoricalDate && effectivePunchType != PunchType.ClockOut)
        {
            latestChronPunch.IsOpen = true;
            if (latestChronPunch != punch) _uow.Punches.Update(latestChronPunch);
        }

        var firstClockIn = allPunches.FirstOrDefault(p => p.PunchType == PunchType.ClockIn);
        var attendanceDate = firstClockIn != null
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(firstClockIn.PunchTime, tz))
            : targetLocalDate;

        TimeOnly? firstCheckIn = null;
        TimeOnly? lastCheckOut = null;
        long totalClosedSeconds = 0;
        long totalBreakSeconds = 0;
        DateTime? workIntervalOpen = null;
        DateTime? breakIntervalOpen = null;
        DateTime? lastClockOutUtc = null;

        foreach (var p in allPunches)
        {
            var pLocal = TimeZoneInfo.ConvertTimeFromUtc(p.PunchTime, tz);
            var pTimeOnly = TimeOnly.FromDateTime(pLocal);

            if (p.PunchType == PunchType.ClockIn)
            {
                firstCheckIn ??= pTimeOnly;
                if (breakIntervalOpen.HasValue)
                {
                    var diff = p.PunchTime - breakIntervalOpen.Value;
                    if (diff.TotalSeconds > 0) totalBreakSeconds += (long)diff.TotalSeconds;
                    breakIntervalOpen = null;
                }
                else if (lastClockOutUtc.HasValue)
                {
                    var diff = p.PunchTime - lastClockOutUtc.Value;
                    if (diff.TotalSeconds > 0) totalBreakSeconds += (long)diff.TotalSeconds;
                    lastClockOutUtc = null;
                }
                workIntervalOpen = p.PunchTime;
            }
            else if (p.PunchType == PunchType.BreakIn)
            {
                if (workIntervalOpen.HasValue)
                {
                    var diff = p.PunchTime - workIntervalOpen.Value;
                    if (diff.TotalSeconds > 0) totalClosedSeconds += (long)diff.TotalSeconds;
                    workIntervalOpen = null;
                }
                breakIntervalOpen = p.PunchTime;
            }
            else if (p.PunchType == PunchType.BreakOut)
            {
                if (breakIntervalOpen.HasValue)
                {
                    var diff = p.PunchTime - breakIntervalOpen.Value;
                    if (diff.TotalSeconds > 0) totalBreakSeconds += (long)diff.TotalSeconds;
                    breakIntervalOpen = null;
                }
                workIntervalOpen = p.PunchTime;
            }
            else if (p.PunchType == PunchType.ClockOut)
            {
                lastCheckOut = pTimeOnly;
                if (workIntervalOpen.HasValue)
                {
                    var diff = p.PunchTime - workIntervalOpen.Value;
                    if (diff.TotalSeconds > 0) totalClosedSeconds += (long)diff.TotalSeconds;
                    workIntervalOpen = null;
                }
                if (breakIntervalOpen.HasValue)
                {
                    var diff = p.PunchTime - breakIntervalOpen.Value;
                    if (diff.TotalSeconds > 0) totalBreakSeconds += (long)diff.TotalSeconds;
                    breakIntervalOpen = null;
                }
                lastClockOutUtc = p.PunchTime;
            }
        }

        // Include ongoing interval up to nowUtc only when punching live on today's shift and still open
        if (!isHistoricalDate && effectivePunchType != PunchType.ClockOut)
        {
            if (workIntervalOpen.HasValue)
            {
                var diff = nowUtc - workIntervalOpen.Value;
                if (diff.TotalSeconds > 0) totalClosedSeconds += (long)diff.TotalSeconds;
            }
            if (breakIntervalOpen.HasValue && effectivePunchType == PunchType.BreakIn)
            {
                var diff = nowUtc - breakIntervalOpen.Value;
                if (diff.TotalSeconds > 0) totalBreakSeconds += (long)diff.TotalSeconds;
            }
        }

        var workedHours = Math.Round((decimal)totalClosedSeconds / 3600m, 2);
        var breakMinutes = (int)Math.Round((double)totalBreakSeconds / 60.0);
        bool currentlyStillCheckedIn = (!isHistoricalDate && effectivePunchType != PunchType.ClockOut);

        // Step 4: Attendance calculations (Late arrival, early departure, overtime)
        string? step4Note = null;
        if (firstCheckIn.HasValue && firstCheckIn.Value > shiftStart.AddMinutes(lateGraceMinutes))
        {
            var lateMins = (int)(firstCheckIn.Value.ToTimeSpan() - shiftStart.ToTimeSpan()).TotalMinutes;
            step4Note = $"[Late: {lateMins}m]";
        }

        if (punchType == PunchType.ClockOut && lastCheckOut.HasValue && employee.Shift != null && !isOvernight)
        {
            if (lastCheckOut.Value < employee.Shift.EndTime)
            {
                var earlyMins = (int)(employee.Shift.EndTime.ToTimeSpan() - lastCheckOut.Value.ToTimeSpan()).TotalMinutes;
                if (earlyMins >= 5)
                {
                    step4Note = string.IsNullOrEmpty(step4Note) ? $"[Early Departure: {earlyMins}m]" : $"{step4Note} [Early Departure: {earlyMins}m]";
                }
            }
            else if (lastCheckOut.Value > employee.Shift.EndTime)
            {
                var otMins = (int)(lastCheckOut.Value.ToTimeSpan() - employee.Shift.EndTime.ToTimeSpan()).TotalMinutes;
                if (otMins >= 15)
                {
                    step4Note = string.IsNullOrEmpty(step4Note) ? $"[Overtime: {otMins}m]" : $"{step4Note} [Overtime: {otMins}m]";
                }
            }
        }

        var combinedNotes = string.IsNullOrWhiteSpace(request.Note)
            ? step4Note
            : (string.IsNullOrEmpty(step4Note) ? request.Note : $"{request.Note} | {step4Note}");

        var attendanceRecord = await _uow.Attendance.GetForEmployeeDateAsync(employeeId, attendanceDate, ct);
        if (attendanceRecord is null)
        {
            attendanceRecord = new AttendanceRecord
            {
                EmployeeId = employeeId,
                Date = attendanceDate,
                CheckIn = firstCheckIn,
                CheckOut = (effectivePunchType == PunchType.ClockOut || lastCheckOut.HasValue) ? lastCheckOut : null,
                BreakMinutes = breakMinutes,
                WorkHours = workedHours,
                Status = AttendanceStatus.Present,
                Notes = combinedNotes
            };

            if (firstCheckIn.HasValue && firstCheckIn.Value > shiftStart.AddMinutes(lateGraceMinutes))
            {
                attendanceRecord.Status = AttendanceStatus.Late;
            }

            await _uow.Attendance.AddAsync(attendanceRecord, ct);
        }
        else
        {
            attendanceRecord.CheckIn = firstCheckIn ?? attendanceRecord.CheckIn;
            if (effectivePunchType == PunchType.ClockOut || (isHistoricalDate && lastCheckOut.HasValue))
            {
                attendanceRecord.CheckOut = lastCheckOut;
            }
            else if (!isHistoricalDate)
            {
                attendanceRecord.CheckOut = null;
            }
            attendanceRecord.WorkHours = workedHours;
            attendanceRecord.BreakMinutes = breakMinutes;
            if (!string.IsNullOrWhiteSpace(combinedNotes))
            {
                attendanceRecord.Notes = combinedNotes;
            }

            // Only finalize status to HalfDay or Absent if the employee is NOT currently checked in!
            if (currentlyStillCheckedIn)
            {
                // While still working, do not downgrade to HalfDay
                if (attendanceRecord.CheckIn.HasValue && attendanceRecord.CheckIn.Value > shiftStart.AddMinutes(lateGraceMinutes))
                {
                    attendanceRecord.Status = AttendanceStatus.Late;
                }
                else
                {
                    attendanceRecord.Status = AttendanceStatus.Present;
                }
            }
            else
            {
                // Finalize status after check out based on shift target hours
                if (attendanceRecord.WorkHours >= targetDailyHours * 0.9m || attendanceRecord.WorkHours >= 7.5m)
                {
                    if (attendanceRecord.CheckIn.HasValue && attendanceRecord.CheckIn.Value > shiftStart.AddMinutes(lateGraceMinutes))
                    {
                        attendanceRecord.Status = AttendanceStatus.Late;
                    }
                    else
                    {
                        attendanceRecord.Status = AttendanceStatus.Present;
                    }
                }
                else if (attendanceRecord.WorkHours >= targetDailyHours * 0.5m || attendanceRecord.WorkHours >= 4.0m)
                {
                    attendanceRecord.Status = AttendanceStatus.HalfDay;
                }
                else if (attendanceRecord.WorkHours > 0)
                {
                    attendanceRecord.Status = AttendanceStatus.HalfDay;
                }
            }

            _uow.Attendance.Update(attendanceRecord);
        }

        var targetUser = await _uow.Users.FirstOrDefaultAsync(
            _uow.Users.Query().Where(u => u.EmployeeId == employee.Id || (employee.Email != null && u.Email == employee.Email)), ct);

        var hasCustomNote = !string.IsNullOrWhiteSpace(request.Note)
            && !request.Note.Equals("Manual Punch (HR Console)", StringComparison.OrdinalIgnoreCase)
            && !request.Note.Equals("Web Browser", StringComparison.OrdinalIgnoreCase)
            && !request.Note.Equals("Web Dashboard", StringComparison.OrdinalIgnoreCase);

        var punchLabel = punchType == PunchType.ClockIn ? "Clock In" : (punchType == PunchType.ClockOut ? "Clock Out" : "Break");
        var notifTitle = hasCustomNote ? $"HR Note: {punchLabel}" : $"{punchLabel} Activity";
        var punchWhen = isHistoricalDate ? $"{effectiveLocalDt:MMM d, yyyy, hh:mm tt}" : $"{effectiveLocalDt:hh:mm tt}";
        var punchName = punchType switch { PunchType.ClockIn => "Clock In", PunchType.ClockOut => "Clock Out", PunchType.BreakIn => "Break Start", _ => "Break End" };
        var notifMessage = hasCustomNote ? request.Note!.Trim()
            : hasCustomTimestamp ? $"HR recorded {punchName} for {employee.FirstName} {employee.LastName} ({employee.EmployeeCode}) at {punchWhen}."
            : $"{employee.FirstName} {employee.LastName} ({employee.EmployeeCode}) recorded {punchName} at {punchWhen}.";
        if (notifMessage.Length > 490) notifMessage = notifMessage.Substring(0, 490);

        await _uow.Notifications.AddAsync(new Notification
        {
            UserId = targetUser?.Id,
            IconKey = hasCustomNote ? "bell" : "clock",
            Title = notifTitle,
            Message = notifMessage,
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        try
        {
            await _uow.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex.GetType().Name.Contains("DbUpdate") || ex.Message.Contains("IX_EmployeePunches_EmployeeId_IsOpen") || ex.InnerException?.Message.Contains("IX_EmployeePunches_EmployeeId_IsOpen") == true)
        {
            // Database-level filtered unique index (IX_EmployeePunches_EmployeeId_IsOpen) caught a concurrent check-in
            throw new ConflictException("You are already checked in. Please check out before checking in again.");
        }

        var name = $"{employee.FirstName} {employee.LastName}".Trim();
        return new EmployeePunchDto(
            punch.Id,
            employee.Id,
            name,
            employee.EmployeeCode,
            punch.PunchTime,
            punch.PunchType.ToString(),
            punch.Note,
            punch.Device);
    }

    public async Task<EmployeePunchStatusDto> GetPunchStatusAsync(Guid? employeeId, CancellationToken ct = default)
    {
        var nullableId = await ResolveSelfOrExplicitEmployeeIdOrNullAsync(employeeId, ct);
        if (nullableId is null)
        {
            // Admin/HR user with no linked employee — return a safe default
            var (_, defaultTz, _) = await GetCompanyTimeZoneAsync(ct);
            return new EmployeePunchStatusDto(false, null, UtcNow, defaultTz, null, 0, 0, null, Array.Empty<EmployeePunchDto>(), false, null, null);
        }
        var targetEmpId = nullableId.Value;
        var employee = await _uow.Employees.GetWithDetailsAsync(targetEmpId, ct)
                       ?? await _uow.Employees.GetByIdAsync(targetEmpId, ct);

        var (tz, tzName, maxPunchDurationHours) = await GetCompanyTimeZoneAsync(ct);
        var nowUtc = UtcNow;
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
        var localToday = DateOnly.FromDateTime(localNow);

        var (maxAllowedHours, _, _, _, isOvernight) = GetShiftParameters(employee?.Shift, maxPunchDurationHours);

        // Fetch any open punches for this employee (pure read-only, NO SaveChanges!)
        var openPunch = await _uow.Punches.FirstOrDefaultAsync(
            _uow.Punches.Query()
                .Where(p => p.EmployeeId == targetEmpId && p.IsOpen)
                .OrderByDescending(p => p.PunchTime),
            ct);

        bool isCheckedIn = false;
        DateTime? currentOpenInUtc = null;
        bool hasForgottenCheckOut = false;
        DateOnly? forgottenCheckOutDate = null;
        string? regularizationMsg = null;

        if (openPunch != null)
        {
            var openDuration = nowUtc - openPunch.PunchTime;
            var localPunchDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(openPunch.PunchTime, tz));
            if (openDuration.TotalHours > maxAllowedHours || (!isOvernight && localPunchDate < localToday))
            {
                // Shift expired past shift end + grace period or from a previous day
                openPunch.IsOpen = false;
                _uow.Punches.Update(openPunch);
                hasForgottenCheckOut = true;
                var priorLocal = TimeZoneInfo.ConvertTimeFromUtc(openPunch.PunchTime, tz);
                forgottenCheckOutDate = DateOnly.FromDateTime(priorLocal);
                regularizationMsg = $"You did not check out from your shift on {forgottenCheckOutDate:MMM dd, yyyy}. That punch is marked as Incomplete and requires regularization.";
                isCheckedIn = false;
            }
            else
            {
                // Shift is actively ongoing (including night shifts that crossed midnight)
                isCheckedIn = true;
                currentOpenInUtc = openPunch.PunchTime;
            }
        }

        // Determine today's local date boundaries for punches display
        var localStart = localToday.ToDateTime(TimeOnly.MinValue);
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(localStart, tz);
        var localEnd = localToday.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(localEnd, tz);

        // If active open punch started prior to today (e.g. night shift), extend window to include it
        var displayStartUtc = (isCheckedIn && currentOpenInUtc.HasValue && currentOpenInUtc.Value < startUtc)
            ? currentOpenInUtc.Value.AddHours(-1)
            : startUtc;

        var punchesQuery = await _uow.Punches.ToListAsync(
            _uow.Punches.Query()
                .Where(p => p.EmployeeId == targetEmpId && p.PunchTime >= displayStartUtc && p.PunchTime < endUtc)
                .OrderBy(p => p.PunchTime),
            ct);

        long closedSeconds = 0;
        long breakSeconds = 0;
        TimeOnly? firstCheckIn = null;
        DateTime? activeCalcOpen = null;
        DateTime? activeBreakOpen = null;
        DateTime? lastClockOutUtc = null;

        foreach (var p in punchesQuery)
        {
            var pLocal = TimeZoneInfo.ConvertTimeFromUtc(p.PunchTime, tz);
            var pTimeOnly = TimeOnly.FromDateTime(pLocal);

            if (p.PunchType == PunchType.ClockIn)
            {
                firstCheckIn ??= pTimeOnly;
                if (activeBreakOpen.HasValue)
                {
                    var diff = p.PunchTime - activeBreakOpen.Value;
                    if (diff.TotalSeconds > 0) breakSeconds += (long)diff.TotalSeconds;
                    activeBreakOpen = null;
                }
                else if (lastClockOutUtc.HasValue)
                {
                    var diff = p.PunchTime - lastClockOutUtc.Value;
                    if (diff.TotalSeconds > 0) breakSeconds += (long)diff.TotalSeconds;
                    lastClockOutUtc = null;
                }
                activeCalcOpen = p.PunchTime;
            }
            else if (p.PunchType == PunchType.BreakIn)
            {
                if (activeCalcOpen.HasValue)
                {
                    var diff = p.PunchTime - activeCalcOpen.Value;
                    if (diff.TotalSeconds > 0) closedSeconds += (long)diff.TotalSeconds;
                    activeCalcOpen = null;
                }
                activeBreakOpen = p.PunchTime;
            }
            else if (p.PunchType == PunchType.BreakOut)
            {
                if (activeBreakOpen.HasValue)
                {
                    var diff = p.PunchTime - activeBreakOpen.Value;
                    if (diff.TotalSeconds > 0) breakSeconds += (long)diff.TotalSeconds;
                    activeBreakOpen = null;
                }
                activeCalcOpen = p.PunchTime;
            }
            else if (p.PunchType == PunchType.ClockOut)
            {
                if (activeCalcOpen.HasValue)
                {
                    var diff = p.PunchTime - activeCalcOpen.Value;
                    if (diff.TotalSeconds > 0) closedSeconds += (long)diff.TotalSeconds;
                    activeCalcOpen = null;
                }
                if (activeBreakOpen.HasValue)
                {
                    var diff = p.PunchTime - activeBreakOpen.Value;
                    if (diff.TotalSeconds > 0) breakSeconds += (long)diff.TotalSeconds;
                    activeBreakOpen = null;
                }
                lastClockOutUtc = p.PunchTime;
            }
        }

        var lastPunch = punchesQuery.LastOrDefault();
        bool isOnBreak = lastPunch != null && lastPunch.PunchType == PunchType.BreakIn;
        if (lastPunch != null)
        {
            if (lastPunch.PunchType == PunchType.ClockOut)
            {
                isCheckedIn = false;
                currentOpenInUtc = null;
            }
            else if (lastPunch.PunchType == PunchType.ClockIn || lastPunch.PunchType == PunchType.BreakIn || lastPunch.PunchType == PunchType.BreakOut)
            {
                isCheckedIn = true;
                currentOpenInUtc = openPunch?.PunchTime ?? lastPunch.PunchTime;
            }
        }

        long liveOngoingSeconds = 0;
        if (isCheckedIn)
        {
            if (activeCalcOpen.HasValue)
            {
                var ongoing = nowUtc - activeCalcOpen.Value;
                if (ongoing.TotalSeconds > 0) liveOngoingSeconds = (long)ongoing.TotalSeconds;
            }
            if (activeBreakOpen.HasValue && isOnBreak)
            {
                var ongoing = nowUtc - activeBreakOpen.Value;
                if (ongoing.TotalSeconds > 0) breakSeconds += (long)ongoing.TotalSeconds;
            }
        }

        var workedHours = Math.Round((decimal)(closedSeconds + liveOngoingSeconds) / 3600m, 2);
        var empName = employee == null ? "—" : $"{employee.FirstName} {employee.LastName}".Trim();
        var empCode = employee?.EmployeeCode ?? "—";

        var punchDtos = punchesQuery
            .OrderByDescending(p => p.PunchTime)
            .Select(p => new EmployeePunchDto(
                p.Id,
                p.EmployeeId,
                empName,
                empCode,
                p.PunchTime,
                p.PunchType.ToString(),
                p.Note,
                p.Device))
            .ToList();

        var shiftName = employee?.Shift?.Name ?? "General Shift";
        var shiftTiming = employee?.Shift != null
            ? $"{DateTime.Today.Add(employee.Shift.StartTime.ToTimeSpan()):hh:mm tt} – {DateTime.Today.Add(employee.Shift.EndTime.ToTimeSpan()):hh:mm tt}"
            : "09:00 AM – 06:00 PM";

        return new EmployeePunchStatusDto(
            IsCheckedIn: isCheckedIn,
            LastPunchTimeUtc: punchesQuery.LastOrDefault()?.PunchTime ?? openPunch?.PunchTime,
            ServerTimeUtc: nowUtc,
            CompanyTimeZone: tzName,
            FirstCheckInTime: firstCheckIn?.ToString("hh:mm tt"),
            WorkedHoursToday: workedHours,
            WorkedSecondsToday: closedSeconds + liveOngoingSeconds,
            CurrentCheckInTimeUtc: currentOpenInUtc,
            TodayPunches: punchDtos,
            HasForgottenCheckOut: hasForgottenCheckOut,
            ForgottenCheckOutDate: forgottenCheckOutDate,
            RegularizationMessage: regularizationMsg,
            IsOnBreak: isOnBreak,
            BreakSecondsToday: breakSeconds,
            ShiftName: shiftName,
            ShiftTiming: shiftTiming);
    }

    public async Task<IReadOnlyList<EmployeePunchDto>> GetTodayPunchesAsync(Guid? employeeId, CancellationToken ct = default)
    {
        var nullableId = await ResolveSelfOrExplicitEmployeeIdOrNullAsync(employeeId, ct);
        if (nullableId is null)
            return Array.Empty<EmployeePunchDto>();
        var targetEmpId = nullableId.Value;
        var (tz, _, _) = await GetCompanyTimeZoneAsync(ct);
        var companySettings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        var workingDaysPerWeek = companySettings?.WorkingDaysPerWeek ?? 5.0m;
        var nowUtc = UtcNow;
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
        var localToday = DateOnly.FromDateTime(localNow);

        var localStart = localToday.ToDateTime(TimeOnly.MinValue);
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(localStart, tz);
        var localEnd = localToday.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(localEnd, tz);

        var punches = await _uow.Punches.ToListAsync(
            _uow.Punches.Query()
                .Where(p => p.EmployeeId == targetEmpId && p.PunchTime >= startUtc && p.PunchTime < endUtc)
                .OrderByDescending(p => p.PunchTime),
            ct);

        var emp = await _uow.Employees.GetByIdAsync(targetEmpId, ct);
        var name = emp is null ? "—" : $"{emp.FirstName} {emp.LastName}".Trim();
        var code = emp?.EmployeeCode ?? "—";

        return punches.Select(p => new EmployeePunchDto(
            p.Id,
            p.EmployeeId,
            name,
            code,
            p.PunchTime,
            p.PunchType.ToString(),
            p.Note,
            p.Device)).ToList();
    }

    public async Task<TodayAttendanceOverviewDto> GetTodayOverviewAsync(DateOnly? targetDate = null, string? search = null, CancellationToken ct = default)
    {
        var (tz, _, _) = await GetCompanyTimeZoneAsync(ct);
        var companySettings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        var workingDaysPerWeek = companySettings?.WorkingDaysPerWeek ?? 5.0m;
        var nowUtc = UtcNow;
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
        var localToday = DateOnly.FromDateTime(localNow);
        var target = targetDate ?? localToday;

        var scope = _currentUser.TeamScope();
        var employees = (await _uow.Employees.ListWithDepartmentAsync(ct)).Where(e => scope is null || scope.Contains(e.Id)).ToList();
        var dateRecords = await _uow.Attendance.ToListAsync(
            _uow.Attendance.Query()
                .Where(a => a.Date == target)
                .Select(a => new { a.EmployeeId, a.CheckIn, a.CheckOut, a.WorkHours, a.Status, a.Notes }),
            ct);
        var recordByEmp = dateRecords.GroupBy(r => r.EmployeeId).ToDictionary(g => g.Key, g => g.First());

        var dateLeaves = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query().Where(l => l.Status == LeaveStatus.Approved && l.FromDate <= target && l.ToDate >= target),
            ct);
        var leaveByEmp = dateLeaves.GroupBy(l => l.EmployeeId).ToDictionary(g => g.Key, g => g.First());

        // Fetch day's punches to capture any real-time punches
        var targetStartUtc = TimeZoneInfo.ConvertTimeToUtc(target.ToDateTime(TimeOnly.MinValue), tz);
        var targetEndUtc = TimeZoneInfo.ConvertTimeToUtc(target.AddDays(1).ToDateTime(TimeOnly.MinValue), tz);
        var dayPunches = await _uow.Punches.ToListAsync(
            _uow.Punches.Query()
                .Where(p => p.PunchTime >= targetStartUtc && p.PunchTime < targetEndUtc),
            ct);
        var punchesByEmp = dayPunches
            .GroupBy(p => p.EmployeeId)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.PunchTime).ToList());

        var holidays = await _uow.Holidays.ToListAsync(
            _uow.Holidays.Query().Where(h => h.Date <= target && (h.EndDate ?? h.Date) >= target),
            ct);

        var presentList = new List<AttendancePersonDto>();
        var absentList = new List<AttendancePersonDto>();
        var onLeaveList = new List<AttendancePersonDto>();
        var lateList = new List<AttendancePersonDto>();
        var offList = new List<AttendancePersonDto>();

        var servingNotice = await EmployeeAccess.ServingNoticeIdsAsync(_uow, target, ct);
        bool IsTracked(Employee e) => e.Status is EmploymentStatus.Active or EmploymentStatus.OnLeave
            || (e.Status == EmploymentStatus.Offboarding && servingNotice.Contains(e.Id));

        foreach (var emp in employees.Where(IsTracked))
        {
            var name = $"{emp.FirstName} {emp.LastName}".Trim();
            var dept = emp.Department?.Name ?? "General";
            var desig = emp.Designation?.Name ?? emp.JobTitle;

            punchesByEmp.TryGetValue(emp.Id, out var empPunches);
            var hasPunches = empPunches != null && empPunches.Count > 0;
            var hasRecord = recordByEmp.TryGetValue(emp.Id, out var rec);

            if (hasRecord && rec != null && (rec.CheckIn is not null || rec.Status == AttendanceStatus.Present || rec.Status == AttendanceStatus.Late || rec.Status == AttendanceStatus.HalfDay))
            {
                var person = new AttendancePersonDto(
                    emp.Id,
                    name,
                    emp.EmployeeCode,
                    dept,
                    desig,
                    rec.CheckIn?.ToString("hh:mm tt"),
                    null,
                    rec.CheckOut?.ToString("hh:mm tt"),
                    rec.WorkHours,
                    rec.Status.ToString(),
                    LeftEarly(emp.Shift, rec.Status.ToString(), rec.CheckOut));
                presentList.Add(person);
                if (rec.Status == AttendanceStatus.Late)
                {
                    lateList.Add(person);
                }
            }
            else if (hasPunches)
            {
                var firstIn = empPunches!.FirstOrDefault(p => p.PunchType == PunchType.ClockIn);
                var lastOut = empPunches!.LastOrDefault(p => p.PunchType == PunchType.ClockOut);
                TimeOnly? inTime = firstIn != null ? TimeOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(firstIn.PunchTime, tz)) : null;
                TimeOnly? outTime = lastOut != null ? TimeOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(lastOut.PunchTime, tz)) : null;

                var (_, _, lateGraceMinutes, shiftStart, _) = GetShiftParameters(emp.Shift);
                var isLate = inTime.HasValue && inTime.Value > shiftStart.AddMinutes(lateGraceMinutes);
                var statusStr = isLate ? "Late" : "Present";

                var person = new AttendancePersonDto(
                    emp.Id,
                    name,
                    emp.EmployeeCode,
                    dept,
                    desig,
                    inTime?.ToString("hh:mm tt"),
                    null,
                    outTime?.ToString("hh:mm tt"),
                    0m,
                    statusStr,
                    LeftEarly(emp.Shift, statusStr, outTime));
                presentList.Add(person);
                if (isLate)
                {
                    lateList.Add(person);
                }
            }
            else if (leaveByEmp.TryGetValue(emp.Id, out var leave))
            {
                onLeaveList.Add(new AttendancePersonDto(
                    emp.Id,
                    name,
                    emp.EmployeeCode,
                    dept,
                    desig,
                    null,
                    leave.Reason,
                    null,
                    0,
                    "OnLeave"));
            }
            else if (emp.Status == EmploymentStatus.OnLeave)
            {
                onLeaveList.Add(new AttendancePersonDto(
                    emp.Id,
                    name,
                    emp.EmployeeCode,
                    dept,
                    desig,
                    null,
                    "Approved Leave",
                    null,
                    0,
                    "OnLeave"));
            }
            else if (emp.JoinDate > target
                     || holidays.Any(h => OrganizationService.HolidayAppliesToEmployee(h, emp))
                     || IsEmployeeWeekOff(emp, target, workingDaysPerWeek))
            {
                // Not joined yet, public holiday or weekly off: do not mark absent
                offList.Add(new AttendancePersonDto(emp.Id, name, emp.EmployeeCode, dept, desig, null, null, Status: "Off"));
            }
            else
            {
                absentList.Add(new AttendancePersonDto(
                    emp.Id,
                    name,
                    emp.EmployeeCode,
                    dept,
                    desig,
                    null,
                    null,
                    null,
                    0,
                    "Absent"));
            }
        }

        offList.AddRange(employees.Where(e => !IsTracked(e)).Select(e => new AttendancePersonDto(
            e.Id, $"{e.FirstName} {e.LastName}".Trim(), e.EmployeeCode, e.Department?.Name ?? "General", e.Designation?.Name ?? e.JobTitle, null, null, Status: "Off")));

        var totalActiveTracked = employees.Count(e => IsTracked(e) && e.JoinDate <= target);
        var totalPresentCount = presentList.Count;
        var totalAbsentCount = absentList.Count;
        var totalOnLeaveCount = onLeaveList.Count;
        var totalLateCount = lateList.Count;

        // The counts above stay for the whole company; only the lists follow the search.
        IReadOnlyList<AttendancePersonDto> Found(IReadOnlyList<AttendancePersonDto> people) =>
            people.Matching(search, p => p.EmployeeName, p => p.EmployeeCode, p => p.Department,
                p => p.Status == "OnLeave" ? "On Leave" : p.Status);

        return new TodayAttendanceOverviewDto(
            totalActiveTracked,
            totalPresentCount,
            totalAbsentCount,
            totalOnLeaveCount,
            totalLateCount,
            Found(presentList),
            Found(absentList),
            Found(onLeaveList),
            Found(lateList),
            presentList.Count(p => p.Status == nameof(AttendanceStatus.Present)),
            presentList.Count(p => p.IsEarlyOut),
            Found(offList));
    }

    /// <summary>Today's records, or the most recent day that has any records.</summary>
    private async Task<IReadOnlyList<AttendanceRecord>> LoadLatestDayAsync(CancellationToken ct)
    {
        var (tz, _, _) = await GetCompanyTimeZoneAsync(ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(UtcNow, tz));
        var records = await _uow.Attendance.ListByDateAsync(today, ct);
        if (records.Count > 0) return records;

        var latest = await _uow.Attendance.FirstOrDefaultAsync(
            _uow.Attendance.Query().OrderByDescending(r => r.Date).Select(r => (DateOnly?)r.Date),
            ct);

        return latest is { } date ? await _uow.Attendance.ListByDateAsync(date, ct) : Array.Empty<AttendanceRecord>();
    }

    private async Task<Guid> ResolveEmployeeIdAsync(Guid? explicitId, CancellationToken ct)
    {
        if (explicitId is { } id && id != Guid.Empty)
        {
            _currentUser.EnsureCanAccessEmployee(id);
            return id;
        }
        if (_currentUser.EmployeeId is { } own) return own;
        _currentUser.EnsureCanAccessEmployee(Guid.Empty);

        var first = await _uow.Employees.FirstOrDefaultAsync(
            _uow.Employees.Query().OrderBy(e => e.EmployeeCode).Select(e => (Guid?)e.Id),
            ct);

        return first ?? throw new NotFoundException("No employees exist yet.");
    }

    private static AttendanceRecordDto ToDto(AttendanceRecord r)
    {
        var name = r.Employee is null ? "—" : $"{r.Employee.FirstName} {r.Employee.LastName}".Trim();
        return new AttendanceRecordDto(
            r.Id,
            r.EmployeeId,
            name,
            Formatting.Initials(name),
            r.Date,
            r.CheckIn?.ToString("HH:mm"),
            r.CheckOut?.ToString("HH:mm"),
            r.BreakMinutes,
            r.WorkHours,
            r.Status.ToString());
    }

    /// <summary>Applies a batch of captured punches (dedupe + attendance sync). Used by the face terminal.</summary>
    private async Task<PunchBatchResult> ProcessPunchBatchAsync(PunchBatchRequest request, CancellationToken ct = default)
    {
        if (request.Punches == null || request.Punches.Count == 0)
        {
            return new PunchBatchResult(true, 0, 0, 0, Array.Empty<string>(), "No punches received in payload.");
        }

        var processedCount = 0;
        var ignoredDuplicates = 0;
        var unmatchedCodes = new List<string>();

        // Normalise the payload once so every lookup below is in-memory
        // (previously each punch issued 3-4 separate database queries).
        var items = request.Punches
            .Where(i => !string.IsNullOrWhiteSpace(i.EmployeeCode))
            .Select(i => new
            {
                Code = i.EmployeeCode.Trim(),
                Item = i,
                Utc = i.PunchTime.Kind == DateTimeKind.Utc ? i.PunchTime : i.PunchTime.ToUniversalTime(),
            })
            .ToList();

        if (items.Count == 0)
        {
            return new PunchBatchResult(
                true,
                request.Punches.Count,
                0,
                0,
                Array.Empty<string>(),
                $"Synced 0 punch(es) from {request.DeviceSerial}. 0 duplicate(s) ignored.");
        }

        var (compTz, _, _) = await GetCompanyTimeZoneAsync(ct);

        var codes = items.Select(x => x.Code.ToUpperInvariant()).Distinct().ToList();

        // One query for every referenced employee.
        var employees = (await _uow.Employees.ToListAsync(
            _uow.Employees.Query().Where(e => codes.Contains(e.EmployeeCode.Trim().ToUpper())), ct)).ToList();

        var employeeByCode = employees
            .GroupBy(e => e.EmployeeCode.Trim().ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First());

        var employeeIds = employees.Select(e => e.Id).Distinct().ToList();

        var localDates = items
            .Select(x => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(x.Utc, compTz)))
            .Distinct()
            .ToList();

        // Expand query window using company-local day bounds so timezone offsets don't split a shift day.
        var minLocalDayStartUtc = TimeZoneInfo.ConvertTimeToUtc(localDates.Min().ToDateTime(TimeOnly.MinValue), compTz);
        var maxLocalDayEndUtc = TimeZoneInfo.ConvertTimeToUtc(localDates.Max().AddDays(1).ToDateTime(TimeOnly.MinValue), compTz);
        var windowFrom = minLocalDayStartUtc.AddMinutes(-5);
        var windowTo = maxLocalDayEndUtc.AddMinutes(5);

        var punchesByEmployee = (await _uow.Punches.ToListAsync(
                _uow.Punches.Query().Where(p => employeeIds.Contains(p.EmployeeId)
                    && p.PunchTime >= windowFrom && p.PunchTime <= windowTo),
                ct))
            .GroupBy(p => p.EmployeeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Load ALL open punches across all dates for these employees so IX_EmployeePunches_EmployeeId_IsOpen never fails
        // when an employee has an unclosed punch from a previous day.
        var openPunchesByEmployee = (await _uow.Punches.ToListAsync(
                _uow.Punches.Query().Where(p => employeeIds.Contains(p.EmployeeId) && p.IsOpen),
                ct))
            .GroupBy(p => p.EmployeeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // One query for the attendance records covering the affected employee/local-date pairs.
        var recordByKey = (await _uow.Attendance.ToListAsync(
                _uow.Attendance.Query().Where(a => employeeIds.Contains(a.EmployeeId) && localDates.Contains(a.Date)),
                ct))
            .GroupBy(a => (a.EmployeeId, a.Date))
            .ToDictionary(g => g.Key, g => g.First());

        var acceptedTimes = new Dictionary<Guid, List<DateTime>>();
        var newlyAdded = new HashSet<(Guid EmployeeId, DateOnly Date)>();

        foreach (var entry in items)
        {
            if (!employeeByCode.TryGetValue(entry.Code.ToUpperInvariant(), out var employee))
            {
                if (!unmatchedCodes.Contains(entry.Code))
                {
                    unmatchedCodes.Add(entry.Code);
                }
                continue;
            }

            var itemUtc = entry.Utc;
            var localItem = TimeZoneInfo.ConvertTimeFromUtc(itemUtc, compTz);
            var dateOnly = DateOnly.FromDateTime(localItem);
            var timeOnly = TimeOnly.FromDateTime(localItem);

            var knownPunches = punchesByEmployee.TryGetValue(employee.Id, out var known) ? known : new List<EmployeePunch>();
            var accepted = acceptedTimes.TryGetValue(employee.Id, out var times) ? times : new List<DateTime>();

            // Determine punch type using company-local day bounds
            if (!Enum.TryParse<PunchType>(entry.Item.PunchType, true, out var punchType))
            {
                var startOfDayUtc = TimeZoneInfo.ConvertTimeToUtc(dateOnly.ToDateTime(TimeOnly.MinValue), compTz);
                var endOfDayUtc = TimeZoneInfo.ConvertTimeToUtc(dateOnly.AddDays(1).ToDateTime(TimeOnly.MinValue), compTz);
                var todayCount = knownPunches.Count(p => p.PunchTime >= startOfDayUtc && p.PunchTime < endOfDayUtc);
                punchType = (todayCount % 2 == 0) ? PunchType.ClockIn : PunchType.ClockOut;
            }

            // Deduplicate: ignore ONLY if the exact same punch type occurred within 20 seconds, or any punch occurred within 3 seconds.
            var isDuplicate = knownPunches.Any(p =>
                (p.PunchType == punchType && Math.Abs((p.PunchTime - itemUtc).TotalSeconds) < 20) ||
                Math.Abs((p.PunchTime - itemUtc).TotalSeconds) < 3)
                || accepted.Any(t => Math.Abs((t - itemUtc).TotalSeconds) < 3);

            if (isDuplicate)
            {
                ignoredDuplicates++;
                continue;
            }

            accepted.Add(itemUtc);
            acceptedTimes[employee.Id] = accepted;

            // Close any previous open punches (across all prior days) for this employee before adding the new punch
            if (openPunchesByEmployee.TryGetValue(employee.Id, out var previousOpenPunches))
            {
                foreach (var op in previousOpenPunches)
                {
                    if (op.IsOpen)
                    {
                        op.IsOpen = false;
                        _uow.Punches.Update(op);
                    }
                }
                previousOpenPunches.Clear();
            }

            var rawDevice = entry.Item.DeviceName ?? (!string.IsNullOrWhiteSpace(request.DeviceSerial) ? request.DeviceSerial : "Face Terminal");
            var deviceName = rawDevice.Length > 80 ? rawDevice[..80] : rawDevice;
            var rawNote = entry.Item.Note ?? $"Face scan ({request.DeviceSerial})";
            var note = rawNote.Length > 250 ? rawNote[..250] : rawNote;

            var punch = new EmployeePunch
            {
                EmployeeId = employee.Id,
                PunchTime = itemUtc,
                PunchType = punchType,
                Note = note,
                Device = deviceName,
                IsOpen = (punchType != PunchType.ClockOut),
                Latitude = entry.Item.Latitude,
                Longitude = entry.Item.Longitude,
                DistanceMeters = entry.Item.DistanceMeters,
                VerificationStatus = entry.Item.VerificationStatus
            };
            await _uow.Punches.AddAsync(punch, ct);
            if (punch.IsOpen)
            {
                if (!openPunchesByEmployee.TryGetValue(employee.Id, out var openList))
                {
                    openList = new List<EmployeePunch>();
                    openPunchesByEmployee[employee.Id] = openList;
                }
                openList.Add(punch);
            }
            if (!punchesByEmployee.TryGetValue(employee.Id, out var empKnownList))
            {
                empKnownList = new List<EmployeePunch>();
                punchesByEmployee[employee.Id] = empKnownList;
            }
            empKnownList.Add(punch);

            // Synchronise with AttendanceRecord using company timezone
            var key = (employee.Id, dateOnly);

            if (!recordByKey.TryGetValue(key, out var todayRecord))
            {
                var shiftStart = employee.Shift?.StartTime ?? new TimeOnly(9, 0);
                var isLate = punchType == PunchType.ClockIn && timeOnly > shiftStart.AddMinutes(15);

                todayRecord = new AttendanceRecord
                {
                    EmployeeId = employee.Id,
                    Date = dateOnly,
                    CheckIn = punchType == PunchType.ClockIn ? timeOnly : null,
                    CheckOut = punchType == PunchType.ClockOut ? timeOnly : null,
                    BreakMinutes = 0,
                    WorkHours = 0,
                    Status = isLate ? AttendanceStatus.Late : AttendanceStatus.Present
                };
                await _uow.Attendance.AddAsync(todayRecord, ct);
                recordByKey[key] = todayRecord;
                newlyAdded.Add(key);
            }
            else
            {
                if (punchType == PunchType.ClockIn)
                {
                    if (todayRecord.CheckIn is null || timeOnly < todayRecord.CheckIn)
                    {
                        todayRecord.CheckIn = timeOnly;
                    }
                }
                else if (punchType == PunchType.ClockOut)
                {
                    if (todayRecord.CheckOut is null || timeOnly > todayRecord.CheckOut)
                    {
                        todayRecord.CheckOut = timeOnly;
                    }
                }

                if (todayRecord.CheckIn is { } inT && todayRecord.CheckOut is { } outT)
                {
                    var span = outT - inT;
                    var totalHours = (decimal)Math.Max(0, span.TotalHours) - (todayRecord.BreakMinutes / 60m);
                    todayRecord.WorkHours = Math.Round(Math.Max(0, totalHours), 2);
                    if (todayRecord.WorkHours >= 7.5m)
                    {
                        todayRecord.Status = AttendanceStatus.Present;
                    }
                    else if (todayRecord.WorkHours >= 4m)
                    {
                        todayRecord.Status = AttendanceStatus.HalfDay;
                    }
                }

                // Pre-loaded records are untracked; a record added in this same payload already is.
                if (!newlyAdded.Contains(key))
                {
                    _uow.Attendance.Update(todayRecord);
                }
            }

            processedCount++;
        }

        await _uow.SaveChangesAsync(ct);

        var msg = $"Synced {processedCount} punch(es) from {request.DeviceSerial}. {ignoredDuplicates} duplicate(s) ignored.";
        if (unmatchedCodes.Count > 0)
        {
            msg += $" Unmatched codes: {string.Join(", ", unmatchedCodes)}.";
        }

        return new PunchBatchResult(
            Success: true,
            TotalReceived: request.Punches.Count,
            ProcessedCount: processedCount,
            IgnoredDuplicates: ignoredDuplicates,
            UnmatchedCodes: unmatchedCodes,
            Message: msg
        );
    }

    public async Task<IReadOnlyList<EnrolledFaceDto>> GetEnrolledFacesAsync(CancellationToken ct = default)
    {
        // Biometric templates are only listed for HR terminals; everyone else sees just their own.
        var scope = _currentUser.SelfServiceScope();
        var employees = await _uow.Employees.ToListAsync(
            _uow.Employees.Query().Where(e =>
                (scope == null || e.Id == scope) &&
                !string.IsNullOrEmpty(e.FaceDescriptor) &&
                e.Status != EmploymentStatus.Terminated &&
                e.Status != EmploymentStatus.Resigned),
            ct);

        var exitRecords = (await _uow.OffboardingRecords.ListAsync(ct)).ToLookup(o => o.EmployeeId);
        var today = await EmployeeAccess.CompanyTodayAsync(_uow, ct);

        // Face data can be replayed to sign in, so an administrator's is only given to administrators.
        var adminIds = new HashSet<Guid>();
        if (_currentUser.IsAuthenticated && !RoleGuard.IsAdmin(_currentUser.Role))
        {
            var adminRoleIds = (await _uow.Roles.ListAsync(ct)).Where(r => RoleGuard.IsAdmin(r.Code)).Select(r => r.Id).ToList();
            var admins = await _uow.Users.ToListAsync(_uow.Users.Query().Where(u => adminRoleIds.Contains(u.RoleId)), ct);
            adminIds = employees
                .Where(e => e.Id != _currentUser.EmployeeId && admins.Any(u => u.EmployeeId == e.Id || string.Equals(u.Email, e.Email, StringComparison.OrdinalIgnoreCase)))
                .Select(e => e.Id)
                .ToHashSet();
        }

        var enrolled = new List<EnrolledFaceDto>(employees.Count);
        foreach (var e in employees)
        {
            if (adminIds.Contains(e.Id)) continue;

            if (EmployeeAccess.IsBlocked(e.Status, exitRecords[e.Id].ToList(), today))
            {
                continue;
            }

            var parsed = FaceBiometricMatcher.TryParseDescriptor(e.FaceDescriptor);
            if (parsed is null ||
                FaceBiometricMatcher.IsPlaceholderDescriptor(parsed, e.FacePhotoUrl, _faceOptions.ExpectedDescriptorLength))
            {
                continue;
            }

            var canonical = FaceBiometricMatcher.NormalizeToScale(parsed, _faceOptions.CanonicalClientDescriptorNorm);
            enrolled.Add(new EnrolledFaceDto(
                EmployeeId: e.Id,
                EmployeeCode: e.EmployeeCode,
                FullName: e.FullName,
                Department: e.Department?.Name ?? e.JobTitle ?? "Staff",
                AvatarUrl: e.FacePhotoUrl,
                FaceDescriptor: FaceBiometricMatcher.SerializeDescriptor(canonical),
                EnrolledAtUtc: e.FaceEnrolledAtUtc));
        }

        return enrolled;
    }

    private static float[]? ParseFaceDescriptor(string? json) =>
        FaceBiometricMatcher.TryParseDescriptor(json);

    private static double ComputeEuclideanDistance(float[] storedDescriptor, float[] candidateDescriptor)
    {
        double sumSq = 0.0;
        for (int i = 0; i < storedDescriptor.Length; i++)
        {
            var diff = storedDescriptor[i] - candidateDescriptor[i];
            sumSq += diff * diff;
        }
        return Math.Sqrt(sumSq);
    }

    public async Task<bool> EnrollFaceAsync(Guid employeeId, EnrollFaceRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsureCanAccessEmployee(employeeId);
        var employee = await _uow.Employees.GetByIdAsync(employeeId, ct)
            ?? throw NotFoundException.For("Employee", employeeId);

        EnsureCanReplaceFace(employee);
        // A registered face can sign in, so changing an administrator's face would take over the account.
        await RoleGuard.EnsureCanManageAsync(_uow, _currentUser, employee, ct);

        if (await EmployeeAccess.IsBlockedAsync(_uow, employee, ct))
        {
            throw new ForbiddenException("Cannot enroll face biometric for an inactive or offboarded employee.");
        }

        var candidateDescriptor = FaceBiometricMatcher.ParseAndValidateDescriptor(
            request.FaceDescriptor,
            _faceOptions.ExpectedDescriptorLength);

        var candidatePhoto = request.FacePhotoUrl?.Trim();

        // Prevent enrolling the same face across multiple distinct employee records
        var otherEmployees = await _uow.Employees.ToListAsync(
            _uow.Employees.Query().Where(e => e.Id != employeeId && (!string.IsNullOrEmpty(e.FaceDescriptor) || !string.IsNullOrEmpty(e.FacePhotoUrl))),
            ct);

        foreach (var other in otherEmployees)
        {
            if (!string.IsNullOrWhiteSpace(candidatePhoto) &&
                !string.IsNullOrWhiteSpace(other.FacePhotoUrl) &&
                string.Equals(candidatePhoto, other.FacePhotoUrl.Trim(), StringComparison.Ordinal))
            {
                throw new ValidationException($"Duplicate face detected: this photo is already registered to {other.FullName} ({other.EmployeeCode}). Each employee must have a unique face biometric.");
            }

            var existingDescriptor = FaceBiometricMatcher.TryParseDescriptor(other.FaceDescriptor);
            if (existingDescriptor is null ||
                FaceBiometricMatcher.IsPlaceholderDescriptor(existingDescriptor, other.FacePhotoUrl, _faceOptions.ExpectedDescriptorLength))
            {
                continue;
            }

            var metrics = FaceBiometricMatcher.CompareUnitDescriptors(existingDescriptor, candidateDescriptor);
            if (metrics.UnitDistance <= _faceOptions.DuplicateMaxUnitDistance)
            {
                throw new ValidationException($"Duplicate face detected: this face is already registered to {other.FullName} ({other.EmployeeCode}). Each employee must have a unique face biometric.");
            }
        }

        var canonicalDescriptor = FaceBiometricMatcher.NormalizeToScale(candidateDescriptor, _faceOptions.CanonicalClientDescriptorNorm);
        employee.FaceDescriptor = FaceBiometricMatcher.SerializeDescriptor(canonicalDescriptor);
        if (!string.IsNullOrWhiteSpace(candidatePhoto))
        {
            employee.FacePhotoUrl = candidatePhoto;
        }
        employee.FaceEnrolledAtUtc = DateTime.UtcNow;

        await _uow.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> RemoveFaceAsync(Guid employeeId, CancellationToken ct = default)
    {
        _currentUser.EnsureCanAccessEmployee(employeeId);
        var employee = await _uow.Employees.GetByIdAsync(employeeId, ct)
            ?? throw NotFoundException.For("Employee", employeeId);

        EnsureCanReplaceFace(employee);
        await RoleGuard.EnsureCanManageAsync(_uow, _currentUser, employee, ct);
        employee.FaceDescriptor = null;
        employee.FaceEnrolledAtUtc = null;

        await _uow.SaveChangesAsync(ct);
        return true;
    }

    public async Task<FacePunchResultDto> ProcessFacePunchAsync(FacePunchRequest request, CancellationToken ct = default)
    {
        Employee? employee = null;
        if (request.EmployeeId.HasValue && request.EmployeeId.Value != Guid.Empty)
        {
            employee = await _uow.Employees.GetByIdAsync(request.EmployeeId.Value, ct);
        }
        else if (!string.IsNullOrWhiteSpace(request.EmployeeCode))
        {
            var code = request.EmployeeCode.Trim();
            employee = await _uow.Employees.FirstOrDefaultAsync(
                _uow.Employees.Query().Where(e => e.EmployeeCode.ToLower() == code.ToLower()), ct);
        }

        if (employee is null)
        {
            return new FacePunchResultDto(
                Success: false,
                EmployeeId: Guid.Empty,
                EmployeeCode: request.EmployeeCode ?? string.Empty,
                EmployeeName: "Unknown Employee",
                PunchType: request.PunchType ?? "ClockIn",
                PunchTime: DateTime.UtcNow,
                Status: "Unmatched",
                Message: "Face recognized but employee record not found in system."
            );
        }

        if (_faceOptions.EnforceOnPunch)
        {
            if (await EmployeeAccess.IsBlockedAsync(_uow, employee, ct) ||
                employee.Status is EmploymentStatus.Left or EmploymentStatus.Inactive)
            {
                throw new ForbiddenException($"{employee.FullName} is no longer active and cannot punch.");
            }
            EnsureFaceMatches(employee, request.FaceDescriptor);
        }

        var office = await GetOfficeLocationAsync(100, ct);
        var AllowedRadiusMeters = office?.RadiusMeters ?? 0;

        double? validatedLat = request.Latitude;
        double? validatedLon = request.Longitude;
        double? validatedDistance = null;
        string? verificationStatus = null;

        var isQrTerminal = string.Equals(request.Device, "QR Attendance Terminal", StringComparison.OrdinalIgnoreCase);

        if (office is null)
        {
            verificationStatus = "Face Verified (office location not set)";
        }
        else if (validatedLat.HasValue && validatedLon.HasValue)
        {
            var dist = CalculateHaversineDistance(validatedLat.Value, validatedLon.Value, office.Value.Latitude, office.Value.Longitude);
            if (dist > AllowedRadiusMeters)
            {
                return new FacePunchResultDto(
                    Success: false,
                    EmployeeId: employee.Id,
                    EmployeeCode: employee.EmployeeCode,
                    EmployeeName: employee.FullName,
                    PunchType: request.PunchType ?? "ClockIn",
                    PunchTime: DateTime.UtcNow,
                    Status: "OutsideGeofence",
                    Message: $"Outside allowed office zone ({dist:F0}m away). Please move within {AllowedRadiusMeters:F0}m of the office to punch."
                );
            }
            validatedDistance = Math.Round(dist, 1);
            verificationStatus = $"Face & Geofence ({AllowedRadiusMeters:F0}m) Verified";
        }
        else if (isQrTerminal)
        {
            return new FacePunchResultDto(
                Success: false,
                EmployeeId: employee.Id,
                EmployeeCode: employee.EmployeeCode,
                EmployeeName: employee.FullName,
                PunchType: request.PunchType ?? "ClockIn",
                PunchTime: DateTime.UtcNow,
                Status: "LocationRequired",
                Message: $"Location access is required. Please enable GPS and move within {AllowedRadiusMeters:F0}m of the office to punch."
            );
        }

        var confidencePct = request.Confidence.HasValue ? $"{(int)(request.Confidence.Value * 100)}%" : "verified";
        var deviceName = !string.IsNullOrWhiteSpace(request.Device) ? request.Device : "Face Attendance Kiosk";

        var syncRequest = new PunchBatchRequest(
            DeviceSerial: deviceName,
            DeviceLocation: "Office Face Terminal",
            Punches: new[]
            {
                new PunchBatchItem(
                    EmployeeCode: employee.EmployeeCode,
                    PunchTime: DateTime.UtcNow,
                    PunchType: request.PunchType,
                    DeviceName: deviceName,
                    Note: validatedDistance.HasValue
                        ? $"Face scan ({confidencePct} match | GPS Dist: {validatedDistance.Value:F1}m)"
                        : $"Face Recognition scan ({confidencePct} match)",
                    Latitude: validatedLat,
                    Longitude: validatedLon,
                    DistanceMeters: validatedDistance,
                    VerificationStatus: verificationStatus
                )
            }
        );

        var syncResult = await ProcessPunchBatchAsync(syncRequest, ct);
        var (compTz, _, _) = await GetCompanyTimeZoneAsync(ct);
        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(UtcNow, compTz));
        var todayRecord = await _uow.Attendance.GetForEmployeeDateAsync(employee.Id, localToday, ct);
        var latestPunch = await _uow.Punches.FirstOrDefaultAsync(
            _uow.Punches.Query().Where(p => p.EmployeeId == employee.Id).OrderByDescending(p => p.PunchTime),
            ct);

        var isClockOut = string.Equals(request.PunchType, "ClockOut", StringComparison.OrdinalIgnoreCase) ||
            (string.IsNullOrWhiteSpace(request.PunchType) && (latestPunch?.PunchType == PunchType.ClockOut || (latestPunch == null && todayRecord?.CheckOut != null)));

        var msg = syncResult.ProcessedCount > 0
            ? (isClockOut ? $"Successfully Punched Out: Goodbye {employee.FullName}!" : $"Successfully Punched In: Welcome {employee.FullName}!")
            : syncResult.IgnoredDuplicates > 0
                ? $"{employee.FullName} was already punched recently (duplicate cooldown)."
                : syncResult.Message;

        return new FacePunchResultDto(
            Success: syncResult.ProcessedCount > 0 || syncResult.IgnoredDuplicates > 0,
            EmployeeId: employee.Id,
            EmployeeCode: employee.EmployeeCode,
            EmployeeName: employee.FullName,
            PunchType: isClockOut ? "ClockOut" : "ClockIn",
            PunchTime: DateTime.UtcNow,
            Status: todayRecord?.Status.ToString() ?? "Present",
            Message: msg
        );
    }

    public async Task<DailyAttendanceCloseoutResult> CloseoutDailyAttendanceAsync(DateOnly? targetDate = null, CancellationToken ct = default)
    {
        var (tz, _, _) = await GetCompanyTimeZoneAsync(ct);
        var companyNow = TimeZoneInfo.ConvertTimeFromUtc(UtcNow, tz);
        var effectiveTargetDate = targetDate ?? DateOnly.FromDateTime(companyNow.AddDays(-1));

        // Single-run distributed lock: prevent multiple servers from concurrently running closeout for the same company/date
        var lockKey = $"AttendanceCloseout_{_tenantContext?.CompanyId ?? Guid.Empty}_{effectiveTargetDate:yyyyMMdd}";
        await using var lockHandle = await _uow.TryAcquireAppLockAsync(lockKey, TimeSpan.Zero, ct);
        if (lockHandle == null)
        {
            // Another server instance or thread is already running closeout for this date - skip safely
            return new DailyAttendanceCloseoutResult(effectiveTargetDate, 0, 0, 0);
        }

        // 1. Resolve / auto-close lingering open punches from before the end of effectiveTargetDate
        var targetDateEndUtc = TimeZoneInfo.ConvertTimeToUtc(
            effectiveTargetDate.AddDays(1).ToDateTime(TimeOnly.MinValue), tz);

        var staleOpenPunches = await _uow.Punches.ToListAsync(
            _uow.Punches.Query().Where(p => p.IsOpen && p.PunchTime < targetDateEndUtc),
            ct);

        var closedPunchesCount = 0;
        foreach (var punch in staleOpenPunches)
        {
            punch.IsOpen = false;
            punch.Note = string.IsNullOrWhiteSpace(punch.Note)
                ? "[Auto-closed by EOD closeout: missing checkout]"
                : $"{punch.Note} | [Auto-closed by EOD closeout]";
            _uow.Punches.Update(punch);
            closedPunchesCount++;
        }

        // 2. Fetch all active employees and hydrate their Shift
        var activeEmployeesRaw = await _uow.Employees.ToListAsync(
            _uow.Employees.Query().Where(e => e.Status == EmploymentStatus.Active || e.Status == EmploymentStatus.Offboarding),
            ct);
        var servingNotice = await EmployeeAccess.ServingNoticeIdsAsync(_uow, effectiveTargetDate, ct);

        var allShifts = await _uow.Shifts.ToListAsync(_uow.Shifts.Query(), ct);
        var shiftsById = allShifts.ToDictionary(s => s.Id);

        var activeEmployees = activeEmployeesRaw
            .Where(e => e.JoinDate <= effectiveTargetDate && (e.Status == EmploymentStatus.Active || servingNotice.Contains(e.Id)))
            .Select(e =>
            {
                if (e.Shift == null && e.ShiftId.HasValue && shiftsById.TryGetValue(e.ShiftId.Value, out var s))
                {
                    e.Shift = s;
                }
                return e;
            })
            .ToList();

        // 3. Pre-fetch approved leaves for effectiveTargetDate
        var approvedLeaves = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query().Where(l => l.Status == LeaveStatus.Approved && l.FromDate <= effectiveTargetDate && l.ToDate >= effectiveTargetDate),
            ct);
        var leavesByEmp = approvedLeaves.GroupBy(l => l.EmployeeId).ToDictionary(g => g.Key, g => g.OrderBy(l => l.IsHalfDay).First());

        // 4. Pre-fetch holidays covering effectiveTargetDate.
        var holidays = await _uow.Holidays.ToListAsync(
            _uow.Holidays.Query().Where(h => h.Date <= effectiveTargetDate && (h.EndDate ?? h.Date) >= effectiveTargetDate),
            ct);
        var isMandatoryHoliday = holidays.Count > 0;
        var holidayName = holidays.FirstOrDefault()?.Name ?? "Public Holiday";

        // 5. Pre-fetch shiftdays for template-based weekly off determination
        var targetDayOfWeek = effectiveTargetDate.DayOfWeek;
        var relevantShiftdays = await _uow.Shiftdays.ToListAsync(
            _uow.Shiftdays.Query().Where(sd => sd.DayOfWeek == targetDayOfWeek),
            ct);
        var shiftdaysByTemplate = relevantShiftdays
            .GroupBy(sd => sd.ShiftTemplateId)
            .ToDictionary(g => g.Key, g => g.First());

        // 6. Fetch all existing attendance records for effectiveTargetDate (Idempotency guarantee)
        var existingAttendance = await _uow.Attendance.ListByDateAsync(effectiveTargetDate, ct);
        var attendanceByEmp = existingAttendance.GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => g.First());

        var markedAbsentCount = 0;
        var finalizedCount = 0;

        var companySettings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        var workingDaysPerWeek = companySettings?.WorkingDaysPerWeek ?? 5.0m;

        foreach (var emp in activeEmployees)
        {
            var isWeekOff = IsEmployeeWeekOff(emp, effectiveTargetDate, workingDaysPerWeek);

            if (attendanceByEmp.TryGetValue(emp.Id, out var record))
            {
                // Employee already has a punch/attendance record:
                // Never overwrite real punch hours. If employee has punches on a leave day, keep punch data and note the leave.
                if (leavesByEmp.TryGetValue(emp.Id, out var empLeave))
                {
                    var leaveNote = empLeave.IsHalfDay ? "[Approved Half-Day Leave]" : "[Approved Leave]";
                    if (string.IsNullOrWhiteSpace(record.Notes) || !record.Notes.Contains("Approved"))
                    {
                        record.Notes = string.IsNullOrWhiteSpace(record.Notes)
                            ? leaveNote
                            : $"{record.Notes} | {leaveNote}";
                    }
                }

                if (record.CheckIn.HasValue && !record.CheckOut.HasValue)
                {
                    record.Notes = string.IsNullOrWhiteSpace(record.Notes)
                        ? "[Incomplete attendance - missing checkout]"
                        : $"{record.Notes} | [Incomplete attendance - missing checkout]";
                    if (record.WorkHours == 0)
                    {
                        record.Status = AttendanceStatus.HalfDay;
                    }
                }
                _uow.Attendance.Update(record);
                finalizedCount++;
            }
            else
            {
                // No punch/record exists for this employee on effectiveTargetDate
                if (isMandatoryHoliday)
                {
                    // Mandatory Public Holiday: Never mark absent
                    var holidayRecord = new AttendanceRecord
                    {
                        EmployeeId = emp.Id,
                        Date = effectiveTargetDate,
                        CheckIn = null,
                        CheckOut = null,
                        BreakMinutes = 0,
                        WorkHours = 0,
                        Status = AttendanceStatus.Holiday,
                        Notes = $"[Public Holiday: {holidayName}]"
                    };
                    await _uow.Attendance.AddAsync(holidayRecord, ct);
                    finalizedCount++;
                }
                else if (leavesByEmp.TryGetValue(emp.Id, out var leave))
                {
                    // Approved Leave: Use shift's DailyHours/2 instead of fixed 4.5
                    var targetDailyHours = emp.Shift?.DailyHours > 0 ? (decimal)emp.Shift.DailyHours : 8.0m;
                    var leaveRecord = new AttendanceRecord
                    {
                        EmployeeId = emp.Id,
                        Date = effectiveTargetDate,
                        CheckIn = null,
                        CheckOut = null,
                        BreakMinutes = 0,
                        WorkHours = leave.IsHalfDay ? (targetDailyHours / 2m) : 0m,
                        Status = leave.IsHalfDay ? AttendanceStatus.HalfDay : AttendanceStatus.OnLeave,
                        Notes = leave.IsHalfDay ? "[Approved Half-Day Leave]" : "[Approved Leave]"
                    };
                    await _uow.Attendance.AddAsync(leaveRecord, ct);
                    finalizedCount++;
                }
                else if (isWeekOff)
                {
                    // Weekly Off / Roster Rest Day: Never mark absent
                    var weekendRecord = new AttendanceRecord
                    {
                        EmployeeId = emp.Id,
                        Date = effectiveTargetDate,
                        CheckIn = null,
                        CheckOut = null,
                        BreakMinutes = 0,
                        WorkHours = 0,
                        Status = AttendanceStatus.Weekend,
                        Notes = "[Scheduled Rest Day / Weekend]"
                    };
                    await _uow.Attendance.AddAsync(weekendRecord, ct);
                    finalizedCount++;
                }
                else
                {
                    // Scheduled workday with no punches, no leave, no holiday: Mark Absent
                    var absentRecord = new AttendanceRecord
                    {
                        EmployeeId = emp.Id,
                        Date = effectiveTargetDate,
                        CheckIn = null,
                        CheckOut = null,
                        BreakMinutes = 0,
                        WorkHours = 0,
                        Status = AttendanceStatus.Absent,
                        Notes = "[Marked Absent by EOD Closeout]"
                    };
                    await _uow.Attendance.AddAsync(absentRecord, ct);
                    markedAbsentCount++;
                }
            }
        }

        await _uow.SaveChangesAsync(ct);

        return new DailyAttendanceCloseoutResult(
            effectiveTargetDate,
            closedPunchesCount,
            markedAbsentCount,
            finalizedCount);
    }

    public static bool IsEmployeeWeekOff(Employee? emp, DateOnly date, decimal workingDaysPerWeek = 5.0m)
    {
        // 0. Extra week-off rules of the shift (e.g. 2nd and 4th Saturday off)
        if (emp?.Shift != null && WeekOffRules.IsOff(emp.Shift, date))
        {
            return true;
        }

        // 1. Employee shift working days specification
        if (emp?.Shift != null && !string.IsNullOrWhiteSpace(emp.Shift.WorkingDays))
        {
            var wd = emp.Shift.WorkingDays.Trim().ToLowerInvariant();
            if (wd.Contains(','))
            {
                var dayToken = date.DayOfWeek.ToString()[..3].ToLowerInvariant();
                var tokens = wd.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return !tokens.Any(t => t.StartsWith(dayToken, StringComparison.OrdinalIgnoreCase));
            }
            if (wd.Contains("mon") && wd.Contains("sat"))
            {
                return date.DayOfWeek == DayOfWeek.Sunday;
            }
            if (wd.Contains("mon") && wd.Contains("fri"))
            {
                return date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            }
            if (wd.Contains("sun") && wd.Contains("thu"))
            {
                return date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday;
            }
            if (wd.Contains("7") || (wd.Contains("mon") && wd.Contains("sun")))
            {
                return false;
            }
        }

        // 2. Company working-days-per-week setting
        if (workingDaysPerWeek >= 7.0m)
        {
            return false;
        }
        if (workingDaysPerWeek >= 5.5m)
        {
            return date.DayOfWeek == DayOfWeek.Sunday;
        }

        return date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
    }

    private static RegularizationDto ToRegularizationDto(RegularizationRequest r)
    {
        var name = r.Employee is null ? "—" : $"{r.Employee.FirstName} {r.Employee.LastName}".Trim();
        var isWeekend = string.Equals(r.DayType, "Weekend", StringComparison.OrdinalIgnoreCase);
        return new RegularizationDto(
            r.Id,
            r.EmployeeId,
            name,
            r.Reason,
            r.Date,
            isWeekend ? "—" : r.InTime.ToString("HH:mm"),
            isWeekend ? "—" : r.OutTime.ToString("HH:mm"),
            r.Status.ToString(),
            Formatting.Relative(r.SubmittedAtUtc),
            r.DayType);
    }

    public async Task<CentralizedPunchResultDto> ProcessCentralizedPunchAsync(
        CentralizedPunchRequest request,
        CancellationToken ct = default)
    {
        // 1. Geofencing against the company's own office location (Settings), when one is set
        var office = await GetOfficeLocationAsync(500, ct);
        var AllowedRadiusMeters = office?.RadiusMeters ?? 0;
        var distance = office is null
            ? 0
            : CalculateHaversineDistance(request.Latitude, request.Longitude, office.Value.Latitude, office.Value.Longitude);
        if (request.Latitude != 0 && request.Longitude != 0 && distance > AllowedRadiusMeters)
        {
            throw new ValidationException(
                $"You are outside the permitted company location ({distance:F1}m away). Please move within the registered office campus (≤ {AllowedRadiusMeters}m) to mark your attendance.");
        }

        // 2. Employee Validation
        var employee = await _uow.Employees.GetWithDetailsAsync(request.EmployeeId, ct)
                       ?? await _uow.Employees.GetByIdAsync(request.EmployeeId, ct)
                       ?? throw NotFoundException.For("Employee", request.EmployeeId);

        if (employee.Status != EmploymentStatus.Active &&
            (employee.Status != EmploymentStatus.Offboarding || await EmployeeAccess.IsBlockedAsync(_uow, employee, ct)))
        {
            throw new ValidationException($"Employee {employee.FullName} is not active ({employee.Status}) and is not eligible for attendance recording.");
        }

        // 3. Face Biometric Verification
        if (string.IsNullOrWhiteSpace(employee.FaceDescriptor))
        {
            throw new ValidationException($"Employee {employee.FullName} has not registered face biometrics. Please enroll employee face first.");
        }

        if (_faceOptions.EnforceOnPunch)
        {
            EnsureFaceMatches(employee, request.FaceDescriptor);
            double? lat = request.Latitude == 0 && request.Longitude == 0 ? null : request.Latitude;
            await EnsureInsideOfficeAsync(lat, request.Longitude, 500, false, ct);
        }

        double matchScore = request.MatchScore ?? 0.0;
        bool faceVerified = false;

        if (request.FaceDescriptor != null && request.FaceDescriptor.Length > 0)
        {
            try
            {
                var storedDescriptor = ParseFaceDescriptor(employee.FaceDescriptor);
                if (storedDescriptor != null && storedDescriptor.Length == request.FaceDescriptor.Length)
                {
                    var euclideanDist = ComputeEuclideanDistance(storedDescriptor, request.FaceDescriptor);

                    if (euclideanDist <= 0.35)
                        matchScore = Math.Round(100.0 - (euclideanDist / 0.35) * 8.0);
                    else if (euclideanDist <= 0.58)
                        matchScore = Math.Round(92.0 - ((euclideanDist - 0.35) / 0.23) * 22.0);
                    else
                        matchScore = Math.Max(0.0, Math.Round(70.0 - ((euclideanDist - 0.58) / 0.22) * 50.0));

                    faceVerified = euclideanDist <= 0.58 || matchScore >= 70.0;
                }
            }
            catch
            {
                faceVerified = request.MatchScore >= 70.0;
            }
        }
        else if (request.MatchScore.HasValue)
        {
            faceVerified = request.MatchScore.Value >= 70.0;
        }

        if (!faceVerified)
        {
            throw new ValidationException("Face verification failed. The captured face does not match the registered employee.");
        }

        // 4. State Validation & Automatic Punch-In / Punch-Out Toggle
        var (tz, tzName, maxPunchDurationHours) = await GetCompanyTimeZoneAsync(ct);
        var nowUtc = UtcNow;
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
        var localToday = DateOnly.FromDateTime(localNow);

        var (maxAllowedHours, targetDailyHours, lateGraceMinutes, shiftStart, isOvernight) = GetShiftParameters(employee.Shift, maxPunchDurationHours);
        var shiftDayStartUtc = TimeZoneInfo.ConvertTimeToUtc(localToday.ToDateTime(TimeOnly.MinValue), tz);
        // The whole day, or an evening clock-out would be left out when HR adds a punch before it.
        var shiftDayEndUtc = shiftDayStartUtc.AddHours(isOvernight ? 36 : 24);

        var todayPunches = await _uow.Punches.ToListAsync(
            _uow.Punches.Query()
                .Where(p => p.EmployeeId == employee.Id && p.PunchTime >= shiftDayStartUtc && p.PunchTime <= shiftDayEndUtc)
                .OrderBy(p => p.PunchTime),
            ct);

        var openPunches = await _uow.Punches.ToListAsync(
            _uow.Punches.Query().Where(p => p.EmployeeId == employee.Id && p.IsOpen),
            ct);

        // Auto-close any lingering open punches from prior days
        var stalePriorPunches = openPunches.Where(p => p.PunchTime < shiftDayStartUtc).ToList();
        foreach (var stale in stalePriorPunches)
        {
            stale.IsOpen = false;
            stale.Note = string.IsNullOrWhiteSpace(stale.Note)
                ? "[Auto-closed prior shift: missing checkout]"
                : $"{stale.Note} | [Auto-closed prior shift]";
            _uow.Punches.Update(stale);
        }

        var activeTodayOpenPunches = openPunches.Where(p => p.PunchTime >= shiftDayStartUtc && p.PunchTime <= shiftDayEndUtc).ToList();
        var lastPunch = todayPunches.LastOrDefault();
        var isCurrentlyClockedIn = activeTodayOpenPunches.Any() || (lastPunch != null && (lastPunch.PunchType == PunchType.ClockIn || lastPunch.PunchType == PunchType.BreakOut));

        PunchType punchType;
        if (string.Equals(request.PunchType, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            punchType = isCurrentlyClockedIn ? PunchType.ClockOut : PunchType.ClockIn;
        }
        else if (Enum.TryParse<PunchType>(request.PunchType, true, out var parsedType))
        {
            // 2nd scan automatic toggle: if employee is already clocked in today, switch to ClockOut!
            if (parsedType == PunchType.ClockIn && isCurrentlyClockedIn)
            {
                punchType = PunchType.ClockOut;
            }
            // 1st scan automatic toggle: if employee is not clocked in today, switch to ClockIn!
            else if (parsedType == PunchType.ClockOut && !isCurrentlyClockedIn)
            {
                punchType = PunchType.ClockIn;
            }
            else
            {
                punchType = parsedType;
            }
        }
        else
        {
            punchType = isCurrentlyClockedIn ? PunchType.ClockOut : PunchType.ClockIn;
        }

        // 5. Close previous active open punches for today and create new punch
        foreach (var open in activeTodayOpenPunches)
        {
            open.IsOpen = false;
            _uow.Punches.Update(open);
        }

        var note = $"Centralized HR Punch (Face Verified: {matchScore}% | GPS: {request.Latitude:F6}, {request.Longitude:F6} Dist: {distance:F1}m)";
        var punch = new EmployeePunch
        {
            EmployeeId = employee.Id,
            PunchTime = nowUtc,
            PunchType = punchType,
            Device = "HR Centralized Terminal",
            Note = note,
            IsOpen = (punchType == PunchType.ClockIn),
            Latitude = request.Latitude,
            Longitude = request.Longitude,
            DistanceMeters = Math.Round(distance, 1),
            VerificationStatus = office is null ? "Face Verified (office location not set)" : "Face & Geofence Verified"
        };
        await _uow.Punches.AddAsync(punch, ct);

        // 6. Integrate with Daily Attendance Record
        var allPunches = todayPunches.Concat(new[] { punch }).OrderBy(p => p.PunchTime).ToList();
        TimeOnly? firstCheckIn = null;
        TimeOnly? lastCheckOut = null;
        long totalClosedSeconds = 0;
        long totalBreakSeconds = 0;
        DateTime? workIntervalOpen = null;
        DateTime? breakIntervalOpen = null;
        DateTime? lastClockOutUtc = null;

        foreach (var p in allPunches)
        {
            var pLocal = TimeZoneInfo.ConvertTimeFromUtc(p.PunchTime, tz);
            var pTimeOnly = TimeOnly.FromDateTime(pLocal);

            if (p.PunchType == PunchType.ClockIn)
            {
                firstCheckIn ??= pTimeOnly;
                if (breakIntervalOpen.HasValue)
                {
                    var diff = p.PunchTime - breakIntervalOpen.Value;
                    if (diff.TotalSeconds > 0) totalBreakSeconds += (long)diff.TotalSeconds;
                    breakIntervalOpen = null;
                }
                else if (lastClockOutUtc.HasValue)
                {
                    var diff = p.PunchTime - lastClockOutUtc.Value;
                    if (diff.TotalSeconds > 0) totalBreakSeconds += (long)diff.TotalSeconds;
                    lastClockOutUtc = null;
                }
                workIntervalOpen = p.PunchTime;
            }
            else if (p.PunchType == PunchType.BreakIn)
            {
                if (workIntervalOpen.HasValue)
                {
                    var diff = p.PunchTime - workIntervalOpen.Value;
                    if (diff.TotalSeconds > 0) totalClosedSeconds += (long)diff.TotalSeconds;
                    workIntervalOpen = null;
                }
                breakIntervalOpen = p.PunchTime;
            }
            else if (p.PunchType == PunchType.BreakOut)
            {
                if (breakIntervalOpen.HasValue)
                {
                    var diff = p.PunchTime - breakIntervalOpen.Value;
                    if (diff.TotalSeconds > 0) totalBreakSeconds += (long)diff.TotalSeconds;
                    breakIntervalOpen = null;
                }
                workIntervalOpen = p.PunchTime;
            }
            else if (p.PunchType == PunchType.ClockOut)
            {
                lastCheckOut = pTimeOnly;
                if (workIntervalOpen.HasValue)
                {
                    var diff = p.PunchTime - workIntervalOpen.Value;
                    if (diff.TotalSeconds > 0) totalClosedSeconds += (long)diff.TotalSeconds;
                    workIntervalOpen = null;
                }
                if (breakIntervalOpen.HasValue)
                {
                    var diff = p.PunchTime - breakIntervalOpen.Value;
                    if (diff.TotalSeconds > 0) totalBreakSeconds += (long)diff.TotalSeconds;
                    breakIntervalOpen = null;
                }
                lastClockOutUtc = p.PunchTime;
            }
        }

        if (punchType != PunchType.ClockOut && workIntervalOpen.HasValue)
        {
            var diff = nowUtc - workIntervalOpen.Value;
            if (diff.TotalSeconds > 0) totalClosedSeconds += (long)diff.TotalSeconds;
        }

        var workedHours = Math.Round((decimal)totalClosedSeconds / 3600m, 2);
        var breakMinutes = (int)Math.Round((double)totalBreakSeconds / 60.0);

        string? lateEarlyNote = null;
        if (firstCheckIn.HasValue && firstCheckIn.Value > shiftStart.AddMinutes(lateGraceMinutes))
        {
            var lateMins = (int)(firstCheckIn.Value.ToTimeSpan() - shiftStart.ToTimeSpan()).TotalMinutes;
            lateEarlyNote = $"[Late: {lateMins}m]";
        }
        if (punchType == PunchType.ClockOut && lastCheckOut.HasValue && employee.Shift != null && !isOvernight)
        {
            if (lastCheckOut.Value < employee.Shift.EndTime)
            {
                var earlyMins = (int)(employee.Shift.EndTime.ToTimeSpan() - lastCheckOut.Value.ToTimeSpan()).TotalMinutes;
                if (earlyMins >= 5)
                    lateEarlyNote = string.IsNullOrEmpty(lateEarlyNote) ? $"[Early Departure: {earlyMins}m]" : $"{lateEarlyNote} [Early Departure: {earlyMins}m]";
            }
        }

        var pLocalNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
        var pTimeNowOnly = TimeOnly.FromDateTime(pLocalNow);

        var attendanceRecord = await _uow.Attendance.GetForEmployeeDateAsync(employee.Id, localToday, ct);
        if (attendanceRecord is null)
        {
            attendanceRecord = new AttendanceRecord
            {
                EmployeeId = employee.Id,
                Date = localToday,
                CheckIn = (punchType == PunchType.ClockIn) ? (firstCheckIn ?? pTimeNowOnly) : null,
                CheckOut = (punchType == PunchType.ClockOut) ? (lastCheckOut ?? pTimeNowOnly) : null,
                BreakMinutes = breakMinutes,
                WorkHours = workedHours,
                Status = (firstCheckIn.HasValue && firstCheckIn.Value > shiftStart.AddMinutes(lateGraceMinutes)) ? AttendanceStatus.Late : AttendanceStatus.Present,
                Notes = lateEarlyNote
            };
            await _uow.Attendance.AddAsync(attendanceRecord, ct);
        }
        else
        {
            if (punchType == PunchType.ClockIn)
            {
                attendanceRecord.CheckIn = firstCheckIn ?? attendanceRecord.CheckIn ?? pTimeNowOnly;
                attendanceRecord.CheckOut = null; // Clear check-out on new clock-in
            }
            else if (punchType == PunchType.ClockOut)
            {
                attendanceRecord.CheckOut = lastCheckOut ?? pTimeNowOnly;
            }
            attendanceRecord.WorkHours = workedHours;
            attendanceRecord.BreakMinutes = breakMinutes;
            if (!string.IsNullOrWhiteSpace(lateEarlyNote))
            {
                attendanceRecord.Notes = string.IsNullOrWhiteSpace(attendanceRecord.Notes) ? lateEarlyNote : $"{attendanceRecord.Notes} | {lateEarlyNote}";
            }
            if (punchType == PunchType.ClockIn)
            {
                attendanceRecord.Status = (attendanceRecord.CheckIn.HasValue && attendanceRecord.CheckIn.Value > shiftStart.AddMinutes(lateGraceMinutes)) ? AttendanceStatus.Late : AttendanceStatus.Present;
            }
            else if (punchType == PunchType.ClockOut)
            {
                if (attendanceRecord.WorkHours >= targetDailyHours * 0.9m || attendanceRecord.WorkHours >= 7.5m)
                {
                    attendanceRecord.Status = (attendanceRecord.CheckIn.HasValue && attendanceRecord.CheckIn.Value > shiftStart.AddMinutes(lateGraceMinutes))
                        ? AttendanceStatus.Late
                        : AttendanceStatus.Present;
                }
                else if (attendanceRecord.WorkHours >= targetDailyHours * 0.5m || attendanceRecord.WorkHours >= 4.0m)
                {
                    attendanceRecord.Status = AttendanceStatus.HalfDay;
                }
                else if (attendanceRecord.WorkHours > 0)
                {
                    attendanceRecord.Status = AttendanceStatus.HalfDay;
                }
            }
            _uow.Attendance.Update(attendanceRecord);
        }

        var targetUser = await _uow.Users.FirstOrDefaultAsync(
            _uow.Users.Query().Where(u => u.EmployeeId == employee.Id || (employee.Email != null && u.Email == employee.Email)), ct);
        if (targetUser != null)
        {
            await _uow.Notifications.AddAsync(new Notification
            {
                UserId = targetUser.Id,
                IconKey = "clock",
                Title = punchType == PunchType.ClockIn ? "Clock In Activity" : "Clock Out Activity",
                Message = punchType == PunchType.ClockIn ? $"Successfully punched in at {localNow:hh:mm tt} via Centralized Face Kiosk." : $"Successfully punched out at {localNow:hh:mm tt} via Centralized Face Kiosk.",
                TimeLabel = "Just now",
                IsRead = false,
                CreatedAtUtc = DateTime.UtcNow,
            }, ct);
        }

        await _uow.SaveChangesAsync(ct);

        return new CentralizedPunchResultDto(
            Success: true,
            Message: punchType == PunchType.ClockIn ? $"Successfully Punched In: {employee.FullName}" : $"Successfully Punched Out: {employee.FullName}",
            EmployeeId: employee.Id,
            EmployeeName: employee.FullName,
            EmployeeCode: employee.EmployeeCode,
            PunchType: punchType.ToString(),
            PunchTime: nowUtc,
            Latitude: request.Latitude,
            Longitude: request.Longitude,
            DistanceMeters: Math.Round(distance, 1),
            WithinGeofence: true,
            MatchScore: matchScore,
            FaceVerified: true,
            Status: punchType == PunchType.ClockIn ? "ClockedIn" : "ClockedOut"
        );
    }

    /// <summary>The server's own comparison; whatever score the browser claims is ignored.</summary>
    private void EnsureFaceMatches(Employee employee, float[]? liveDescriptor)
    {
        var stored = FaceBiometricMatcher.TryParseDescriptor(employee.FaceDescriptor);
        if (stored is null || FaceBiometricMatcher.IsPlaceholderDescriptor(stored, employee.FacePhotoUrl, _faceOptions.ExpectedDescriptorLength))
        {
            throw new ValidationException($"No Face ID is registered for {employee.FullName}. Please register it first.");
        }

        if (liveDescriptor is null || liveDescriptor.Length == 0)
        {
            throw new ValidationException("A face scan is required to record attendance.");
        }

        var live = FaceBiometricMatcher.ResolveAndValidateDescriptor(liveDescriptor, null, _faceOptions.ExpectedDescriptorLength);
        if (FaceBiometricMatcher.CompareUnitDescriptors(stored, live).UnitDistance > _faceOptions.PunchMaxUnitDistance)
        {
            throw new ValidationException($"Face did not match {employee.FullName}. Look straight at the camera in good light and try again.");
        }
    }

    /// <summary>Returns the distance from the office, or null when no office location is set.</summary>
    private async Task<double?> EnsureInsideOfficeAsync(
        double? latitude, double? longitude, int defaultRadiusMeters, bool allowAnywhere, CancellationToken ct)
    {
        var office = await GetOfficeLocationAsync(defaultRadiusMeters, ct);
        if (office is null) return null;

        if (latitude is null || longitude is null)
        {
            if (allowAnywhere) return null;
            throw new ValidationException("Location access is required to punch. Please allow location in your browser and try again.");
        }

        var distance = CalculateHaversineDistance(latitude.Value, longitude.Value, office.Value.Latitude, office.Value.Longitude);
        if (!allowAnywhere && distance > office.Value.RadiusMeters)
        {
            throw new ValidationException($"You are {distance:F0}m from the office. Please move within {office.Value.RadiusMeters:F0}m to punch.");
        }

        return Math.Round(distance, 1);
    }

    /// <summary>People register their own face once; replacing it needs HR, or a colleague's face could be swapped in.</summary>
    private void EnsureCanReplaceFace(Employee employee)
    {
        if (!_faceOptions.EnforceOnPunch || IsHrOrAdminCaller()) return;
        var stored = FaceBiometricMatcher.TryParseDescriptor(employee.FaceDescriptor);
        if (!FaceBiometricMatcher.IsPlaceholderDescriptor(stored, employee.FacePhotoUrl, _faceOptions.ExpectedDescriptorLength))
        {
            throw new ForbiddenException("Your Face ID is already registered. Please ask HR to change it.");
        }
    }

    private async Task<(double Latitude, double Longitude, double RadiusMeters)?> GetOfficeLocationAsync(
        int defaultRadiusMeters, CancellationToken ct)
    {
        var settings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        return settings is { OfficeLatitude: { } latitude, OfficeLongitude: { } longitude }
            ? (latitude, longitude, settings.OfficeRadiusMeters ?? defaultRadiusMeters)
            : null;
    }

    private static double CalculateHaversineDistance(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371000.0; // Earth radius in meters
        var dLat = (lat2 - lat1) * Math.PI / 180.0;
        var dLon = (lon2 - lon1) * Math.PI / 180.0;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        var c = 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1.0 - a));
        return R * c;
    }
}
