using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;

namespace Hrms.Application.Services;

public sealed class ErpService : IErpService
{
    private readonly IUnitOfWork _uow;

    public ErpService(IUnitOfWork uow)
    {
        _uow = uow;
    }

    public async Task<ErpOverviewDto> GetOverviewAsync(CancellationToken ct = default)
    {
        var integrations = await _uow.ErpIntegrations.ToListAsync(
            _uow.ErpIntegrations.Query().OrderBy(i => i.Name), ct);

        var logs = await _uow.ErpSyncLogs.ToListAsync(
            _uow.ErpSyncLogs.Query().OrderByDescending(l => l.SyncedAtUtc).Take(10), ct);

        return Build(integrations, logs);
    }

    public async Task<ErpOverviewDto> SyncAsync(CancellationToken ct = default)
    {
        var integrations = await _uow.ErpIntegrations.ToListAsync(
            _uow.ErpIntegrations.Query().OrderBy(i => i.Name), ct);

        // No ERP connector exists yet, so nothing is sent anywhere. Say so instead of logging a success.
        await _uow.ErpSyncLogs.AddAsync(new ErpSyncLog
        {
            Message = "Sync not run: no ERP system is connected to this HRMS yet.",
            SyncedAtUtc = DateTime.UtcNow,
            Success = false,
            RecordsSynced = 0,
        }, ct);

        await _uow.SaveChangesAsync(ct);

        var logs = await _uow.ErpSyncLogs.ToListAsync(
            _uow.ErpSyncLogs.Query().OrderByDescending(l => l.SyncedAtUtc).Take(10), ct);

        return Build(integrations, logs);
    }

    private static ErpOverviewDto Build(
        IReadOnlyList<ErpIntegration> integrations,
        IReadOnlyList<ErpSyncLog> logs) =>
        new(
            integrations.Count(i => i.Status == ErpStatus.Connected),
            logs.Count == 0 ? "never" : Formatting.Relative(logs[0].SyncedAtUtc),
            logs.Count(l => !l.Success),
            logs.Sum(l => l.RecordsSynced),
            integrations.Select(i => new ErpIntegrationDto(
                i.Id, i.Name, i.Description, i.Status.ToString(), i.LastSyncLabel, i.IconKey)).ToList(),
            logs.Select(l => new ErpSyncLogDto(l.Id, l.Message, Formatting.Relative(l.SyncedAtUtc), l.Success)).ToList());
}

public sealed class ReportService : IReportService
{
    private readonly IUnitOfWork _uow;

    public ReportService(IUnitOfWork uow)
    {
        _uow = uow;
    }

    public async Task<IReadOnlyList<PayrollReportRowDto>> PayrollAsync(CancellationToken ct = default)
    {
        // Project the payslip count as a correlated subquery instead of eager-loading
        // every payslip for every run.
        var rows = await _uow.PayrollRuns.ToListAsync(
            _uow.PayrollRuns.Query()
                .OrderByDescending(r => r.Year)
                .ThenByDescending(r => r.Month)
                .Select(r => new
                {
                    r.Month,
                    r.Year,
                    PayslipCount = r.Payslips.Count,
                    r.TotalGross,
                    r.TotalAllowances,
                    r.TotalDeductions,
                    r.TotalNet,
                    r.Status,
                }),
            ct);

        return rows.Select(r => new PayrollReportRowDto(
            $"{Formatting.MonthName(r.Month)} {r.Year}",
            r.PayslipCount,
            r.TotalGross,
            r.TotalAllowances,
            r.TotalDeductions,
            r.TotalNet,
            r.Status.ToString())).ToList();
    }

    public async Task<IReadOnlyList<PayrollDetailReportRowDto>> PayrollDetailAsync(
        int? month = null,
        int? year = null,
        Guid? departmentId = null,
        Guid? employeeId = null,
        CancellationToken ct = default)
    {
        var employees = (await _uow.Employees.ListWithDepartmentAsync(ct))
            .Where(e => !departmentId.HasValue || e.DepartmentId == departmentId.Value)
            .Where(e => !employeeId.HasValue || e.Id == employeeId.Value)
            .ToDictionary(e => e.Id);

        var query = _uow.Payslips.Query();
        if (month.HasValue) query = query.Where(p => p.Month == month.Value);
        if (year.HasValue) query = query.Where(p => p.Year == year.Value);
        if (employeeId.HasValue) query = query.Where(p => p.EmployeeId == employeeId.Value);

        var payslips = await _uow.Payslips.ToListAsync(
            query.OrderByDescending(p => p.Year).ThenByDescending(p => p.Month),
            ct);

        var results = new List<PayrollDetailReportRowDto>();
        foreach (var p in payslips)
        {
            if (!employees.TryGetValue(p.EmployeeId, out var emp)) continue;
            var gross = p.BasicSalary + p.Allowances;
            results.Add(new PayrollDetailReportRowDto(
                emp.Id,
                emp.EmployeeCode,
                $"{emp.FirstName} {emp.LastName}".Trim(),
                emp.Department?.Name ?? "—",
                p.Month,
                p.Year,
                p.BasicSalary,
                p.Allowances,
                gross,
                p.Deductions,
                p.NetPay,
                p.Status.ToString()));
        }
        return results;
    }

    public async Task<IReadOnlyList<AttendanceReportRowDto>> AttendanceAsync(
        int? year,
        int? month,
        CancellationToken ct = default,
        Guid? employeeId = null)
    {
        var now = DateTime.UtcNow;
        var targetYear = year ?? now.Year;
        var targetMonth = month ?? now.Month;
        var from = new DateOnly(targetYear, targetMonth, 1);
        var to = from.AddMonths(1);

        var employees = (await _uow.Employees.ListWithDepartmentAsync(ct))
            .Where(e => e.Status != EmploymentStatus.Terminated && e.Status != EmploymentStatus.Resigned)
            .Where(e => !employeeId.HasValue || e.Id == employeeId.Value)
            .OrderBy(e => e.EmployeeCode)
            .ToList();

        var stats = await _uow.Attendance.ToListAsync(
            _uow.Attendance.Query()
                .Where(a => a.Date >= from && a.Date < to && (!employeeId.HasValue || a.EmployeeId == employeeId.Value))
                .GroupBy(a => a.EmployeeId)
                .Select(g => new
                {
                    EmployeeId = g.Key,
                    Present = g.Sum(r => r.Status == AttendanceStatus.Present || r.Status == AttendanceStatus.Late
                        || r.Status == AttendanceStatus.Remote || r.Status == AttendanceStatus.LeftEarly ? 1 : 0),
                    Absent = g.Sum(r => r.Status == AttendanceStatus.Absent ? 1 : 0),
                    Late = g.Sum(r => r.Status == AttendanceStatus.Late ? 1 : 0),
                    TotalHours = g.Sum(r => r.WorkHours),
                    RecordCount = g.Count(r => r.WorkHours > 0 || r.CheckIn != null),
                }),
            ct);

        var byEmployee = stats.ToDictionary(s => s.EmployeeId);

        return employees.Select(employee =>
        {
            byEmployee.TryGetValue(employee.Id, out var s);
            var present = s?.Present ?? 0;
            var absent = s?.Absent ?? 0;
            var late = s?.Late ?? 0;
            var totalHours = Math.Round(s?.TotalHours ?? 0m, 2);
            var averageHours = s is null || s.RecordCount == 0 ? 0m : Math.Round(s.TotalHours / s.RecordCount, 1);

            var counted = present + absent;
            var percentage = counted == 0 ? 0m : (decimal)present / counted * 100;
            var rating = counted == 0 ? "—"
                : percentage >= 95 ? "Excellent"
                : percentage >= 85 ? "Good"
                : percentage >= 75 ? "Average"
                : "Poor";

            return new AttendanceReportRowDto(
                $"{employee.FirstName} {employee.LastName}".Trim(),
                employee.Department?.Name ?? "—",
                present,
                absent,
                late,
                averageHours,
                rating,
                totalHours,
                employee.EmployeeCode);
        }).ToList();
    }

    public async Task<IReadOnlyList<LeaveReportRowDto>> LeaveAsync(
        CancellationToken ct = default,
        int? year = null,
        Guid? employeeId = null)
    {
        var targetYear = year ?? DateTime.UtcNow.Year;
        var jan1 = new DateOnly(targetYear, 1, 1);
        var dec31 = new DateOnly(targetYear, 12, 31);

        var employees = (await _uow.Employees.ListWithDepartmentAsync(ct))
            .Where(e => e.Status != EmploymentStatus.Terminated && e.Status != EmploymentStatus.Resigned)
            .Where(e => !employeeId.HasValue || e.Id == employeeId.Value)
            .OrderBy(e => e.EmployeeCode)
            .ToList();
        var types = await _uow.LeaveTypes.ToListAsync(_uow.LeaveTypes.Query().Where(t => t.IsActive), ct);

        var requests = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query()
                .Where(l => l.Status == LeaveStatus.Approved && l.FromDate <= dec31 && l.ToDate >= jan1 && (!employeeId.HasValue || l.EmployeeId == employeeId.Value)),
            ct);

        var adjustments = await _uow.LeaveBalanceAdjustments.ToListAsync(
            _uow.LeaveBalanceAdjustments.Query().Where(a => a.Year == targetYear && (!employeeId.HasValue || a.EmployeeId == employeeId.Value)),
            ct);

        var used = requests
            .GroupBy(l => (l.EmployeeId, l.LeaveTypeId))
            .ToDictionary(g => g.Key, g => g.Sum(r =>
            {
                var f = r.FromDate > jan1 ? r.FromDate : jan1;
                var t = r.ToDate < dec31 ? r.ToDate : dec31;
                var overlap = (t.DayNumber - f.DayNumber) + 1;
                return Math.Min(r.Days, Math.Max(0, overlap));
            }));

        decimal Used(Guid empId, Guid typeId) => used.GetValueOrDefault((empId, typeId));

        decimal UsedByName(Guid empId, string typeName)
        {
            var type = types.FirstOrDefault(t => t.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase));
            return type is null ? 0 : Used(empId, type.Id);
        }

        var annual = types.FirstOrDefault(t => t.Name.Contains("Annual", StringComparison.OrdinalIgnoreCase));
        var standardNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Annual Leave", "Sick Leave", "Emergency Leave", "Unpaid Leave" };
        var otherTypes = types.Where(t => !standardNames.Contains(t.Name) && (annual == null || t.Id != annual.Id)).ToList();

        // Without an "Annual" type, the balance covers every paid type the company has.
        var balanceTypes = annual is null ? types.Where(t => t.IsPaid).ToList() : [annual];
        var historyFrom = new DateOnly(Math.Min(targetYear, balanceTypes.Min(t => t.CarryForwardFromYear) ?? targetYear), 1, 1);
        var history = (await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query().Where(l => l.Status == LeaveStatus.Approved && l.FromDate <= dec31 && l.ToDate >= historyFrom), ct))
            .ToLookup(l => l.EmployeeId);
        var allAdjustments = (await _uow.LeaveBalanceAdjustments.ToListAsync(
            _uow.LeaveBalanceAdjustments.Query().Where(a => a.Year <= targetYear), ct)).ToLookup(a => a.EmployeeId);

        return employees.Select(employee =>
        {
            var annualUsed = annual is null ? UsedByName(employee.Id, "Annual Leave") : Used(employee.Id, annual.Id);
            // The same credit rules as the leave screens, so the two never disagree.
            var balances = LeaveService.BuildBalancesForEmployee(
                targetYear, balanceTypes, history[employee.Id].ToList(), allAdjustments[employee.Id].ToList(), employee.JoinDate)
                .Where(b => !b.IsUnlimited).ToList();
            var totalAllocated = balances.Sum(b => b.Total);
            var balance = balances.Sum(b => b.Balance);
            var otherUsed = otherTypes.Sum(t => Used(employee.Id, t.Id));
            var totalAdj = adjustments.Where(a => a.EmployeeId == employee.Id).Sum(a => a.Days);

            return new LeaveReportRowDto(
                $"{employee.FirstName} {employee.LastName}".Trim(),
                annualUsed,
                UsedByName(employee.Id, "Sick Leave"),
                UsedByName(employee.Id, "Emergency Leave"),
                UsedByName(employee.Id, "Unpaid Leave"),
                balance,
                otherUsed,
                totalAllocated,
                totalAdj,
                employee.Department?.Name ?? "—");
        }).ToList();
    }

    public async Task<IReadOnlyList<OvertimeReportRowDto>> OvertimeAsync(CancellationToken ct = default)
    {
        var approvals = await _uow.Approvals.ListWithEmployeeAsync(null, ApprovalType.Overtime, ct);

        return approvals
            .Where(a => a.OvertimeHours is > 0)
            .Select(a =>
            {
                var hours = a.OvertimeHours ?? 0;
                return new OvertimeReportRowDto(
                    a.Employee is null ? "—" : $"{a.Employee.FirstName} {a.Employee.LastName}".Trim(),
                    hours,
                    "1.5x",
                    Math.Round(hours * 15m, 2),
                    a.Status.ToString());
            })
            .ToList();
    }

    public async Task<IReadOnlyList<DailyPunchReportRowDto>> DailyPunchesAsync(
        DateOnly? date,
        Guid? employeeId = null,
        CancellationToken ct = default)
    {
        var settings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        var tz = AttendanceService.ResolveTimeZone(!string.IsNullOrWhiteSpace(settings?.TimeZone) ? settings.TimeZone : "UTC");
        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz));
        var targetDate = date ?? localToday;

        var dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(targetDate.ToDateTime(TimeOnly.MinValue), tz);
        var dayEndUtc = TimeZoneInfo.ConvertTimeToUtc(targetDate.AddDays(1).ToDateTime(TimeOnly.MinValue), tz);

        var employees = (await _uow.Employees.ListWithDepartmentAsync(ct))
            .Where(e => e.Status != EmploymentStatus.Terminated && e.Status != EmploymentStatus.Resigned)
            .Where(e => !employeeId.HasValue || e.Id == employeeId.Value)
            .OrderBy(e => e.EmployeeCode)
            .ToList();

        var records = (await _uow.Attendance.ListByDateAsync(targetDate, ct)).GroupBy(r => r.EmployeeId).ToDictionary(g => g.Key, g => g.First());
        var punches = (await _uow.Punches.ToListAsync(
                _uow.Punches.Query().Where(p => p.PunchTime >= dayStartUtc && p.PunchTime < dayEndUtc),
                ct))
            .GroupBy(p => p.EmployeeId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.PunchTime).ToList());

        return employees.Select(emp =>
        {
            records.TryGetValue(emp.Id, out var rec);
            punches.TryGetValue(emp.Id, out var empPunches);

            var checkIn = rec?.CheckIn?.ToString("hh:mm tt");
            var checkOut = rec?.CheckOut?.ToString("hh:mm tt");
            if (empPunches != null && empPunches.Count > 0)
            {
                if (checkIn == null)
                {
                    var firstIn = empPunches.FirstOrDefault(p => p.PunchType == PunchType.ClockIn);
                    if (firstIn != null) checkIn = TimeZoneInfo.ConvertTimeFromUtc(firstIn.PunchTime, tz).ToString("hh:mm tt");
                }
                if (checkOut == null)
                {
                    var lastOut = empPunches.LastOrDefault(p => p.PunchType == PunchType.ClockOut);
                    if (lastOut != null) checkOut = TimeZoneInfo.ConvertTimeFromUtc(lastOut.PunchTime, tz).ToString("hh:mm tt");
                }
            }

            var devices = empPunches == null || empPunches.Count == 0
                ? "—"
                : string.Join(", ", empPunches.Select(p => p.Device ?? "Web").Distinct());

            var status = rec?.Status.ToString() ?? (empPunches?.Count > 0 ? "Present" : "No Punch");
            return new DailyPunchReportRowDto(
                targetDate,
                $"{emp.FirstName} {emp.LastName}".Trim(),
                emp.EmployeeCode,
                emp.Department?.Name ?? "—",
                checkIn,
                checkOut,
                rec?.BreakMinutes ?? 0,
                rec?.WorkHours ?? 0m,
                status,
                empPunches?.Count ?? 0,
                devices);
        }).ToList();
    }

    public async Task<IReadOnlyList<MusterReportRowDto>> MusterSummaryAsync(
        int? year,
        int? month,
        Guid? employeeId = null,
        Guid? departmentId = null,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var targetYear = year ?? now.Year;
        var targetMonth = month ?? now.Month;
        var first = new DateOnly(targetYear, targetMonth, 1);
        var daysInMonth = DateTime.DaysInMonth(targetYear, targetMonth);
        var last = new DateOnly(targetYear, targetMonth, daysInMonth);

        var settings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        var workingDaysPerWeek = settings?.WorkingDaysPerWeek ?? 5.0m;
        var tz = AttendanceService.ResolveTimeZone(!string.IsNullOrWhiteSpace(settings?.TimeZone) ? settings.TimeZone : "Asia/Kolkata");
        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz));

        var employees = (await _uow.Employees.ListWithDepartmentAsync(ct))
            .Where(e => e.Status != EmploymentStatus.Terminated && e.Status != EmploymentStatus.Resigned && e.Status != EmploymentStatus.Left)
            .Where(e => !employeeId.HasValue || e.Id == employeeId.Value)
            .Where(e => !departmentId.HasValue || e.DepartmentId == departmentId.Value)
            .OrderBy(e => e.EmployeeCode)
            .ToList();

        var records = (await _uow.Attendance.ToListAsync(
                _uow.Attendance.Query().Where(a => a.Date >= first && a.Date <= last),
                ct))
            .GroupBy(a => a.EmployeeId)
            .ToDictionary(g => g.Key, g => g.GroupBy(x => x.Date).ToDictionary(d => d.Key, d => d.First()));

        var leaveTypes = await _uow.LeaveTypes.ListAsync(ct);
        var leaveTypeMap = leaveTypes.ToDictionary(lt => lt.Id, lt => lt.IsPaid);

        var leaves = (await _uow.LeaveRequests.ToListAsync(
                _uow.LeaveRequests.Query().Where(l => l.Status == LeaveStatus.Approved && l.FromDate <= last && l.ToDate >= first),
                ct))
            .GroupBy(l => l.EmployeeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var holidayList = await _uow.Holidays.ToListAsync(
                _uow.Holidays.Query().Where(h => h.Date <= last && (h.EndDate ?? h.Date) >= first),
                ct);

        return employees.Select(emp =>
        {
            records.TryGetValue(emp.Id, out var empRecs);
            leaves.TryGetValue(emp.Id, out var empLeaves);
            var empHolidayDates = OrganizationService.ExpandHolidayDates(
                holidayList.Where(h => OrganizationService.HolidayAppliesToEmployee(h, emp)),
                first,
                last);

            int present = 0, late = 0, halfDay = 0, absent = 0, leave = 0, paidLeave = 0, weekend = 0, holiday = 0;
            decimal totalHours = 0m;
            var dailyStatuses = new List<string>(daysInMonth);

            bool IsDateUnpaidLeave(LeaveRequest l) =>
                leaveTypeMap.TryGetValue(l.LeaveTypeId, out var isPaid) && !isPaid;

            for (var d = 1; d <= daysInMonth; d++)
            {
                var date = first.AddDays(d - 1);
                string code = "-";
                if (empRecs != null && empRecs.TryGetValue(date, out var rec))
                {
                    totalHours += rec.WorkHours;
                    switch (rec.Status)
                    {
                        case AttendanceStatus.Present:
                        case AttendanceStatus.Remote:
                        case AttendanceStatus.LeftEarly:
                            present++;
                            code = "P";
                            break;
                        case AttendanceStatus.Late:
                            late++;
                            code = "L";
                            break;
                        case AttendanceStatus.HalfDay:
                            halfDay++;
                            code = "HD";
                            break;
                        case AttendanceStatus.OnLeave:
                            leave++;
                            var recLeave = empLeaves?.FirstOrDefault(l => l.FromDate <= date && l.ToDate >= date);
                            if (recLeave == null || !IsDateUnpaidLeave(recLeave))
                            {
                                paidLeave++;
                            }
                            code = "LV";
                            break;
                        case AttendanceStatus.Holiday:
                            holiday++;
                            code = "H";
                            break;
                        case AttendanceStatus.Weekend:
                            weekend++;
                            code = "WO";
                            break;
                        default:
                            absent++;
                            code = "A";
                            break;
                    }
                }
                else if (empLeaves != null && empLeaves.FirstOrDefault(l => l.FromDate <= date && l.ToDate >= date) is { } matchingLeave)
                {
                    if (matchingLeave.IsHalfDay && IsDateUnpaidLeave(matchingLeave))
                    {
                        halfDay++;
                        dailyStatuses.Add("HD");
                        continue;
                    }
                    leave++;
                    if (!IsDateUnpaidLeave(matchingLeave))
                    {
                        paidLeave++;
                    }
                    code = "LV";
                }
                else if (empHolidayDates.Contains(date))
                {
                    holiday++;
                    code = "H";
                }
                else if (AttendanceService.IsEmployeeWeekOff(emp, date, workingDaysPerWeek))
                {
                    weekend++;
                    code = "WO";
                }
                else if (date < localToday && date >= emp.JoinDate)
                {
                    absent++;
                    code = "A";
                }
                dailyStatuses.Add(code);
            }

            var payableDays = present + late + (halfDay * 0.5m) + paidLeave + holiday + weekend;

            return new MusterReportRowDto(
                $"{emp.FirstName} {emp.LastName}".Trim(),
                emp.EmployeeCode,
                emp.Department?.Name ?? "—",
                present,
                late,
                halfDay,
                absent,
                leave,
                weekend,
                holiday,
                Math.Round(totalHours, 2),
                payableDays,
                dailyStatuses);
        }).ToList();
    }
}
