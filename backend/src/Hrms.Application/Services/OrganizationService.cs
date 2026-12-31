using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;

namespace Hrms.Application.Services;

public sealed class OrganizationService : IOrganizationService
{
    private readonly IUnitOfWork _uow;

    public OrganizationService(IUnitOfWork uow)
    {
        _uow = uow;
    }

    // ── Departments ──
    public async Task<IReadOnlyList<DepartmentDto>> GetDepartmentsAsync(CancellationToken ct = default)
    {
        return await _uow.Departments.ToListAsync(
            _uow.Departments.Query()
                .OrderBy(d => d.Name)
                .Select(d => new DepartmentDto(d.Id, d.Name, d.Code, d.Description, d.IsActive, d.Employees.Count)),
            ct);
    }

    public async Task<DepartmentDto> CreateDepartmentAsync(SaveDepartmentRequest request, CancellationToken ct = default)
    {
        var name = request.Name.Trim();
        if (await _uow.Departments.AnyAsync(_uow.Departments.Query().Where(d => d.Name == name), ct))
        {
            throw new ConflictException($"A department named '{name}' already exists.");
        }

        var department = new Department
        {
            Name = name,
            Code = request.Code.Trim().ToUpperInvariant(),
            Description = request.Description,
            IsActive = request.IsActive,
        };

        await _uow.Departments.AddAsync(department, ct);
        await _uow.SaveChangesAsync(ct);
        return new DepartmentDto(department.Id, department.Name, department.Code, department.Description, department.IsActive, 0);
    }

    public async Task<DepartmentDto> UpdateDepartmentAsync(Guid id, SaveDepartmentRequest request, CancellationToken ct = default)
    {
        var department = await _uow.Departments.GetByIdAsync(id, ct)
                         ?? throw NotFoundException.For("Department", id);

        department.Name = request.Name.Trim();
        department.Code = request.Code.Trim().ToUpperInvariant();
        department.Description = request.Description;
        department.IsActive = request.IsActive;

        _uow.Departments.Update(department);
        await _uow.SaveChangesAsync(ct);

        var count = await _uow.Employees.CountQueryAsync(
            _uow.Employees.Query().Where(e => e.DepartmentId == id),
            ct);

        return new DepartmentDto(department.Id, department.Name, department.Code, department.Description, department.IsActive, count);
    }

    public async Task DeleteDepartmentAsync(Guid id, CancellationToken ct = default)
    {
        var department = await _uow.Departments.GetByIdAsync(id, ct)
                         ?? throw NotFoundException.For("Department", id);

        if (await _uow.Employees.AnyAsync(_uow.Employees.Query().Where(e => e.DepartmentId == id), ct))
        {
            throw new ConflictException("This department still has employees assigned to it.");
        }

        // A designation belongs to its department, so it goes too. The page says so before it asks for this.
        var designations = await _uow.Designations.ToListAsync(_uow.Designations.Query().Where(d => d.DepartmentId == id), ct);
        foreach (var designation in designations)
        {
            await EnsureNobodyHasDesignationAsync(designation, ct);
        }
        _uow.Designations.RemoveRange(designations);

        _uow.Departments.Remove(department);
        await _uow.SaveChangesAsync(ct);
    }

    // ── Designations ──
    public async Task<IReadOnlyList<DesignationDto>> GetDesignationsAsync(CancellationToken ct = default)
    {
        return await _uow.Designations.ToListAsync(
            _uow.Designations.Query()
                .OrderBy(d => d.Name)
                .Select(d => new DesignationDto(
                    d.Id,
                    d.Name,
                    d.Grade,
                    d.DepartmentId,
                    d.Department != null ? d.Department.Name : null,
                    d.Description,
                    d.Employees.Count)),
            ct);
    }

    public async Task<DesignationDto> CreateDesignationAsync(SaveDesignationRequest request, CancellationToken ct = default)
    {
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ValidationException("Designation name is required.");
        }

        var duplicate = await _uow.Designations.AnyAsync(
            _uow.Designations.Query().Where(d => d.Name.ToLower() == name.ToLower() && d.DepartmentId == request.DepartmentId),
            ct);
        if (duplicate)
        {
            throw new ConflictException($"A designation named '{name}' already exists in this scope.");
        }

        var designation = new Designation
        {
            Name = name,
            Grade = request.Grade?.Trim() ?? string.Empty,
            DepartmentId = request.DepartmentId,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
        };

        await _uow.Designations.AddAsync(designation, ct);
        await _uow.SaveChangesAsync(ct);

        string? departmentName = null;
        if (designation.DepartmentId.HasValue)
        {
            var dept = await _uow.Departments.GetByIdAsync(designation.DepartmentId.Value, ct);
            departmentName = dept?.Name;
        }

        return new DesignationDto(designation.Id, designation.Name, designation.Grade, designation.DepartmentId, departmentName, designation.Description, 0);
    }

    public async Task<DesignationDto> UpdateDesignationAsync(Guid id, SaveDesignationRequest request, CancellationToken ct = default)
    {
        var designation = await _uow.Designations.GetByIdAsync(id, ct)
                          ?? throw NotFoundException.For("Designation", id);

        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ValidationException("Designation name is required.");
        }

        var duplicate = await _uow.Designations.AnyAsync(
            _uow.Designations.Query().Where(d => d.Id != id && d.Name.ToLower() == name.ToLower() && d.DepartmentId == request.DepartmentId),
            ct);
        if (duplicate)
        {
            throw new ConflictException($"A designation named '{name}' already exists in this scope.");
        }

        designation.Name = name;
        designation.Grade = request.Grade?.Trim() ?? string.Empty;
        designation.DepartmentId = request.DepartmentId;
        designation.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

        _uow.Designations.Update(designation);
        await _uow.SaveChangesAsync(ct);

        string? departmentName = null;
        if (designation.DepartmentId.HasValue)
        {
            var dept = await _uow.Departments.GetByIdAsync(designation.DepartmentId.Value, ct);
            departmentName = dept?.Name;
        }

        var count = await _uow.Employees.CountQueryAsync(
            _uow.Employees.Query().Where(e => e.DesignationId == id),
            ct);

        return new DesignationDto(designation.Id, designation.Name, designation.Grade, designation.DepartmentId, departmentName, designation.Description, count);
    }

    public async Task DeleteDesignationAsync(Guid id, CancellationToken ct = default)
    {
        var designation = await _uow.Designations.GetByIdAsync(id, ct)
                          ?? throw NotFoundException.For("Designation", id);

        await EnsureNobodyHasDesignationAsync(designation, ct);

        _uow.Designations.Remove(designation);
        await _uow.SaveChangesAsync(ct);
    }

    private async Task EnsureNobodyHasDesignationAsync(Designation designation, CancellationToken ct)
    {
        var holders = await _uow.Employees.ToListAsync(
            _uow.Employees.Query().Where(e => e.DesignationId == designation.Id).OrderBy(e => e.EmployeeCode)
                .Select(e => e.FirstName + " " + e.LastName), ct);
        if (holders.Count == 0) return;

        var names = string.Join(", ", holders.Take(3)) + (holders.Count > 3 ? $" and {holders.Count - 3} more" : string.Empty);
        throw new ConflictException(
            $"The designation {designation.Name} is still used by {names}. Give them another designation first.");
    }

    // ── Branches ──
    public async Task<IReadOnlyList<BranchDto>> GetBranchesAsync(CancellationToken ct = default)
    {
        return await _uow.Branches.ToListAsync(
            _uow.Branches.Query()
                .OrderBy(b => b.Name)
                .Select(b => new BranchDto(b.Id, b.Name, b.Location, b.ManagerName, b.EmployeeCount, b.IsActive, b.City, b.State, b.StateCode, b.Country, b.CountryCode)),
            ct);
    }

    public async Task<BranchDto> CreateBranchAsync(SaveBranchRequest request, CancellationToken ct = default)
    {
        var branch = new Branch
        {
            Name = request.Name.Trim(),
            Location = request.Location.Trim(),
            ManagerName = request.ManagerName.Trim(),
            EmployeeCount = request.EmployeeCount,
        };
        ApplyLocation(branch, request);

        await _uow.Branches.AddAsync(branch, ct);
        await _uow.SaveChangesAsync(ct);
        return ToBranchDto(branch);
    }

    public async Task<BranchDto> UpdateBranchAsync(Guid id, SaveBranchRequest request, CancellationToken ct = default)
    {
        var branch = await _uow.Branches.GetByIdAsync(id, ct)
                     ?? throw NotFoundException.For("Branch", id);

        branch.Name = request.Name.Trim();
        branch.Location = request.Location.Trim();
        branch.ManagerName = request.ManagerName.Trim();
        branch.EmployeeCount = request.EmployeeCount;
        ApplyLocation(branch, request);

        _uow.Branches.Update(branch);
        await _uow.SaveChangesAsync(ct);
        return ToBranchDto(branch);
    }

    /// <summary>A field that was not sent stays as it is; an empty one is cleared.</summary>
    private static void ApplyLocation(Branch branch, SaveBranchRequest request)
    {
        static string? Name(string? sent, string? saved) => sent is null ? saved : string.IsNullOrWhiteSpace(sent) ? null : sent.Trim();

        branch.CountryCode = LocationCodes.Resolve(request.CountryCode, request.Country ?? branch.Country, branch.Country, branch.CountryCode);
        branch.StateCode = LocationCodes.Resolve(request.StateCode, request.State ?? branch.State, branch.State, branch.StateCode);
        branch.City = Name(request.City, branch.City);
        branch.State = Name(request.State, branch.State);
        branch.Country = Name(request.Country, branch.Country);
    }

    private static BranchDto ToBranchDto(Branch b) =>
        new(b.Id, b.Name, b.Location, b.ManagerName, b.EmployeeCount, b.IsActive, b.City, b.State, b.StateCode, b.Country, b.CountryCode);

    public async Task DeleteBranchAsync(Guid id, CancellationToken ct = default)
    {
        var branch = await _uow.Branches.GetByIdAsync(id, ct)
                     ?? throw NotFoundException.For("Branch", id);

        _uow.Branches.Remove(branch);
        await _uow.SaveChangesAsync(ct);
    }

    public static Dictionary<DateOnly, Holiday> ExpandHolidayMap(
        IEnumerable<Holiday> holidays,
        DateOnly rangeStart,
        DateOnly rangeEnd)
    {
        var map = new Dictionary<DateOnly, Holiday>();
        foreach (var h in holidays)
        {
            var hEnd = h.EndDate is { } e && e >= h.Date ? e : h.Date;
            var start = h.Date > rangeStart ? h.Date : rangeStart;
            var end = hEnd < rangeEnd ? hEnd : rangeEnd;
            for (var d = start; d <= end; d = d.AddDays(1))
            {
                map.TryAdd(d, h);
            }
        }
        return map;
    }

    public static HashSet<DateOnly> ExpandHolidayDates(
        IEnumerable<Holiday> holidays,
        DateOnly rangeStart,
        DateOnly rangeEnd) =>
        ExpandHolidayMap(holidays, rangeStart, rangeEnd).Keys.ToHashSet();

    public static bool HolidayAppliesToEmployee(Holiday h, Employee? emp)
    {
        if (emp is null)
        {
            return !h.DepartmentId.HasValue && !h.BranchId.HasValue && string.IsNullOrWhiteSpace(h.Location);
        }

        if (h.DepartmentId.HasValue && emp.DepartmentId != h.DepartmentId.Value)
        {
            return false;
        }

        if (h.BranchId.HasValue && emp.BranchId != h.BranchId.Value)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(h.Location))
        {
            var loc = h.Location.Trim();
            var matchesCity = !string.IsNullOrWhiteSpace(emp.City) &&
                              string.Equals(emp.City.Trim(), loc, StringComparison.OrdinalIgnoreCase);
            var matchesBranchName = !string.IsNullOrWhiteSpace(emp.Branch?.Name) &&
                                    string.Equals(emp.Branch.Name.Trim(), loc, StringComparison.OrdinalIgnoreCase);
            if (!matchesCity && !matchesBranchName)
            {
                return false;
            }
        }

        return true;
    }

    private static HolidayDto ToHolidayDto(Holiday h) =>
        new(
            h.Id,
            h.Name,
            h.Date,
            Formatting.HolidayDayLabel(h.Date, h.EndDate),
            "Holiday",
            null,
            null,
            h.Description,
            h.Icon,
            h.EndDate,
            h.DepartmentId,
            h.Department?.Name,
            h.BranchId,
            h.Branch?.Name,
            h.Location);

    // ── Holidays ──
    public async Task<IReadOnlyList<HolidayDto>> GetHolidaysAsync(Guid? templateId = null, CancellationToken ct = default)
    {
        var list = await _uow.Holidays.ToListAsync(
            _uow.Holidays.Query().OrderBy(h => h.Date),
            ct);
        var depts = (await _uow.Departments.ListAsync(ct)).ToDictionary(d => d.Id, d => d.Name);
        var branches = (await _uow.Branches.ListAsync(ct)).ToDictionary(b => b.Id, b => b.Name);

        return list.Select(h => new HolidayDto(
            h.Id,
            h.Name,
            h.Date,
            Formatting.HolidayDayLabel(h.Date, h.EndDate),
            "Holiday",
            null,
            null,
            h.Description,
            h.Icon,
            h.EndDate,
            h.DepartmentId,
            h.DepartmentId.HasValue && depts.TryGetValue(h.DepartmentId.Value, out var dn) ? dn : null,
            h.BranchId,
            h.BranchId.HasValue && branches.TryGetValue(h.BranchId.Value, out var bn) ? bn : null,
            h.Location)).ToList();
    }

    public async Task<HolidayDto> CreateHolidayAsync(SaveHolidayRequest request, CancellationToken ct = default)
    {
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ValidationException("Holiday name is required.");
        }

        var endDate = request.EndDate ?? request.Date;
        if (endDate < request.Date)
        {
            throw new ValidationException("Holiday end date must be on or after the start date.");
        }

        Department? dept = null;
        if (request.DepartmentId.HasValue && request.DepartmentId.Value != Guid.Empty)
        {
            dept = await _uow.Departments.GetByIdAsync(request.DepartmentId.Value, ct)
                   ?? throw new ValidationException("Selected department does not exist in this company.");
        }

        Branch? branch = null;
        if (request.BranchId.HasValue && request.BranchId.Value != Guid.Empty)
        {
            branch = await _uow.Branches.GetByIdAsync(request.BranchId.Value, ct)
                     ?? throw new ValidationException("Selected location/branch does not exist in this company.");
        }

        var location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();

        var holiday = new Holiday
        {
            Name = name,
            Date = request.Date,
            EndDate = endDate > request.Date ? endDate : null,
            Type = HolidayType.National,
            HolidayTemplateId = null,
            DepartmentId = dept?.Id,
            BranchId = branch?.Id,
            Location = location,
            Description = request.Description?.Trim(),
            Icon = request.Icon ?? "calendar",
        };

        await _uow.Holidays.AddAsync(holiday, ct);
        await _uow.SaveChangesAsync(ct);

        return ToHolidayDto(holiday) with { DepartmentName = dept?.Name, BranchName = branch?.Name };
    }

    public async Task<HolidayDto> UpdateHolidayAsync(Guid id, SaveHolidayRequest request, CancellationToken ct = default)
    {
        var holiday = await _uow.Holidays.GetByIdAsync(id, ct)
                      ?? throw NotFoundException.For("Holiday", id);

        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ValidationException("Holiday name is required.");
        }

        var endDate = request.EndDate ?? request.Date;
        if (endDate < request.Date)
        {
            throw new ValidationException("Holiday end date must be on or after the start date.");
        }

        Department? dept = null;
        if (request.DepartmentId.HasValue && request.DepartmentId.Value != Guid.Empty)
        {
            dept = await _uow.Departments.GetByIdAsync(request.DepartmentId.Value, ct)
                   ?? throw new ValidationException("Selected department does not exist in this company.");
        }

        Branch? branch = null;
        if (request.BranchId.HasValue && request.BranchId.Value != Guid.Empty)
        {
            branch = await _uow.Branches.GetByIdAsync(request.BranchId.Value, ct)
                     ?? throw new ValidationException("Selected location/branch does not exist in this company.");
        }

        holiday.Name = name;
        holiday.Date = request.Date;
        holiday.EndDate = endDate > request.Date ? endDate : null;
        holiday.Type = HolidayType.National;
        holiday.HolidayTemplateId = null;
        holiday.DepartmentId = dept?.Id;
        holiday.BranchId = branch?.Id;
        holiday.Location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
        holiday.Description = request.Description?.Trim();
        if (!string.IsNullOrWhiteSpace(request.Icon)) holiday.Icon = request.Icon;

        _uow.Holidays.Update(holiday);
        await _uow.SaveChangesAsync(ct);

        return ToHolidayDto(holiday) with { DepartmentName = dept?.Name, BranchName = branch?.Name };
    }

    public async Task DeleteHolidayAsync(Guid id, CancellationToken ct = default)
    {
        var holiday = await _uow.Holidays.GetByIdAsync(id, ct)
                      ?? throw NotFoundException.For("Holiday", id);

        _uow.Holidays.Remove(holiday);
        await _uow.SaveChangesAsync(ct);
    }

    // ── Holiday Templates ──
    public async Task<IReadOnlyList<HolidayTemplateDto>> GetHolidayTemplatesAsync(CancellationToken ct = default)
    {
        return await _uow.HolidayTemplates.ToListAsync(
            _uow.HolidayTemplates.Query()
                .OrderByDescending(t => t.IsDefault)
                .ThenBy(t => t.Name)
                .Select(t => new HolidayTemplateDto(
                    t.Id,
                    t.Name,
                    t.Description,
                    t.IsDefault,
                    t.Holidays.Count,
                    t.Assignments.Count,
                    null)),
            ct);
    }

    public async Task<HolidayTemplateDto> CreateHolidayTemplateAsync(SaveHolidayTemplateRequest request, CancellationToken ct = default)
    {
        var template = new HolidayTemplate
        {
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            IsDefault = request.IsDefault,
        };

        if (request.IsDefault)
        {
            var existingDefaults = await _uow.HolidayTemplates.ToListAsync(
                _uow.HolidayTemplates.Query().Where(t => t.IsDefault),
                ct);
            foreach (var d in existingDefaults)
            {
                d.IsDefault = false;
                _uow.HolidayTemplates.Update(d);
            }
        }

        await _uow.HolidayTemplates.AddAsync(template, ct);
        await _uow.SaveChangesAsync(ct);
        return new HolidayTemplateDto(template.Id, template.Name, template.Description, template.IsDefault, 0, 0, null);
    }

    public async Task<HolidayTemplateDto> UpdateHolidayTemplateAsync(Guid id, SaveHolidayTemplateRequest request, CancellationToken ct = default)
    {
        var template = await _uow.HolidayTemplates.GetByIdAsync(id, ct)
                       ?? throw NotFoundException.For("HolidayTemplate", id);

        template.Name = request.Name.Trim();
        template.Description = request.Description?.Trim();

        if (request.IsDefault && !template.IsDefault)
        {
            var existingDefaults = await _uow.HolidayTemplates.ToListAsync(
                _uow.HolidayTemplates.Query().Where(t => t.IsDefault && t.Id != id),
                ct);
            foreach (var d in existingDefaults)
            {
                d.IsDefault = false;
                _uow.HolidayTemplates.Update(d);
            }
        }
        template.IsDefault = request.IsDefault;

        _uow.HolidayTemplates.Update(template);
        await _uow.SaveChangesAsync(ct);

        var holidayCount = await _uow.Holidays.CountQueryAsync(_uow.Holidays.Query().Where(h => h.HolidayTemplateId == id), ct);
        var assignmentCount = await _uow.HolidayTemplateAssignments.CountQueryAsync(_uow.HolidayTemplateAssignments.Query().Where(a => a.HolidayTemplateId == id), ct);

        return new HolidayTemplateDto(template.Id, template.Name, template.Description, template.IsDefault, holidayCount, assignmentCount, null);
    }

    public async Task DeleteHolidayTemplateAsync(Guid id, CancellationToken ct = default)
    {
        var template = await _uow.HolidayTemplates.GetByIdAsync(id, ct)
                       ?? throw NotFoundException.For("HolidayTemplate", id);

        _uow.HolidayTemplates.Remove(template);
        await _uow.SaveChangesAsync(ct);
    }

    // ── Holiday Template Assignments ──
    public async Task<IReadOnlyList<HolidayTemplateAssignmentDto>> GetHolidayTemplateAssignmentsAsync(CancellationToken ct = default)
    {
        return await _uow.HolidayTemplateAssignments.ToListAsync(
            _uow.HolidayTemplateAssignments.Query()
                .OrderBy(a => a.HolidayTemplate != null ? a.HolidayTemplate.Name : "")
                .Select(a => new HolidayTemplateAssignmentDto(
                    a.Id,
                    a.HolidayTemplateId,
                    a.HolidayTemplate != null ? a.HolidayTemplate.Name : string.Empty,
                    a.DepartmentId,
                    a.Department != null ? a.Department.Name : null,
                    a.BranchId,
                    a.Branch != null ? a.Branch.Name : null,
                    a.EmployeeId,
                    a.Employee != null ? (a.Employee.FirstName + " " + a.Employee.LastName) : null)),
            ct);
    }

    public async Task<HolidayTemplateAssignmentDto> CreateHolidayTemplateAssignmentAsync(SaveHolidayTemplateAssignmentRequest request, CancellationToken ct = default)
    {
        var template = await _uow.HolidayTemplates.GetByIdAsync(request.HolidayTemplateId, ct)
                       ?? throw NotFoundException.For("HolidayTemplate", request.HolidayTemplateId);

        var alreadyExists = await _uow.HolidayTemplateAssignments.AnyAsync(
            _uow.HolidayTemplateAssignments.Query().Where(a =>
                a.HolidayTemplateId == request.HolidayTemplateId &&
                a.DepartmentId == request.DepartmentId &&
                a.BranchId == request.BranchId &&
                a.EmployeeId == request.EmployeeId),
            ct);
        if (alreadyExists)
        {
            throw new ConflictException($"Holiday template '{template.Name}' is already assigned to this target.");
        }

        var assignment = new HolidayTemplateAssignment
        {
            HolidayTemplateId = request.HolidayTemplateId,
            DepartmentId = request.DepartmentId,
            BranchId = request.BranchId,
            EmployeeId = request.EmployeeId,
        };

        await _uow.HolidayTemplateAssignments.AddAsync(assignment, ct);
        await _uow.SaveChangesAsync(ct);

        string? deptName = null;
        if (request.DepartmentId.HasValue)
        {
            var dept = await _uow.Departments.GetByIdAsync(request.DepartmentId.Value, ct);
            deptName = dept?.Name;
        }

        string? branchName = null;
        if (request.BranchId.HasValue)
        {
            var branch = await _uow.Branches.GetByIdAsync(request.BranchId.Value, ct);
            branchName = branch?.Name;
        }

        string? empName = null;
        if (request.EmployeeId.HasValue)
        {
            var emp = await _uow.Employees.GetByIdAsync(request.EmployeeId.Value, ct);
            if (emp != null) empName = $"{emp.FirstName} {emp.LastName}";
        }

        return new HolidayTemplateAssignmentDto(
            assignment.Id,
            template.Id,
            template.Name,
            assignment.DepartmentId,
            deptName,
            assignment.BranchId,
            branchName,
            assignment.EmployeeId,
            empName);
    }

    public async Task DeleteHolidayTemplateAssignmentAsync(Guid id, CancellationToken ct = default)
    {
        var assignment = await _uow.HolidayTemplateAssignments.GetByIdAsync(id, ct)
                         ?? throw NotFoundException.For("HolidayTemplateAssignment", id);

        _uow.HolidayTemplateAssignments.Remove(assignment);
        await _uow.SaveChangesAsync(ct);
    }

    // ── Shifts ──
    public async Task<IReadOnlyList<ShiftDto>> GetShiftsAsync(CancellationToken ct = default)
    {
        var shifts = await _uow.Shifts.ToListAsync(
            _uow.Shifts.Query().OrderBy(s => s.Name),
            ct);
        var groups = (await _uow.PayrollGroups.ListAsync(ct)).ToDictionary(g => g.Id, g => g.Name);

        return shifts.Select(s => new ShiftDto(
            s.Id, s.Name, s.StartTime.ToString(), s.EndTime.ToString(),
            s.DailyHours, s.WorkingDays, s.MonthlyWeekOffDay, s.MonthlyWeekOffWeeks,
            s.DefaultPayrollGroupId,
            s.DefaultPayrollGroupId.HasValue && groups.TryGetValue(s.DefaultPayrollGroupId.Value, out var gn) ? gn : null,
            s.LateGraceMinutes, WeekOffRules.Of(s))).ToList();
    }

    private async Task<PayrollGroup?> ValidateDefaultPayrollGroupAsync(Guid? payrollGroupId, CancellationToken ct)
    {
        if (!payrollGroupId.HasValue || payrollGroupId.Value == Guid.Empty)
        {
            return null;
        }
        var group = await _uow.PayrollGroups.GetByIdAsync(payrollGroupId.Value, ct);
        if (group is null || !group.IsActive)
        {
            throw new ValidationException("Selected default payroll group does not exist or is inactive.");
        }
        return group;
    }

    private static (int? Day, string? Weeks) ValidateMonthlyWeekOff(int? day, string? weeks)
    {
        if (!day.HasValue && string.IsNullOrWhiteSpace(weeks))
        {
            return (null, null);
        }
        if (day.HasValue && (day.Value < 0 || day.Value > 6))
        {
            throw new ValidationException("Week-off weekday must be between 0 (Sunday) and 6 (Saturday).");
        }
        if (string.IsNullOrWhiteSpace(weeks))
        {
            return (day, null);
        }
        var parsed = new List<int>();
        foreach (var part in weeks.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, out var w) || w < 1 || w > 5)
            {
                throw new ValidationException("Monthly week-off weeks must be numbers between 1 and 5.");
            }
            if (!parsed.Contains(w)) parsed.Add(w);
        }
        parsed.Sort();
        if (!day.HasValue && parsed.Count > 0)
        {
            throw new ValidationException("Please select a weekday when configuring monthly week-off weeks.");
        }
        return (day, parsed.Count > 0 ? string.Join(",", parsed) : null);
    }

    /// <summary>What is sent is all the shift has afterwards; earlier rules never stay behind.</summary>
    private static void ApplyWeekOffRules(Shift shift, SaveShiftRequest request)
    {
        if (request.WeekOffRules is not null)
        {
            WeekOffRules.Replace(shift, request.WeekOffRules);
            return;
        }

        var (day, weeks) = ValidateMonthlyWeekOff(request.MonthlyWeekOffDay, request.MonthlyWeekOffWeeks);
        WeekOffRules.Replace(shift, day is { } d && weeks is not null ? [new WeekOffRuleDto(d, weeks.Split(',').Select(int.Parse).ToList())] : []);
    }

    public async Task<ShiftDto> CreateShiftAsync(SaveShiftRequest request, CancellationToken ct = default)
    {
        if (request.EndTime <= request.StartTime)
        {
            throw new ValidationException("The shift end time must be after the start time.");
        }

        var defaultGroup = await ValidateDefaultPayrollGroupAsync(request.DefaultPayrollGroupId, ct);

        var shift = new Shift
        {
            Name = request.Name.Trim(),
            StartTime = request.StartTime,
            EndTime = request.EndTime,
            DailyHours = request.DailyHours,
            WorkingDays = request.WorkingDays.Trim(),
            DefaultPayrollGroupId = defaultGroup?.Id,
            LateGraceMinutes = request.LateGraceMinutes ?? 15,
        };

        ApplyWeekOffRules(shift, request);
        await _uow.Shifts.AddAsync(shift, ct);
        await _uow.SaveChangesAsync(ct);
        return new ShiftDto(
            shift.Id, shift.Name, shift.StartTime.ToString(), shift.EndTime.ToString(),
            shift.DailyHours, shift.WorkingDays, shift.MonthlyWeekOffDay, shift.MonthlyWeekOffWeeks,
            defaultGroup?.Id, defaultGroup?.Name, shift.LateGraceMinutes, WeekOffRules.Of(shift));
    }

    public async Task<ShiftDto> UpdateShiftAsync(Guid id, SaveShiftRequest request, CancellationToken ct = default)
    {
        if (request.EndTime <= request.StartTime)
        {
            throw new ValidationException("The shift end time must be after the start time.");
        }

        var defaultGroup = await ValidateDefaultPayrollGroupAsync(request.DefaultPayrollGroupId, ct);

        var shift = await _uow.Shifts.GetByIdAsync(id, ct)
                    ?? throw NotFoundException.For("Shift", id);

        shift.Name = request.Name.Trim();
        shift.StartTime = request.StartTime;
        shift.EndTime = request.EndTime;
        shift.DailyHours = request.DailyHours;
        shift.WorkingDays = request.WorkingDays.Trim();
        ApplyWeekOffRules(shift, request);
        shift.DefaultPayrollGroupId = defaultGroup?.Id;
        if (request.LateGraceMinutes.HasValue)
        {
            shift.LateGraceMinutes = request.LateGraceMinutes.Value;
        }

        _uow.Shifts.Update(shift);
        await _uow.SaveChangesAsync(ct);
        return new ShiftDto(
            shift.Id, shift.Name, shift.StartTime.ToString(), shift.EndTime.ToString(),
            shift.DailyHours, shift.WorkingDays, shift.MonthlyWeekOffDay, shift.MonthlyWeekOffWeeks,
            defaultGroup?.Id, defaultGroup?.Name, shift.LateGraceMinutes, WeekOffRules.Of(shift));
    }

    public async Task DeleteShiftAsync(Guid id, CancellationToken ct = default)
    {
        var shift = await _uow.Shifts.GetByIdAsync(id, ct)
                    ?? throw NotFoundException.For("Shift", id);

        _uow.Shifts.Remove(shift);
        await _uow.SaveChangesAsync(ct);
    }
}
