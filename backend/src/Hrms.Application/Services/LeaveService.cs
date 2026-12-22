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

        _uow.LeaveTypes.Update(type);
        await _uow.SaveChangesAsync(ct);
        return ToTypeDto(type);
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
        CancellationToken ct = default)
    {
        var (safePage, safeSize) = Paging.Normalise(page, pageSize);
        var (items, total) = await _uow.LeaveRequests.SearchAsync(search, status, safePage, safeSize, ct);
        return new PagedResult<LeaveRequestDto>(items.Select(ToRequestDto).ToList(), total, safePage, safeSize);
    }

    public async Task<IReadOnlyList<LeaveRequestDto>> ListForEmployeeAsync(Guid employeeId, CancellationToken ct = default)
    {
        var items = await _uow.LeaveRequests.ListForEmployeeAsync(employeeId, ct);
        return items.Select(ToRequestDto).ToList();
    }

    public async Task<LeaveRequestDto> CreateAsync(CreateLeaveRequest request, CancellationToken ct = default)
    {
        if (request.ToDate < request.FromDate)
        {
            throw new ValidationException("The end date must be on or after the start date.");
        }

        var employeeId = await ResolveEmployeeIdAsync(request.EmployeeId, ct);
        var targetEmp = await _uow.Employees.GetWithDetailsAsync(employeeId, ct)
                        ?? await _uow.Employees.GetByIdAsync(employeeId, ct)
                        ?? throw NotFoundException.For("Employee", employeeId);

        var type = await _uow.LeaveTypes.GetByIdAsync(request.LeaveTypeId, ct)
                   ?? throw NotFoundException.For("Leave type", request.LeaveTypeId);

        var overlappingHolidays = (await _uow.Holidays.ToListAsync(
            _uow.Holidays.Query().Where(h => h.Date <= request.ToDate && (h.EndDate ?? h.Date) >= request.FromDate),
            ct)).Where(h => OrganizationService.HolidayAppliesToEmployee(h, targetEmp)).ToList();
        var holidayMap = OrganizationService.ExpandHolidayMap(overlappingHolidays, request.FromDate, request.ToDate);

        var totalRangeDays = request.ToDate.DayNumber - request.FromDate.DayNumber + 1;
        var requestedDays = Math.Max(0, totalRangeDays - holidayMap.Count);
        if (requestedDays == 0)
        {
            var holidayLabels = string.Join(", ",
                holidayMap.Values
                    .GroupBy(h => h.Id)
                    .Select(g =>
                    {
                        var h = g.First();
                        var range = h.EndDate is { } e && e > h.Date
                            ? $"{h.Date:MMM d, yyyy} – {e:MMM d, yyyy}"
                            : $"{h.Date:MMM d, yyyy}";
                        return $"{h.Name} ({range})";
                    }));
            throw new ValidationException(
                $"Cannot apply for leave on company holiday period: {holidayLabels}. Leave cannot be submitted for dates that are already company holidays.");
        }

        if (!IsUnlimitedLeaveType(type))
        {
            var existingRequests = await _uow.LeaveRequests.ListForEmployeeAsync(employeeId, ct);
            for (var yr = request.FromDate.Year; yr <= request.ToDate.Year; yr++)
            {
                var jan1 = new DateOnly(yr, 1, 1);
                var dec31 = new DateOnly(yr, 12, 31);
                var sliceFrom = request.FromDate > jan1 ? request.FromDate : jan1;
                var sliceTo = request.ToDate < dec31 ? request.ToDate : dec31;
                var sliceHolidayDays = holidayMap.Keys.Count(d => d >= sliceFrom && d <= sliceTo);
                var sliceDays = Math.Max(0, (sliceTo.DayNumber - sliceFrom.DayNumber) + 1 - sliceHolidayDays);
                if (sliceDays == 0) continue;

                var yearAdjustments = await _uow.LeaveBalanceAdjustments.ToListAsync(
                    _uow.LeaveBalanceAdjustments.Query().Where(a => a.EmployeeId == employeeId && a.LeaveTypeId == type.Id && a.Year == yr),
                    ct);
                var allocated = Math.Max(0, type.MaxDaysPerYear + yearAdjustments.Sum(a => a.Days));
                var occupied = existingRequests
                    .Where(r => r.LeaveTypeId == type.Id && (r.Status == LeaveStatus.Approved || r.Status == LeaveStatus.Pending) && r.FromDate <= dec31 && r.ToDate >= jan1)
                    .Sum(r =>
                    {
                        var f = r.FromDate > jan1 ? r.FromDate : jan1;
                        var t = r.ToDate < dec31 ? r.ToDate : dec31;
                        var overlap = (t.DayNumber - f.DayNumber) + 1;
                        return Math.Min(r.Days, Math.Max(0, overlap));
                    });
                var available = Math.Max(0, allocated - occupied);
                if (sliceDays > available)
                {
                    throw new ValidationException(
                        $"Insufficient {type.Name} balance for {yr}. Available: {available} day(s), Requested: {sliceDays} day(s). Please apply for Unpaid Leave (one day's salary deducted per day) or reduce your requested days.");
                }
            }
        }

        var isHrDirect = _currentUser.IsHrOrAdmin();
        var leave = new LeaveRequest
        {
            EmployeeId = employeeId,
            LeaveTypeId = type.Id,
            FromDate = request.FromDate,
            ToDate = request.ToDate,
            Days = requestedDays,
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

        await _uow.Notifications.AddAsync(new Notification
        {
            UserId = targetUserId,
            IconKey = "check",
            Title = isHrDirect ? "Leave Applied & Approved" : "New Leave Request",
            Message = isHrDirect
                ? $"HR recorded and approved {leave.Days} day(s) of {type.Name} for {empName} ({leave.FromDate:MMM d} - {leave.ToDate:MMM d})."
                : $"{empName} applied for {leave.Days} day(s) of {type.Name} ({leave.FromDate:MMM d} - {leave.ToDate:MMM d}).",
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        await _uow.SaveChangesAsync(ct);

        return await LoadDtoAsync(leave.Id, ct);
    }

    public async Task<LeaveRequestDto> DecideAsync(Guid id, bool approved, LeaveDecisionRequest? request, CancellationToken ct = default)
    {
        var leave = await _uow.LeaveRequests.GetWithDetailsAsync(id, ct)
                    ?? throw NotFoundException.For("Leave request", id);

        if (leave.Status != LeaveStatus.Pending)
        {
            throw new ConflictException("This leave request has already been decided.");
        }

        if (!approved && string.IsNullOrWhiteSpace(request?.Note))
        {
            throw new ValidationException("Rejection reason is mandatory when rejecting a leave request.");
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
        var notifMessage = approved
            ? $"Your leave request for {leave.Days} day(s) ({leave.FromDate:MMM d} - {leave.ToDate:MMM d}) was approved by HR."
            : $"Your leave request for {leave.Days} day(s) ({leave.FromDate:MMM d} - {leave.ToDate:MMM d}) was rejected by HR.{reasonSuffix}";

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
        var year = DateTime.UtcNow.Year;
        var types = await _uow.LeaveTypes.ToListAsync(
            _uow.LeaveTypes.Query().Where(t => t.IsActive).OrderBy(t => t.Name),
            ct);
        var requests = await _uow.LeaveRequests.ListForEmployeeAsync(employeeId, ct);
        var adjustments = await _uow.LeaveBalanceAdjustments.ToListAsync(
            _uow.LeaveBalanceAdjustments.Query().Where(a => a.EmployeeId == employeeId && a.Year == year),
            ct);

        return BuildBalancesForEmployee(year, types, requests, adjustments);
    }

    public async Task<IReadOnlyList<EmployeeLeaveBalanceSummaryDto>> GetAllBalancesAsync(
        int? year = null,
        Guid? employeeId = null,
        CancellationToken ct = default)
    {
        var targetYear = year ?? DateTime.UtcNow.Year;
        var jan1 = new DateOnly(targetYear, 1, 1);
        var dec31 = new DateOnly(targetYear, 12, 31);

        var types = await _uow.LeaveTypes.ToListAsync(
            _uow.LeaveTypes.Query().Where(t => t.IsActive).OrderBy(t => t.Name),
            ct);

        var employees = await _uow.Employees.ListWithDepartmentAsync(ct);
        var filteredEmployees = employees
            .Where(e => e.Status != EmploymentStatus.Terminated && e.Status != EmploymentStatus.Resigned)
            .Where(e => !employeeId.HasValue || e.Id == employeeId.Value)
            .OrderBy(e => e.EmployeeCode)
            .ToList();

        var requests = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query().Where(r =>
                r.Status == LeaveStatus.Approved &&
                r.FromDate <= dec31 &&
                r.ToDate >= jan1),
            ct);

        var adjustments = await _uow.LeaveBalanceAdjustments.ToListAsync(
            _uow.LeaveBalanceAdjustments.Query().Where(a => a.Year == targetYear),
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
                BuildBalancesForEmployee(targetYear, types, empReqs, empAdjs));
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
            _uow.LeaveBalanceAdjustments.Query().Where(a => a.EmployeeId == employee.Id && a.Year == request.Year), ct);

        return BuildBalancesForEmployee(request.Year, types, requests, adjustments);
    }

    internal static bool IsUnlimitedLeaveType(LeaveType type) =>
        !type.IsPaid || type.Name.Contains("unpaid", StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<LeaveBalanceDto> BuildBalancesForEmployee(
        int year,
        IReadOnlyList<LeaveType> types,
        IReadOnlyList<LeaveRequest> requests,
        IReadOnlyList<LeaveBalanceAdjustment> adjustments)
    {
        var jan1 = new DateOnly(year, 1, 1);
        var dec31 = new DateOnly(year, 12, 31);

        return types.Select(type =>
        {
            var used = requests
                .Where(r => r.LeaveTypeId == type.Id && r.Status == LeaveStatus.Approved && r.FromDate <= dec31 && r.ToDate >= jan1)
                .Sum(r =>
                {
                    var from = r.FromDate > jan1 ? r.FromDate : jan1;
                    var to = r.ToDate < dec31 ? r.ToDate : dec31;
                    var overlap = (to.DayNumber - from.DayNumber) + 1;
                    return Math.Min(r.Days, Math.Max(0, overlap));
                });

            var adj = adjustments.Where(a => a.LeaveTypeId == type.Id).Sum(a => a.Days);
            if (IsUnlimitedLeaveType(type))
            {
                return new LeaveBalanceDto(type.Name, 0, 0, used, type.Color, 0, adj, type.Id, false, true);
            }

            var total = Math.Max(0, type.MaxDaysPerYear + adj);
            var remaining = Math.Max(0, total - used);

            return new LeaveBalanceDto(type.Name, remaining, total, used, type.Color, type.MaxDaysPerYear, adj, type.Id, true, false);
        }).ToList();
    }

    private async Task<Guid> ResolveEmployeeIdAsync(Guid? explicitId, CancellationToken ct)
    {
        if (explicitId is { } id && id != Guid.Empty) return id;
        if (_currentUser.EmployeeId is { } own) return own;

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
        new(t.Id, t.Name, t.MaxDaysPerYear, t.IsPaid, t.Color, t.Description);

    public async Task<LeaveSummaryDto> GetSummaryAsync(CancellationToken ct = default)
    {
        // Count in SQL instead of materialising every leave request.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var requests = _uow.LeaveRequests.Query();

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
            r.DecidedAtUtc);
    }
}
