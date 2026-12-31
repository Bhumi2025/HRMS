using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;

namespace Hrms.Application.Services;

public sealed class LeaveService : ILeaveService
{
    public const string FirstHalf = "FirstHalf";
    public const string SecondHalf = "SecondHalf";

    private readonly IUnitOfWork _uow;
    private readonly ICurrentUser _currentUser;

    public LeaveService(IUnitOfWork uow, ICurrentUser currentUser)
    {
        _uow = uow;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<LeaveTypeDto>> GetLeaveTypesAsync(CancellationToken ct = default)
    {
        var types = await _uow.LeaveTypes.ToListAsync(
            _uow.LeaveTypes.Query().Where(t => t.IsActive).OrderBy(t => t.Name),
            ct);

        return types.Select(ToTypeDto).ToList();
    }

    public async Task<LeaveTypeDto> CreateLeaveTypeAsync(SaveLeaveTypeRequest request, CancellationToken ct = default)
    {
        var name = request.Name.Trim();
        if (await _uow.LeaveTypes.GetByNameAsync(name, ct) is not null)
        {
            throw new ConflictException($"A leave type named '{name}' already exists.");
        }
        if (request.IsPaid && request.MaxDaysPerYear <= 0)
        {
            throw new ValidationException("Paid leave types must have at least 1 max day per year.");
        }

        var type = new LeaveType
        {
            Name = name,
            MaxDaysPerYear = request.IsPaid ? request.MaxDaysPerYear : 0,
            IsPaid = request.IsPaid,
            Color = request.Color,
            Description = request.Description,
        };
        ApplyCreditRules(type, request);

        await _uow.LeaveTypes.AddAsync(type, ct);
        await _uow.SaveChangesAsync(ct);
        return ToTypeDto(type);
    }

    public async Task<LeaveTypeDto> UpdateLeaveTypeAsync(Guid id, SaveLeaveTypeRequest request, CancellationToken ct = default)
    {
        var type = await _uow.LeaveTypes.GetByIdAsync(id, ct)
                   ?? throw NotFoundException.For("Leave type", id);

        if (request.IsPaid && request.MaxDaysPerYear <= 0)
        {
            throw new ValidationException("Paid leave types must have at least 1 max day per year.");
        }

        type.Name = request.Name.Trim();
        type.MaxDaysPerYear = request.IsPaid ? request.MaxDaysPerYear : 0;
        type.IsPaid = request.IsPaid;
        type.Color = request.Color;
        type.Description = request.Description;
        ApplyCreditRules(type, request);

        _uow.LeaveTypes.Update(type);
        await _uow.SaveChangesAsync(ct);
        return ToTypeDto(type);
    }

    private static void ApplyCreditRules(LeaveType type, SaveLeaveTypeRequest request)
    {
        if (request.CreditFrequency is not (LeaveCredit.Yearly or LeaveCredit.Monthly))
        {
            throw new ValidationException("Leave credit must be Yearly or Monthly.");
        }
        if (request.CarryForwardMaxDays < 0)
        {
            throw new ValidationException("Carry forward days cannot be negative.");
        }
        if (request.IsPaid && request.MaxBalance is { } limit && (limit <= 0 || limit < request.CarryForwardMaxDays))
        {
            throw new ValidationException("The maximum balance must be more than 0 and at least as much as the carry forward days.");
        }

        // Unpaid leave has no balance to build up.
        type.CreditFrequency = request.IsPaid ? request.CreditFrequency : LeaveCredit.Yearly;
        type.CarryForwardMaxDays = request.IsPaid ? request.CarryForwardMaxDays : 0;
        type.MaxBalance = request.IsPaid ? request.MaxBalance : null;
        type.CarryForwardFromYear = type.CarryForwardMaxDays > 0 ? type.CarryForwardFromYear ?? DateTime.UtcNow.Year : null;
    }

    public async Task DeleteLeaveTypeAsync(Guid id, CancellationToken ct = default)
    {
        var type = await _uow.LeaveTypes.GetByIdAsync(id, ct)
                   ?? throw NotFoundException.For("Leave type", id);

        type.IsActive = false;
        _uow.LeaveTypes.Update(type);
        await _uow.SaveChangesAsync(ct);
    }

    public async Task<PagedResult<LeaveRequestDto>> SearchAsync(
        string? search,
        LeaveStatus? status,
        int page,
        int pageSize,
        CancellationToken ct = default,
        string? leaveType = null)
    {
        var (safePage, safeSize) = Paging.Normalise(page, pageSize);
        if (_currentUser.TeamEmployeeIds.Count == 0 && _currentUser.SelfServiceScope() is { } ownId)
        {
            var own = (await _uow.LeaveRequests.ListForEmployeeAsync(ownId, ct))
                .Where(r => status is null || r.Status == status)
                .Where(r => string.IsNullOrWhiteSpace(leaveType) || r.LeaveType?.Name == leaveType)
                .Select(ToRequestDto)
                .ToList()
                .Matching(search, r => r.LeaveType, r => r.Reason);
            return own.ToPage(safePage, safeSize);
        }
        var (items, total) = await _uow.LeaveRequests.SearchAsync(search, status, safePage, safeSize, ct, _currentUser.TeamScope(), leaveType);
        return new PagedResult<LeaveRequestDto>(items.Select(ToRequestDto).ToList(), total, safePage, safeSize);
    }

    public async Task<IReadOnlyList<LeaveRequestDto>> ListForEmployeeAsync(Guid employeeId, CancellationToken ct = default)
    {
        _currentUser.EnsureCanViewEmployee(employeeId);
        var items = await _uow.LeaveRequests.ListForEmployeeAsync(employeeId, ct);
        return items.Select(ToRequestDto).ToList();
    }

    /// <summary>Every rule a leave must pass, shared by a new request and an edited one. Returns the days it uses.</summary>
    public async Task<LeaveDaysDto> CountDaysAsync(Guid? employeeId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var id = await ResolveEmployeeIdAsync(employeeId, ct);
        var employee = await _uow.Employees.GetWithDetailsAsync(id, ct) ?? throw NotFoundException.For("Employee", id);
        if (to < from || to.DayNumber - from.DayNumber > 366) return new LeaveDaysDto(0, 0, 0, 0, false, []);

        var settings = await _uow.CompanySettings.FirstOrDefaultAsync(_uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        var holidays = await HolidaysOfAsync(employee, from, to, ct);
        var total = to.DayNumber - from.DayNumber + 1;
        var weekOffs = Enumerable.Range(0, total).Select(from.AddDays)
            .Count(d => !holidays.ContainsKey(d) && AttendanceService.IsEmployeeWeekOff(employee, d, settings?.WorkingDaysPerWeek ?? 5.0m));
        return new LeaveDaysDto(total, holidays.Count, weekOffs, total - holidays.Count - weekOffs, holidays.Count == total, HolidayLabels(holidays));
    }

    private async Task<Dictionary<DateOnly, Holiday>> HolidaysOfAsync(Employee employee, DateOnly from, DateOnly to, CancellationToken ct) =>
        OrganizationService.ExpandHolidayMap(
            (await _uow.Holidays.ToListAsync(_uow.Holidays.Query().Where(h => h.Date <= to && (h.EndDate ?? h.Date) >= from), ct))
                .Where(h => OrganizationService.HolidayAppliesToEmployee(h, employee)).ToList(), from, to);

    private static List<string> HolidayLabels(Dictionary<DateOnly, Holiday> holidays) =>
        holidays.Values.GroupBy(h => h.Id).Select(g => g.First()).Select(h =>
            h.EndDate is { } end && end > h.Date ? $"{h.Name} ({h.Date:MMM d, yyyy} – {end:MMM d, yyyy})" : $"{h.Name} ({h.Date:MMM d, yyyy})").ToList();

    private async Task<(LeaveType Type, decimal Days, string? Session)> CheckAsync(
        Employee targetEmp, UpdateLeaveRequest request, Guid? ignoreId, CancellationToken ct)
    {
        var employeeId = targetEmp.Id;
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new ValidationException("Enter the reason first");
        }
        if (request.ToDate < request.FromDate)
        {
            throw new ValidationException("The end date must be on or after the start date.");
        }
        if (request.IsHalfDay && request.FromDate != request.ToDate)
        {
            throw new ValidationException("A half-day leave must start and end on the same date.");
        }
        var session = request.IsHalfDay ? request.HalfDaySession : null;
        if (request.IsHalfDay && session is not (FirstHalf or SecondHalf))
        {
            throw new ValidationException("Choose the first half or the second half of the day.");
        }
        if (request.ToDate.DayNumber - request.FromDate.DayNumber > 366)
        {
            throw new ValidationException("A single leave request cannot be longer than one year.");
        }

        var type = await _uow.LeaveTypes.GetByIdAsync(request.LeaveTypeId, ct)
                   ?? throw NotFoundException.For("Leave type", request.LeaveTypeId);

        var settings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        var localToday = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Formatting.ResolveTimeZone(settings?.TimeZone)));

        if (request.FromDate < targetEmp.JoinDate)
        {
            throw new ValidationException($"Leave cannot start before the joining date ({targetEmp.JoinDate:MMM d, yyyy}).");
        }
        if (!_currentUser.IsHrOrAdmin() && request.FromDate < localToday)
        {
            throw new ValidationException("Leave cannot be applied for a past date. Please ask an administrator to record it.");
        }
        var holidayMap = await HolidaysOfAsync(targetEmp, request.FromDate, request.ToDate, ct);

        var workingDaysPerWeek = settings?.WorkingDaysPerWeek ?? 5.0m;
        decimal CountLeaveDays(DateOnly from, DateOnly to)
        {
            var days = 0m;
            for (var date = from; date <= to; date = date.AddDays(1))
            {
                if (!holidayMap.ContainsKey(date) && !AttendanceService.IsEmployeeWeekOff(targetEmp, date, workingDaysPerWeek)) days++;
            }
            return request.IsHalfDay ? days / 2m : days;
        }

        var requestedDays = CountLeaveDays(request.FromDate, request.ToDate);
        if (requestedDays == 0 && holidayMap.Count == 0)
        {
            throw new ValidationException("The selected dates are weekly off days, so no leave is needed.");
        }
        if (requestedDays == 0)
        {
            var holidayLabels = string.Join(", ", HolidayLabels(holidayMap));
            throw new ValidationException(
                $"Cannot apply for leave on company holiday period: {holidayLabels}. Leave cannot be submitted for dates that are already company holidays.");
        }

        await EnsurePayrollOpenAsync(request.FromDate, request.ToDate, ct);
        await EnsureNoOverlapAsync(_uow, employeeId, request.FromDate, request.ToDate, request.IsHalfDay, session, ignoreId, true, ct);

        if (!IsUnlimitedLeaveType(type))
        {
            var occupying = (await _uow.LeaveRequests.ListForEmployeeAsync(employeeId, ct))
                .Where(r => r.Id != ignoreId && (r.Status == LeaveStatus.Approved || r.Status == LeaveStatus.Pending))
                .ToList();
            var adjustments = await _uow.LeaveBalanceAdjustments.ToListAsync(
                _uow.LeaveBalanceAdjustments.Query().Where(a => a.EmployeeId == employeeId && a.LeaveTypeId == type.Id), ct);
            for (var yr = request.FromDate.Year; yr <= request.ToDate.Year; yr++)
            {
                var jan1 = new DateOnly(yr, 1, 1);
                var dec31 = new DateOnly(yr, 12, 31);
                var sliceFrom = request.FromDate > jan1 ? request.FromDate : jan1;
                var sliceTo = request.ToDate < dec31 ? request.ToDate : dec31;
                var sliceDays = CountLeaveDays(sliceFrom, sliceTo);
                if (sliceDays == 0) continue;

                // Monthly credit counts up to the month the leave starts in, so days not earned by then cannot be used.
                var available = LeaveCredit.For(type, targetEmp.JoinDate, yr, sliceFrom, occupying, adjustments).Balance;
                if (sliceDays > available)
                {
                    throw new ValidationException(
                        $"Insufficient {type.Name} balance for {yr}. Available: {available:0.##} day(s), Requested: {sliceDays:0.##} day(s). Please apply for Unpaid Leave (one day's salary deducted per day) or reduce your requested days.");
                }
            }
        }

        return (type, requestedDays, session);
    }

    public async Task<LeaveRequestDto> CreateAsync(CreateLeaveRequest request, CancellationToken ct = default)
    {
        var employeeId = await ResolveEmployeeIdAsync(request.EmployeeId, ct);
        var targetEmp = await _uow.Employees.GetWithDetailsAsync(employeeId, ct)
                        ?? await _uow.Employees.GetByIdAsync(employeeId, ct)
                        ?? throw NotFoundException.For("Employee", employeeId);
        var (type, requestedDays, session) = await CheckAsync(
            targetEmp,
            new UpdateLeaveRequest(request.LeaveTypeId, request.FromDate, request.ToDate, request.Reason, request.IsHalfDay, request.HalfDaySession),
            null, ct);

        // HR applies only for themselves and approves the rest. An administrator can still record leave for anyone.
        var isHrDirect = _currentUser.IsHrOrAdmin() && !await RoleGuard.IsOwnRequestAsync(_uow, _currentUser, employeeId, ct);
        if (isHrDirect && !RoleGuard.IsAdmin(_currentUser.Role))
        {
            throw new ForbiddenException("You can apply for your own leave only. The employee applies for theirs, and you approve it.");
        }
        var leave = new LeaveRequest
        {
            EmployeeId = employeeId,
            LeaveTypeId = type.Id,
            FromDate = request.FromDate,
            ToDate = request.ToDate,
            Days = requestedDays,
            IsHalfDay = request.IsHalfDay,
            HalfDaySession = session,
            Reason = request.Reason.Trim(),
            Status = isHrDirect ? LeaveStatus.Approved : LeaveStatus.Pending,
            SubmittedAtUtc = DateTime.UtcNow,
            DecidedAtUtc = isHrDirect ? DateTime.UtcNow : null,
            DecidedByUserId = isHrDirect ? _currentUser.UserId : null,
            DecisionNote = isHrDirect ? "Applied directly by HR / Admin" : null,
        };

        await _uow.LeaveRequests.AddAsync(leave, ct);

        var emp = await _uow.Employees.GetByIdAsync(employeeId, ct);
        var empName = emp != null ? $"{emp.FirstName} {emp.LastName}".Trim() : "Employee";

        Guid? targetUserId = null;
        if (isHrDirect)
        {
            var empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.EmployeeId == employeeId), ct);
            if (empUser == null && emp != null && !string.IsNullOrWhiteSpace(emp.Email))
            {
                empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.Email == emp.Email), ct);
            }
            targetUserId = empUser?.Id;
        }
        else
        {
            await TeamAccess.NotifyManagerAsync(_uow, emp, "Team Leave Request",
                $"{empName} applied for {leave.Days:0.#} day(s) of {type.Name} ({leave.FromDate:MMM d} - {leave.ToDate:MMM d}).", ct);
        }

        await _uow.Notifications.AddAsync(new Notification
        {
            UserId = targetUserId,
            IconKey = "check",
            Title = isHrDirect ? "Leave Applied & Approved" : "New Leave Request",
            Message = isHrDirect
                ? $"HR recorded and approved {leave.Days:0.#} day(s) of {type.Name} for {empName} ({leave.FromDate:MMM d} - {leave.ToDate:MMM d})."
                : $"{empName} applied for {leave.Days:0.#} day(s) of {type.Name} ({leave.FromDate:MMM d} - {leave.ToDate:MMM d}).",
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        await _uow.SaveChangesAsync(ct);

        return await LoadDtoAsync(leave.Id, ct);
    }

    /// <summary>Changes a leave that still waits for a decision. A decided one is final.</summary>
    public async Task<LeaveRequestDto> UpdateAsync(Guid id, UpdateLeaveRequest request, CancellationToken ct = default)
    {
        var leave = await _uow.LeaveRequests.GetWithDetailsAsync(id, ct)
                    ?? throw NotFoundException.For("Leave request", id);
        _currentUser.EnsureCanAccessEmployee(leave.EmployeeId);

        if (leave.Status == LeaveStatus.Approved)
        {
            throw new ConflictException("An approved leave cannot be edited.");
        }
        if (leave.Status != LeaveStatus.Pending)
        {
            throw new ConflictException("A rejected or cancelled leave cannot be edited. Please apply again.");
        }

        var employee = await _uow.Employees.GetWithDetailsAsync(leave.EmployeeId, ct) ?? leave.Employee
                       ?? throw NotFoundException.For("Employee", leave.EmployeeId);
        var (type, days, session) = await CheckAsync(employee, request, leave.Id, ct);

        var before = Describe(leave.LeaveType?.Name, leave.FromDate, leave.ToDate, leave.Days, leave.HalfDaySession);
        var after = Describe(type.Name, request.FromDate, request.ToDate, days, session);
        var actor = _currentUser.Email ?? _currentUser.Role ?? "User";
        var line = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC, {actor}: {before} -> {after}";

        leave.LeaveTypeId = type.Id;
        leave.LeaveType = type;
        leave.FromDate = request.FromDate;
        leave.ToDate = request.ToDate;
        leave.Days = days;
        leave.IsHalfDay = request.IsHalfDay;
        leave.HalfDaySession = session;
        leave.Reason = request.Reason.Trim();
        leave.ChangeLog = string.IsNullOrEmpty(leave.ChangeLog) ? line : $"{leave.ChangeLog}\n{line}";
        _uow.LeaveRequests.Update(leave);

        await _uow.Notifications.AddAsync(new Notification
        {
            IconKey = "check",
            Title = "Leave Request Changed",
            Message = $"{employee.FullName}: {before} was changed to {after}. It needs approval.",
            TimeLabel = "Just now",
        }, ct);

        await _uow.SaveChangesAsync(ct);
        return await LoadDtoAsync(leave.Id, ct);
    }

    private static string Describe(string? type, DateOnly from, DateOnly to, decimal days, string? session) =>
        $"{type ?? "Leave"}, {from:MMM d, yyyy}{(to > from ? $" to {to:MMM d, yyyy}" : string.Empty)}, {days:0.#} day(s){SessionLabel(session)}";

    internal static string SessionLabel(string? session) => session switch
    {
        FirstHalf => " (first half)",
        SecondHalf => " (second half)",
        _ => string.Empty,
    };

    /// <summary>Last checks before a request becomes an approved leave, from whichever screen it is approved.</summary>
    internal static async Task EnsureCanApproveAsync(IUnitOfWork uow, LeaveRequest leave, CancellationToken ct)
    {
        await EnsureNoOverlapAsync(uow, leave.EmployeeId, leave.FromDate, leave.ToDate, leave.IsHalfDay, leave.HalfDaySession, leave.Id, false, ct);
        await EnsurePayrollOpenAsync(uow, leave.FromDate, leave.ToDate, ct);
    }

    public async Task<LeaveRequestDto> DecideAsync(Guid id, bool approved, LeaveDecisionRequest? request, CancellationToken ct = default)
    {
        var leave = await _uow.LeaveRequests.GetWithDetailsAsync(id, ct)
                    ?? throw NotFoundException.For("Leave request", id);
        _currentUser.EnsureCanDecideFor(leave.EmployeeId);

        if (leave.Status != LeaveStatus.Pending)
        {
            throw new ConflictException("This leave request has already been decided.");
        }

        if (!approved && string.IsNullOrWhiteSpace(request?.Note))
        {
            throw new ValidationException("Rejection reason is mandatory when rejecting a leave request.");
        }

        await RoleGuard.EnsureNotOwnRequestAsync(_uow, _currentUser, leave.EmployeeId, ct);
        if (approved)
        {
            await EnsureCanApproveAsync(_uow, leave, ct);
        }

        leave.Status = approved ? LeaveStatus.Approved : LeaveStatus.Rejected;
        leave.DecidedAtUtc = DateTime.UtcNow;
        leave.DecidedByUserId = _currentUser.UserId;
        leave.DecisionNote = request?.Note?.Trim();

        _uow.LeaveRequests.Update(leave);

        var empName = leave.Employee != null ? $"{leave.Employee.FirstName} {leave.Employee.LastName}".Trim() : "Employee";
        var empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.EmployeeId == leave.EmployeeId), ct);
        if (empUser == null && leave.Employee != null && !string.IsNullOrWhiteSpace(leave.Employee.Email))
        {
            empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.Email == leave.Employee.Email), ct);
        }

        var reasonSuffix = !approved && !string.IsNullOrWhiteSpace(leave.DecisionNote) ? $" Reason: {leave.DecisionNote}" : "";
        var decidedBy = _currentUser.IsSelfServiceOnly() ? "your manager" : "HR";
        var notifMessage = approved
            ? $"Your leave request for {leave.Days:0.#} day(s) ({leave.FromDate:MMM d} - {leave.ToDate:MMM d}) was approved by {decidedBy}."
            : $"Your leave request for {leave.Days:0.#} day(s) ({leave.FromDate:MMM d} - {leave.ToDate:MMM d}) was rejected by {decidedBy}.{reasonSuffix}";

        await _uow.Notifications.AddAsync(new Notification
        {
            UserId = empUser?.Id,
            IconKey = approved ? "check" : "x",
            Title = approved ? "Leave Approved" : "Leave Rejected",
            Message = notifMessage,
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        await _uow.SaveChangesAsync(ct);
        return ToRequestDto(leave);
    }

    public async Task<IReadOnlyList<LeaveBalanceDto>> GetBalancesAsync(Guid employeeId, CancellationToken ct = default)
    {
        _currentUser.EnsureCanViewEmployee(employeeId);
        var year = DateTime.UtcNow.Year;
        var types = await _uow.LeaveTypes.ToListAsync(
            _uow.LeaveTypes.Query().Where(t => t.IsActive).OrderBy(t => t.Name),
            ct);
        var requests = await _uow.LeaveRequests.ListForEmployeeAsync(employeeId, ct);
        var adjustments = await _uow.LeaveBalanceAdjustments.ToListAsync(
            _uow.LeaveBalanceAdjustments.Query().Where(a => a.EmployeeId == employeeId),
            ct);
        var joinDate = (await _uow.Employees.GetByIdAsync(employeeId, ct))?.JoinDate;

        return BuildBalancesForEmployee(year, types, requests, adjustments, joinDate);
    }

    public async Task<IReadOnlyList<EmployeeLeaveBalanceSummaryDto>> GetAllBalancesAsync(
        int? year = null,
        Guid? employeeId = null,
        CancellationToken ct = default)
    {
        var targetYear = year ?? DateTime.UtcNow.Year;
        var jan1 = new DateOnly(targetYear, 1, 1);
        var dec31 = new DateOnly(targetYear, 12, 31);
        var nextDec31 = dec31.AddYears(1);

        var types = await _uow.LeaveTypes.ToListAsync(
            _uow.LeaveTypes.Query().Where(t => t.IsActive).OrderBy(t => t.Name),
            ct);

        // Older years are only needed when unused days were carried from them.
        var firstCarriedYear = types.Min(t => t.CarryForwardFromYear) ?? targetYear;
        var historyFrom = firstCarriedYear < targetYear ? new DateOnly(firstCarriedYear, 1, 1) : jan1;

        var scope = _currentUser.TeamScope();
        var employees = await _uow.Employees.ListWithDepartmentAsync(ct);
        var filteredEmployees = employees
            .Where(e => scope is null || scope.Contains(e.Id))
            .Where(e => e.Status != EmploymentStatus.Terminated && e.Status != EmploymentStatus.Resigned)
            .Where(e => !employeeId.HasValue || e.Id == employeeId.Value)
            .OrderBy(e => e.EmployeeCode)
            .ToList();

        var requests = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query().Where(r =>
                r.Status == LeaveStatus.Approved &&
                r.FromDate <= nextDec31 &&
                r.ToDate >= historyFrom),
            ct);

        var adjustments = await _uow.LeaveBalanceAdjustments.ToListAsync(
            _uow.LeaveBalanceAdjustments.Query().Where(a => a.Year <= targetYear),
            ct);

        var reqsByEmp = requests.GroupBy(r => r.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
        var adjsByEmp = adjustments.GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());

        return filteredEmployees.Select(emp =>
        {
            var empReqs = reqsByEmp.TryGetValue(emp.Id, out var rList) ? rList : new List<LeaveRequest>();
            var empAdjs = adjsByEmp.TryGetValue(emp.Id, out var aList) ? aList : new List<LeaveBalanceAdjustment>();
            return new EmployeeLeaveBalanceSummaryDto(
                emp.Id,
                emp.EmployeeCode,
                $"{emp.FirstName} {emp.LastName}".Trim(),
                emp.Department?.Name ?? "—",
                BuildBalancesForEmployee(targetYear, types, empReqs, empAdjs, emp.JoinDate));
        }).ToList();
    }

    public async Task<IReadOnlyList<LeaveBalanceDto>> AdjustBalanceAsync(
        AdjustLeaveBalanceRequest request,
        CancellationToken ct = default)
    {
        if (request.Days == 0)
        {
            throw new ValidationException("Adjustment days must be non-zero (positive to credit, negative to deduct).");
        }
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new ValidationException("A reason is required to adjust leave balance.");
        }

        var employee = await _uow.Employees.GetByIdAsync(request.EmployeeId, ct)
                       ?? throw NotFoundException.For("Employee", request.EmployeeId);
        await RoleGuard.EnsureNotOwnLeaveBalanceAsync(_uow, _currentUser, employee.Id, ct);
        var type = await _uow.LeaveTypes.GetByIdAsync(request.LeaveTypeId, ct)
                   ?? throw NotFoundException.For("Leave type", request.LeaveTypeId);

        var adjustment = new LeaveBalanceAdjustment
        {
            EmployeeId = employee.Id,
            LeaveTypeId = type.Id,
            Year = request.Year,
            Days = request.Days,
            Reason = request.Reason.Trim(),
            AdjustedByUserId = _currentUser.UserId,
            CreatedAtUtc = DateTime.UtcNow,
        };

        await _uow.LeaveBalanceAdjustments.AddAsync(adjustment, ct);
        await _uow.SaveChangesAsync(ct);

        var requests = await _uow.LeaveRequests.ListForEmployeeAsync(employee.Id, ct);
        var types = await _uow.LeaveTypes.ToListAsync(
            _uow.LeaveTypes.Query().Where(t => t.IsActive).OrderBy(t => t.Name), ct);
        var adjustments = await _uow.LeaveBalanceAdjustments.ToListAsync(
            _uow.LeaveBalanceAdjustments.Query().Where(a => a.EmployeeId == employee.Id), ct);

        return BuildBalancesForEmployee(request.Year, types, requests, adjustments, employee.JoinDate);
    }

    internal static bool IsUnlimitedLeaveType(LeaveType type) =>
        !type.IsPaid || type.Name.Contains("unpaid", StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<LeaveBalanceDto> BuildBalancesForEmployee(
        int year,
        IReadOnlyList<LeaveType> types,
        IReadOnlyList<LeaveRequest> requests,
        IReadOnlyList<LeaveBalanceAdjustment> adjustments,
        DateOnly? joinDate = null)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var asOf = year == today.Year ? today : year < today.Year ? new DateOnly(year, 12, 31) : new DateOnly(year, 1, 1);
        var approved = LeaveCredit.Approved(requests).ToList();

        return types.Select(type =>
        {
            var p = LeaveCredit.For(type, joinDate, year, asOf, approved, adjustments);
            var nextYear = LeaveCredit.UsedIn(year + 1, type, approved);
            return IsUnlimitedLeaveType(type)
                ? new LeaveBalanceDto(type.Name, 0, 0, p.Used, type.Color, 0, (int)p.Adjusted, type.Id, false, true, Year: year, UsedNextYear: nextYear)
                : new LeaveBalanceDto(type.Name, p.Balance, p.Total, p.Used, type.Color, type.MaxDaysPerYear, (int)p.Adjusted, type.Id, true, false,
                    p.CarriedForward, p.Credited, year, nextYear);
        }).ToList();
    }

    /// <summary>
    /// Refuses a second leave on days that already have one. The two halves of one date are allowed.
    /// Pending requests only block new requests, not the approval of one of them.
    /// </summary>
    internal static async Task EnsureNoOverlapAsync(
        IUnitOfWork uow,
        Guid employeeId,
        DateOnly from,
        DateOnly to,
        bool isHalfDay,
        string? session,
        Guid? ignoreId,
        bool includePending,
        CancellationToken ct)
    {
        var existing = await uow.LeaveRequests.ToListAsync(
            uow.LeaveRequests.Query().Where(l =>
                l.EmployeeId == employeeId &&
                l.FromDate <= to && l.ToDate >= from &&
                (l.Status == LeaveStatus.Approved || (includePending && l.Status == LeaveStatus.Pending))),
            ct);
        existing = existing.Where(l => l.Id != ignoreId).ToList();
        if (existing.Count == 0) return;
        if (isHalfDay && existing.Count == 1 && existing[0].IsHalfDay &&
            (session is null || existing[0].HalfDaySession is null || existing[0].HalfDaySession != session)) return;

        var clash = existing[0];
        throw new ConflictException(
            $"There is already {(clash.Status == LeaveStatus.Approved ? "an approved" : "a pending")} leave from "
            + $"{clash.FromDate:MMM d, yyyy} to {clash.ToDate:MMM d, yyyy} covering these dates.");
    }

    private Task EnsurePayrollOpenAsync(DateOnly from, DateOnly to, CancellationToken ct) => EnsurePayrollOpenAsync(_uow, from, to, ct);

    private static async Task EnsurePayrollOpenAsync(IUnitOfWork uow, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var first = from.Year * 12 + from.Month;
        var last = to.Year * 12 + to.Month;
        var locked = await uow.PayrollRuns.FirstOrDefaultAsync(
            uow.PayrollRuns.Query().Where(p =>
                p.Status == PayrollStatus.Processed && p.Year * 12 + p.Month >= first && p.Year * 12 + p.Month <= last),
            ct);
        if (locked is not null)
        {
            throw new ConflictException(
                $"Payroll for {Formatting.MonthYear(locked.Month, locked.Year)} is finalized, so leave cannot be added or changed in that month. HR must reopen it first.");
        }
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

    private async Task<LeaveRequestDto> LoadDtoAsync(Guid id, CancellationToken ct)
    {
        var leave = await _uow.LeaveRequests.GetWithDetailsAsync(id, ct)
                    ?? throw NotFoundException.For("Leave request", id);
        return ToRequestDto(leave);
    }

    private static LeaveTypeDto ToTypeDto(LeaveType t) =>
        new(t.Id, t.Name, t.MaxDaysPerYear, t.IsPaid, t.Color, t.Description, t.CreditFrequency, t.CarryForwardMaxDays, t.MaxBalance, t.CarryForwardFromYear);

    public async Task<LeaveSummaryDto> GetSummaryAsync(CancellationToken ct = default)
    {
        // Count in SQL instead of materialising every leave request.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var requests = _uow.LeaveRequests.Query();
        if (_currentUser.TeamScope() is { } scope)
        {
            requests = requests.Where(r => scope.Contains(r.EmployeeId));
        }

        var counts = await _uow.LeaveRequests.FirstOrDefaultAsync(
            requests.GroupBy(_ => 1).Select(g => new
            {
                Total = g.Count(),
                Pending = g.Sum(r => r.Status == LeaveStatus.Pending ? 1 : 0),
                Approved = g.Sum(r => r.Status == LeaveStatus.Approved ? 1 : 0),
                Rejected = g.Sum(r => r.Status == LeaveStatus.Rejected ? 1 : 0),
                OnLeaveToday = g.Sum(r => r.Status == LeaveStatus.Approved && r.FromDate <= today && r.ToDate >= today ? 1 : 0),
            }),
            ct);

        return new LeaveSummaryDto(
            counts?.Total ?? 0,
            counts?.Pending ?? 0,
            counts?.Approved ?? 0,
            counts?.Rejected ?? 0,
            counts?.OnLeaveToday ?? 0);
    }

    private static LeaveRequestDto ToRequestDto(LeaveRequest r)
    {
        var name = r.Employee is null ? "—" : $"{r.Employee.FirstName} {r.Employee.LastName}".Trim();
        return new LeaveRequestDto(
            r.Id,
            r.EmployeeId,
            name,
            Formatting.Initials(name),
            r.LeaveType?.Name ?? "—",
            r.FromDate,
            r.ToDate,
            r.Days,
            r.Reason,
            r.Status.ToString(),
            r.SubmittedAtUtc,
            Formatting.Relative(r.SubmittedAtUtc),
            r.DecisionNote,
            r.DecidedAtUtc,
            r.IsHalfDay,
            r.HalfDaySession,
            r.LeaveTypeId,
            r.ChangeLog);
    }
}
