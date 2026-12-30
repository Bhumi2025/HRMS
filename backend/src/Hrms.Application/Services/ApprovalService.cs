using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;

namespace Hrms.Application.Services;

public sealed class ApprovalService : IApprovalService
{
    private readonly IUnitOfWork _uow;
    private readonly ICurrentUser _currentUser;
    private readonly IAttendanceService _attendance;

    public ApprovalService(IUnitOfWork uow, ICurrentUser currentUser, IAttendanceService attendance)
    {
        _uow = uow;
        _currentUser = currentUser;
        _attendance = attendance;
    }

    /// <summary>Whose requests the caller decides on: null for HR and admins, only the team for a Team Manager.</summary>
    private IReadOnlyCollection<Guid>? DecidesFor => _currentUser.IsSelfServiceOnly() ? _currentUser.TeamEmployeeIds : null;

    public async Task<ApprovalSummaryDto> GetSummaryAsync(CancellationToken ct = default)
    {
        var team = DecidesFor;
        var everyone = team is null;
        var ids = team ?? [];
        var nonLeavePending = await _uow.Approvals.ToListAsync(
            _uow.Approvals.Query().Where(a => a.Status == ApprovalStatus.Pending && a.Type != ApprovalType.Leave && (everyone || ids.Contains(a.EmployeeId))),
            ct);
        var pendingLeaves = await _uow.LeaveRequests.CountQueryAsync(
            _uow.LeaveRequests.Query().Where(l => l.Status == LeaveStatus.Pending && (everyone || ids.Contains(l.EmployeeId))),
            ct);
        var regularizations = await _uow.Regularizations.ToListAsync(
            _uow.Regularizations.Query().Where(r => r.Status == ApprovalStatus.Pending && (everyone || ids.Contains(r.EmployeeId))),
            ct);

        return new ApprovalSummaryDto(
            nonLeavePending.Count + pendingLeaves + regularizations.Count,
            pendingLeaves,
            nonLeavePending.Count(a => a.Type == ApprovalType.Overtime),
            regularizations.Count);
    }

    public async Task<IReadOnlyList<ApprovalDto>> ListAsync(
        ApprovalStatus? status,
        ApprovalType? type,
        CancellationToken ct = default)
    {
        var result = new List<ApprovalDto>();
        var team = DecidesFor;
        async Task<IEnumerable<ApprovalDto>> CorrectionsAsync() => (await _uow.Regularizations.SearchAsync(status, 1, int.MaxValue, ct, team)).Items.Select(ToDto);

        if (type == ApprovalType.Leave)
        {
            var leaveStatus = status switch
            {
                ApprovalStatus.Pending => LeaveStatus.Pending,
                ApprovalStatus.Approved => LeaveStatus.Approved,
                ApprovalStatus.Rejected => LeaveStatus.Rejected,
                _ => (LeaveStatus?)null
            };

            var (leaves, _) = await _uow.LeaveRequests.SearchAsync(null, leaveStatus, 1, int.MaxValue, ct, team);
            return leaves.Select(ToDto).ToList();
        }

        if (type == ApprovalType.Regularization)
        {
            return (await CorrectionsAsync()).ToList();
        }

        if (type != null)
        {
            var items = await _uow.Approvals.ListWithEmployeeAsync(status, type, ct);
            return items.Where(a => a.Type != ApprovalType.Leave && (team is null || team.Contains(a.EmployeeId))).Select(ToDto).ToList();
        }

        // type is null -> all approvals (combine non-leave Approvals + LeaveRequests + Regularizations)
        var approvalItems = await _uow.Approvals.ListWithEmployeeAsync(status, null, ct);
        result.AddRange(approvalItems.Where(a => a.Type != ApprovalType.Leave && a.Type != ApprovalType.Regularization && (team is null || team.Contains(a.EmployeeId))).Select(ToDto));

        var mappedLeaveStatus = status switch
        {
            ApprovalStatus.Pending => LeaveStatus.Pending,
            ApprovalStatus.Approved => LeaveStatus.Approved,
            ApprovalStatus.Rejected => LeaveStatus.Rejected,
            _ => (LeaveStatus?)null
        };
        var (allLeaves, _) = await _uow.LeaveRequests.SearchAsync(null, mappedLeaveStatus, 1, int.MaxValue, ct, team);
        result.AddRange(allLeaves.Select(ToDto));

        result.AddRange(await CorrectionsAsync());

        return result.OrderByDescending(x => x.SubmittedAtUtc).ToList();
    }

    public async Task<PagedResult<ApprovalDto>> SearchAsync(
        ApprovalStatus? status, ApprovalType? type, int page, int pageSize, CancellationToken ct = default)
    {
        var (safePage, safeSize) = Paging.Normalise(page, pageSize);
        // Leave is sorted pending-first when no status is chosen, so its newest rows cannot be cut off early.
        var enough = status is null ? int.MaxValue : (int)Math.Min((long)safePage * safeSize, int.MaxValue);
        var team = DecidesFor;
        var rows = new List<ApprovalDto>();
        var total = 0;

        if (type is null or not (ApprovalType.Leave or ApprovalType.Regularization))
        {
            var others = (await _uow.Approvals.ListWithEmployeeAsync(status, type, ct))
                .Where(a => a.Type is not (ApprovalType.Leave or ApprovalType.Regularization) && (team is null || team.Contains(a.EmployeeId)))
                .Select(ToDto).ToList();
            rows.AddRange(others);
            total += others.Count;
        }
        if (type is null or ApprovalType.Leave)
        {
            LeaveStatus? leaveStatus = status switch
            {
                ApprovalStatus.Pending => LeaveStatus.Pending,
                ApprovalStatus.Approved => LeaveStatus.Approved,
                ApprovalStatus.Rejected => LeaveStatus.Rejected,
                _ => null,
            };
            var (leaves, count) = await _uow.LeaveRequests.SearchAsync(null, leaveStatus, 1, enough, ct, team);
            rows.AddRange(leaves.Select(ToDto));
            total += count;
        }
        if (type is null or ApprovalType.Regularization)
        {
            var (corrections, count) = await _uow.Regularizations.SearchAsync(status, 1, enough, ct, team);
            rows.AddRange(corrections.Select(ToDto));
            total += count;
        }

        // LINQ keeps the order of equal times, so every page continues exactly where the last one ended.
        var items = rows.OrderByDescending(r => r.SubmittedAtUtc).Skip((safePage - 1) * safeSize).Take(safeSize).ToList();
        return new PagedResult<ApprovalDto>(items, total, safePage, safeSize);
    }

    public async Task<ApprovalDto> CreateAsync(CreateApprovalRequest request, CancellationToken ct = default)
    {
        var employeeId = await ResolveEmployeeIdAsync(request.EmployeeId, ct);
        _ = await _uow.Employees.GetByIdAsync(employeeId, ct)
            ?? throw NotFoundException.For("Employee", employeeId);

        var isHrDirect = _currentUser.IsHrOrAdmin() && !await RoleGuard.IsOwnRequestAsync(_uow, _currentUser, employeeId, ct);
        var approval = new ApprovalRequest
        {
            EmployeeId = employeeId,
            Type = request.Type,
            Title = request.Title.Trim(),
            Details = request.Details.Trim(),
            Priority = request.Priority,
            Status = isHrDirect ? ApprovalStatus.Approved : ApprovalStatus.Pending,
            SubmittedAtUtc = DateTime.UtcNow,
            DecidedAtUtc = isHrDirect ? DateTime.UtcNow : null,
            DecidedByUserId = isHrDirect ? _currentUser.UserId : null,
            DecisionNote = isHrDirect ? "Applied directly by HR / Admin" : null,
        };

        await _uow.Approvals.AddAsync(approval, ct);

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
            IconKey = isHrDirect ? "check" : "documents",
            Title = isHrDirect ? $"{approval.Title} Recorded" : "New Approval Request",
            Message = isHrDirect
                ? $"HR recorded {approval.Title} for {empName}: {approval.Details}"
                : $"{empName} submitted {approval.Title}: {approval.Details}",
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        await _uow.SaveChangesAsync(ct);

        var loaded = await _uow.Approvals.GetWithEmployeeAsync(approval.Id, ct)
                     ?? throw NotFoundException.For("Approval request", approval.Id);
        return ToDto(loaded);
    }

    public async Task<ApprovalDto> DecideAsync(
        Guid id,
        bool approved,
        ApprovalDecisionRequest? request,
        CancellationToken ct = default)
    {
        var leave = await _uow.LeaveRequests.GetWithDetailsAsync(id, ct);
        if (leave != null)
        {
            _currentUser.EnsureCanDecideFor(leave.EmployeeId);
            if (leave.Status != LeaveStatus.Pending)
            {
                throw new ConflictException("This leave request has already been decided.");
            }

            if (approved)
            {
                await RoleGuard.EnsureNotOwnRequestAsync(_uow, _currentUser, leave.EmployeeId, ct);
                await LeaveService.EnsureCanApproveAsync(_uow, leave, ct);
            }

            leave.Status = approved ? LeaveStatus.Approved : LeaveStatus.Rejected;
            leave.DecidedAtUtc = DateTime.UtcNow;
            leave.DecidedByUserId = _currentUser.UserId;
            leave.DecisionNote = request?.Note;

            _uow.LeaveRequests.Update(leave);

            var empName = leave.Employee != null ? $"{leave.Employee.FirstName} {leave.Employee.LastName}".Trim() : "Employee";
            var empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.EmployeeId == leave.EmployeeId), ct);
            if (empUser == null && leave.Employee != null && !string.IsNullOrWhiteSpace(leave.Employee.Email))
            {
                empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.Email == leave.Employee.Email), ct);
            }

            await _uow.Notifications.AddAsync(new Notification
            {
                UserId = empUser?.Id,
                IconKey = approved ? "check" : "x",
                Title = approved ? "Leave Request Approved" : "Leave Request Rejected",
                Message = $"{leave.LeaveType?.Name ?? "Leave"} request for {empName} was {(approved ? "approved" : "rejected")}.",
                TimeLabel = "Just now",
                IsRead = false,
                CreatedAtUtc = DateTime.UtcNow,
            }, ct);

            await _uow.SaveChangesAsync(ct);
            return ToDto(leave);
        }

        var reg = await _uow.Regularizations.GetWithEmployeeAsync(id, ct);
        if (reg != null)
        {
            var decided = await _attendance.DecideRegularizationAsync(id, approved, ct, request?.Note);
            return ToDto(reg, decided.Status);
        }

        var approval = await _uow.Approvals.GetWithEmployeeAsync(id, ct)
                       ?? throw NotFoundException.For("Approval request", id);
        _currentUser.EnsureCanDecideFor(approval.EmployeeId);

        if (approval.Status != ApprovalStatus.Pending)
        {
            throw new ConflictException("This approval has already been decided.");
        }

        if (approved)
        {
            await RoleGuard.EnsureNotOwnRequestAsync(_uow, _currentUser, approval.EmployeeId, ct);
        }

        approval.Status = approved ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        approval.DecidedAtUtc = DateTime.UtcNow;
        approval.DecidedByUserId = _currentUser.UserId;
        approval.DecisionNote = request?.Note;

        _uow.Approvals.Update(approval);

        var employeeName = approval.Employee != null ? $"{approval.Employee.FirstName} {approval.Employee.LastName}".Trim() : "Employee";
        var approvalEmpUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.EmployeeId == approval.EmployeeId), ct);
        if (approvalEmpUser == null && approval.Employee != null && !string.IsNullOrWhiteSpace(approval.Employee.Email))
        {
            approvalEmpUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.Email == approval.Employee.Email), ct);
        }

        await _uow.Notifications.AddAsync(new Notification
        {
            UserId = approvalEmpUser?.Id,
            IconKey = approved ? "check" : "x",
            Title = approved ? "Approval Request Approved" : "Approval Request Rejected",
            Message = $"{approval.Title} request for {employeeName} was {(approved ? "approved" : "rejected")}.",
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        await _uow.SaveChangesAsync(ct);
        return ToDto(approval);
    }

    public async Task<int> ApproveAllAsync(CancellationToken ct = default)
    {
        var total = 0;
        var team = DecidesFor;
        var everyone = team is null;
        var ids = team ?? [];
        foreach (var approval in (await _uow.Approvals.ListPendingAsync(ct)).Where(a => a.Type != ApprovalType.Leave && (everyone || ids.Contains(a.EmployeeId))))
        {
            // The caller's own requests stay pending for someone else.
            if (await RoleGuard.IsOwnRequestAsync(_uow, _currentUser, approval.EmployeeId, ct)) continue;
            total++;
            approval.Status = ApprovalStatus.Approved;
            approval.DecidedAtUtc = DateTime.UtcNow;
            approval.DecidedByUserId = _currentUser.UserId;
            _uow.Approvals.Update(approval);

            var empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.EmployeeId == approval.EmployeeId), ct);
            var empName = approval.Employee != null ? $"{approval.Employee.FirstName} {approval.Employee.LastName}".Trim() : "Employee";
            await _uow.Notifications.AddAsync(new Notification
            {
                UserId = empUser?.Id,
                IconKey = "check",
                Title = "Approval Request Approved",
                Message = $"{approval.Title} request for {empName} was approved.",
                TimeLabel = "Just now",
                IsRead = false,
                CreatedAtUtc = DateTime.UtcNow,
            }, ct);
        }

        var pendingLeaves = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query().Where(l => l.Status == LeaveStatus.Pending && (everyone || ids.Contains(l.EmployeeId))),
            ct);
        var pendingRegs = await _uow.Regularizations.ToListAsync(
            _uow.Regularizations.Query().Where(r => r.Status == ApprovalStatus.Pending && (everyone || ids.Contains(r.EmployeeId))),
            ct);

        await _uow.SaveChangesAsync(ct);

        // Same checks as approving one by one. A request that can't be approved (it clashes with other
        // leave, or its payroll month is finalized) stays pending instead of stopping the rest.
        foreach (var id in pendingLeaves.Select(l => l.Id).Concat(pendingRegs.Select(r => r.Id)))
        {
            try
            {
                await DecideAsync(id, true, null, ct);
                total++;
            }
            catch (Exception e) when (e is ConflictException or ForbiddenException)
            {
            }
        }

        return total;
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

    private static ApprovalDto ToDto(ApprovalRequest a)
    {
        var name = a.Employee is null ? "—" : $"{a.Employee.FirstName} {a.Employee.LastName}".Trim();
        return new ApprovalDto(
            a.Id,
            a.EmployeeId,
            name,
            Formatting.Initials(name),
            a.Type.ToString(),
            a.Title,
            a.Details,
            a.SubmittedAtUtc,
            Formatting.Relative(a.SubmittedAtUtc),
            a.Priority.ToString(),
            a.Status.ToString());
    }

    private static ApprovalDto ToDto(LeaveRequest l)
    {
        var name = l.Employee is null ? "—" : $"{l.Employee.FirstName} {l.Employee.LastName}".Trim();
        var typeName = l.LeaveType?.Name ?? "Leave";
        var reason = string.IsNullOrWhiteSpace(l.Reason) ? "" : $" ({l.Reason})";
        var details = $"{l.Days:0.#} day(s){LeaveService.SessionLabel(l.HalfDaySession)} · {l.FromDate:dd/MM/yyyy} - {l.ToDate:dd/MM/yyyy}{reason}";
        return new ApprovalDto(
            l.Id,
            l.EmployeeId,
            name,
            Formatting.Initials(name),
            "Leave",
            typeName,
            details,
            l.SubmittedAtUtc,
            Formatting.Relative(l.SubmittedAtUtc),
            "Medium",
            l.Status.ToString());
    }

    private static ApprovalDto ToDto(RegularizationRequest r) => ToDto(r, null);

    private static ApprovalDto ToDto(RegularizationRequest r, string? overrideStatus)
    {
        var name = r.Employee is null ? "—" : $"{r.Employee.FirstName} {r.Employee.LastName}".Trim();
        var hours = r.DayType is "Weekend" or "Absent" ? "" : $" · {r.InTime:HH:mm} – {r.OutTime:HH:mm}";
        var details = $"{r.Date:MMM d, yyyy}{hours} · {r.Reason}";
        return new ApprovalDto(
            r.Id,
            r.EmployeeId,
            name,
            Formatting.Initials(name),
            "Regularization",
            "Attendance Regularization",
            details,
            r.SubmittedAtUtc,
            Formatting.Relative(r.SubmittedAtUtc),
            "Medium",
            overrideStatus ?? r.Status.ToString());
    }
}
