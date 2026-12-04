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

        var type = new LeaveType
        {
            Name = name,
            MaxDaysPerYear = request.MaxDaysPerYear,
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

        type.Name = request.Name.Trim();
        type.MaxDaysPerYear = request.MaxDaysPerYear;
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
        _ = await _uow.Employees.GetByIdAsync(employeeId, ct)
            ?? throw NotFoundException.For("Employee", employeeId);

        var type = await _uow.LeaveTypes.GetByIdAsync(request.LeaveTypeId, ct)
                   ?? throw NotFoundException.For("Leave type", request.LeaveTypeId);

        var leave = new LeaveRequest
        {
            EmployeeId = employeeId,
            LeaveTypeId = type.Id,
            FromDate = request.FromDate,
            ToDate = request.ToDate,
            Days = request.ToDate.DayNumber - request.FromDate.DayNumber + 1,
            Reason = request.Reason.Trim(),
            Status = LeaveStatus.Pending,
            SubmittedAtUtc = DateTime.UtcNow,
        };

        await _uow.LeaveRequests.AddAsync(leave, ct);

        var emp = await _uow.Employees.GetByIdAsync(employeeId, ct);
        var empName = emp != null ? $"{emp.FirstName} {emp.LastName}".Trim() : "Employee";
        await _uow.Notifications.AddAsync(new Notification
        {
            IconKey = "check",
            Title = "New Leave Request",
            Message = $"{empName} applied for {leave.Days} day(s) of {type.Name} ({leave.FromDate:MMM d} - {leave.ToDate:MMM d}).",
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
        var types = await _uow.LeaveTypes.ToListAsync(
            _uow.LeaveTypes.Query().Where(t => t.IsActive).OrderBy(t => t.Name),
            ct);

        var requests = await _uow.LeaveRequests.ListForEmployeeAsync(employeeId, ct);
        var year = DateTime.UtcNow.Year;

        var adjustments = await _uow.LeaveBalanceAdjustments.ToListAsync(
            _uow.LeaveBalanceAdjustments.Query().Where(a => a.EmployeeId == employeeId && a.Year == year),
            ct);

        return types.Select(type =>
        {
            var used = requests
                .Where(r => r.LeaveTypeId == type.Id && r.Status == LeaveStatus.Approved && r.FromDate.Year == year)
                .Sum(r => r.Days);
            var adjusted = adjustments.Where(a => a.LeaveTypeId == type.Id).Sum(a => a.AdjustedDays);
            var total = Math.Max(0, type.MaxDaysPerYear + adjusted);

            return new LeaveBalanceDto(type.Name, Math.Max(0, total - used), total, used, type.Color, type.Id, adjusted);
        }).ToList();
    }

    public async Task<IReadOnlyList<EmployeeLeaveBalanceRowDto>> GetAllBalancesAsync(CancellationToken ct = default)
    {
        var year = DateTime.UtcNow.Year;
        var types = await _uow.LeaveTypes.ToListAsync(
            _uow.LeaveTypes.Query().Where(t => t.IsActive).OrderBy(t => t.Name),
            ct);

        var employees = (await _uow.Employees.ListWithDepartmentAsync(ct))
            .Where(e => e.Status != EmploymentStatus.Terminated && e.Status != EmploymentStatus.Resigned)
            .OrderBy(e => e.EmployeeCode)
            .ToList();

        var allRequests = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query().Where(r => r.Status == LeaveStatus.Approved && r.FromDate.Year == year),
            ct);

        var allAdjustments = await _uow.LeaveBalanceAdjustments.ToListAsync(
            _uow.LeaveBalanceAdjustments.Query().Where(a => a.Year == year),
            ct);

        return employees.Select(emp =>
        {
            var empReqs = allRequests.Where(r => r.EmployeeId == emp.Id).ToList();
            var empAdjs = allAdjustments.Where(a => a.EmployeeId == emp.Id).ToList();

            var balances = types.Select(type =>
            {
                var used = empReqs.Where(r => r.LeaveTypeId == type.Id).Sum(r => r.Days);
                var adjusted = empAdjs.Where(a => a.LeaveTypeId == type.Id).Sum(a => a.AdjustedDays);
                var total = Math.Max(0, type.MaxDaysPerYear + adjusted);
                return new LeaveBalanceDto(type.Name, Math.Max(0, total - used), total, used, type.Color, type.Id, adjusted);
            }).ToList();

            return new EmployeeLeaveBalanceRowDto(
                emp.Id,
                emp.EmployeeCode,
                $"{emp.FirstName} {emp.LastName}".Trim(),
                emp.Department?.Name ?? "—",
                balances);
        }).ToList();
    }

    public async Task<IReadOnlyList<LeaveBalanceDto>> AdjustBalanceAsync(AdjustLeaveBalanceRequest request, CancellationToken ct = default)
    {
        var employee = await _uow.Employees.GetByIdAsync(request.EmployeeId, ct)
                       ?? throw NotFoundException.For("Employee", request.EmployeeId);
        var leaveType = await _uow.LeaveTypes.GetByIdAsync(request.LeaveTypeId, ct)
                        ?? throw NotFoundException.For("Leave type", request.LeaveTypeId);

        var year = request.Year ?? DateTime.UtcNow.Year;
        var adjustment = new LeaveBalanceAdjustment
        {
            EmployeeId = employee.Id,
            LeaveTypeId = leaveType.Id,
            Year = year,
            AdjustedDays = request.AdjustedDays,
            Reason = string.IsNullOrWhiteSpace(request.Reason) ? "Manual HR balance adjustment" : request.Reason.Trim(),
        };

        await _uow.LeaveBalanceAdjustments.AddAsync(adjustment, ct);
        await _uow.SaveChangesAsync(ct);

        return await GetBalancesAsync(employee.Id, ct);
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
