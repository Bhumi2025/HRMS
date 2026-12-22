using Hrms.Application.Abstractions.Notifications;
using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;

namespace Hrms.Application.Services;

public sealed class PayrollService : IPayrollService
{
    private readonly IUnitOfWork _uow;
    private readonly IEmailSender? _emailSender;
    private readonly ITenantContext? _tenantContext;

    public PayrollService(
        IUnitOfWork uow,
        IEmailSender? emailSender = null,
        ITenantContext? tenantContext = null)
    {
        _uow = uow;
        _emailSender = emailSender;
        _tenantContext = tenantContext;
    }

    public async Task<PayrollSummaryDto> GetSummaryAsync(CancellationToken ct = default)
    {
        var payslips = _uow.Payslips.Query();

        var totals = await _uow.Payslips.FirstOrDefaultAsync(
            payslips.GroupBy(_ => 1).Select(g => new
            {
                Basic = g.Sum(p => p.BasicSalary),
                Allowances = g.Sum(p => p.Allowances),
                Deductions = g.Sum(p => p.Deductions),
                Net = g.Sum(p => p.NetPay),
            }),
            ct);

        var employees = await _uow.Payslips.CountQueryAsync(payslips.Select(p => p.EmployeeId).Distinct(), ct);
        var basic = totals?.Basic ?? 0m;
        var allowances = totals?.Allowances ?? 0m;
        var deductions = totals?.Deductions ?? 0m;
        var net = totals?.Net ?? 0m;
        var gross = basic + allowances;

        return new PayrollSummaryDto(
            gross,
            allowances,
            deductions,
            net,
            employees,
            basic);
    }

    public async Task<IReadOnlyList<PayrollRunDto>> GetRunsAsync(CancellationToken ct = default)
    {
        var runs = await _uow.PayrollRuns.ToListAsync(
            _uow.PayrollRuns.Query()
                .OrderByDescending(r => r.Year)
                .ThenByDescending(r => r.Month),
            ct);

        return runs.Select(ToRunDto).ToList();
    }

    public async Task<IReadOnlyList<PayslipDto>> GetPayslipsForRunAsync(Guid runId, CancellationToken ct = default)
    {
        var payslips = await _uow.Payslips.ListForRunAsync(runId, ct);
        if (payslips.Count == 0) return Array.Empty<PayslipDto>();

        var first = payslips[0];
        var daysInMonth = DateTime.DaysInMonth(first.Year, first.Month);
        var start = new DateOnly(first.Year, first.Month, 1);
        var end = new DateOnly(first.Year, first.Month, daysInMonth);

        var leaveTypes = await _uow.LeaveTypes.ListAsync(ct);
        var leaveTypeMap = leaveTypes.ToDictionary(lt => lt.Id, lt => lt.IsPaid);
        var approvedLeaves = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query()
                .Where(l => l.Status == LeaveStatus.Approved && l.FromDate <= end && l.ToDate >= start),
            ct);

        return payslips.Select(p =>
        {
            var empLeaves = approvedLeaves.Where(l => l.EmployeeId == p.EmployeeId).ToList();
            var realUnpaid = 0;
            var realPaid = 0;
            foreach (var l in empLeaves)
            {
                var isUnpaid = (leaveTypeMap.TryGetValue(l.LeaveTypeId, out var isPaid) && !isPaid) ||
                               (l.Reason != null && l.Reason.Contains("unpaid", StringComparison.OrdinalIgnoreCase));
                var from = l.FromDate > start ? l.FromDate : start;
                var to = l.ToDate < end ? l.ToDate : end;
                var overlap = (to.DayNumber - from.DayNumber) + 1;
                if (overlap > 0)
                {
                    if (isUnpaid) realUnpaid += overlap;
                    else realPaid += overlap;
                }
            }
            return ToPayslipDto(p, realUnpaid, realPaid);
        }).ToList();
    }

    public async Task<IReadOnlyList<PayslipDto>> GetPayslipsForEmployeeAsync(Guid employeeId, CancellationToken ct = default)
    {
        var payslips = await _uow.Payslips.ListForEmployeeAsync(employeeId, ct);
        return payslips
            .Where(p => p.Status == PayrollStatus.Processed)
            .OrderByDescending(p => p.Year)
            .ThenByDescending(p => p.Month)
            .Select(p => ToPayslipDto(p))
            .ToList();
    }

    public async Task<PayrollPreflightCheckDto> PreflightCheckAsync(int month, int year, CancellationToken ct = default)
    {
        var daysInMonth = DateTime.DaysInMonth(year, month);
        var start = new DateOnly(year, month, 1);
        var end = new DateOnly(year, month, daysInMonth);

        // 1. Find unresolved pending leaves that intersect with this payroll cycle
        var pendingLeaves = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query()
                .Where(l => l.Status == LeaveStatus.Pending && l.FromDate <= end && l.ToDate >= start),
            ct);

        var allEmployees = await _uow.Employees.ListWithDepartmentAsync(ct);
        var activeEmployees = allEmployees
            .Where(e => e.Status != EmploymentStatus.Terminated && e.Status != EmploymentStatus.Resigned)
            .ToList();

        // 2. Check for active employees missing compulsory bank details (Bank A/c No. & IFSC Code)
        var missingBankEmps = activeEmployees
            .Where(e =>
                (string.IsNullOrWhiteSpace(e.AccountNumber) || string.IsNullOrWhiteSpace(e.IfscCode)) &&
                !e.Banks.Any(b => !string.IsNullOrWhiteSpace(b.AccountNumber) && !string.IsNullOrWhiteSpace(b.IfscOrSwiftCode)))
            .Select(e => $"{e.FullName} ({e.EmployeeCode})")
            .ToList();

        var pendingNames = new List<string>();
        if (pendingLeaves.Count > 0)
        {
            var empIds = pendingLeaves.Select(l => l.EmployeeId).Distinct().ToHashSet();
            pendingNames = allEmployees
                .Where(e => empIds.Contains(e.Id))
                .Select(e => $"{e.FirstName} {e.LastName}".Trim())
                .ToList();
        }

        var canRun = pendingLeaves.Count == 0 && missingBankEmps.Count == 0;
        var messages = new List<string>();
        if (pendingLeaves.Count > 0)
        {
            messages.Add($"{pendingLeaves.Count} pending leave approval(s) requiring HR resolution.");
        }
        if (missingBankEmps.Count > 0)
        {
            messages.Add($"{missingBankEmps.Count} active employee(s) missing compulsory bank details (Bank A/c No. & IFSC Code).");
        }

        var message = canRun
            ? "All pre-flight checks passed: 0 pending leaves, all active employees have verified bank details."
            : $"Pre-flight audit failed: {string.Join(" ", messages)}";

        return new PayrollPreflightCheckDto(
            canRun,
            pendingLeaves.Count,
            message,
            pendingNames,
            missingBankEmps.Count,
            missingBankEmps);
    }

    private sealed record PayrollCycleContext(
        IReadOnlyList<Employee> ActiveEmployees,
        CompanySettings? Settings,
        TimeZoneInfo TimeZone,
        DateOnly LocalToday,
        decimal MonthlyWorkingDays,
        int HolidayCount,
        DateOnly Start,
        DateOnly End,
        Dictionary<Guid, PayrollGroup> GroupMap,
        Dictionary<Guid, bool> LeaveTypeMap,
        IReadOnlyList<LeaveRequest> ApprovedLeaves);

    private async Task<PayrollCycleContext> BuildCycleContextAsync(int month, int year, CancellationToken ct)
    {
        if (month < 1 || month > 12) throw new ValidationException("Month must be between 1 and 12.");
        if (year < 2000 || year > 2100) throw new ValidationException("Year must be between 2000 and 2100.");

        var employees = await _uow.Employees.ListWithDepartmentAsync(ct);
        var active = employees
            .Where(e => e.Status != EmploymentStatus.Terminated && e.Status != EmploymentStatus.Resigned)
            .ToList();

        var daysInMonth = DateTime.DaysInMonth(year, month);
        var start = new DateOnly(year, month, 1);
        var end = new DateOnly(year, month, daysInMonth);

        var companySettings = (await _uow.CompanySettings.ListAsync(ct)).FirstOrDefault();
        var tz = Formatting.ResolveTimeZone(companySettings?.TimeZone);
        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz));

        var workingDaysPerWeek = companySettings?.WorkingDaysPerWeek ?? 5.0m;
        if (workingDaysPerWeek < 1.0m || workingDaysPerWeek > 7.0m) workingDaysPerWeek = 5.0m;

        var holidays = await _uow.Holidays.ToListAsync(
            _uow.Holidays.Query().Where(h => h.Date <= end && (h.EndDate ?? h.Date) >= start),
            ct);
        var holidayDates = OrganizationService.ExpandHolidayDates(holidays, start, end);

        decimal monthlyWorkingDays = 0m;
        for (var day = 1; day <= daysInMonth; day++)
        {
            var curDate = new DateOnly(year, month, day);
            if (holidayDates.Contains(curDate)) continue;

            var dt = new DateTime(year, month, day);
            if (dt.DayOfWeek >= DayOfWeek.Monday && dt.DayOfWeek <= DayOfWeek.Friday)
            {
                monthlyWorkingDays += 1.0m;
            }
            else if (dt.DayOfWeek == DayOfWeek.Saturday)
            {
                if (workingDaysPerWeek >= 6.0m) monthlyWorkingDays += 1.0m;
                else if (workingDaysPerWeek >= 5.5m) monthlyWorkingDays += 0.5m;
            }
            else if (dt.DayOfWeek == DayOfWeek.Sunday && workingDaysPerWeek >= 7.0m)
            {
                monthlyWorkingDays += 1.0m;
            }
        }
        if (monthlyWorkingDays <= 0m) monthlyWorkingDays = 22m;

        var groups = await _uow.PayrollGroups.ListAsync(ct);
        var groupMap = groups.ToDictionary(g => g.Id);

        var leaveTypes = await _uow.LeaveTypes.ListAsync(ct);
        var leaveTypeMap = leaveTypes.ToDictionary(lt => lt.Id, lt => lt.IsPaid);

        var approvedLeaves = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query()
                .Where(l => l.Status == LeaveStatus.Approved && l.FromDate <= end && l.ToDate >= start),
            ct);

        return new PayrollCycleContext(
            active,
            companySettings,
            tz,
            localToday,
            monthlyWorkingDays,
            holidayDates.Count,
            start,
            end,
            groupMap,
            leaveTypeMap,
            approvedLeaves);
    }

    private async Task<(bool CanRun, string? BlockReason, bool IsTooRecent, bool IsDuplicate)> CheckPeriodEligibilityAsync(
        int year,
        int month,
        DateOnly localToday,
        CancellationToken ct)
    {
        var requestedStart = new DateOnly(year, month, 1);
        var currentMonthStart = new DateOnly(localToday.Year, localToday.Month, 1);

        if (requestedStart >= currentMonthStart)
        {
            return (
                false,
                $"Payroll for {Formatting.MonthYear(month, year)} cannot be finalized yet. Payroll for a month can only be processed from the next month onwards.",
                true,
                false);
        }

        if (await _uow.PayrollRuns.GetByPeriodAsync(year, month, ct) is { } existing && existing.Status != PayrollStatus.Draft)
        {
            return (
                false,
                $"Payroll for {Formatting.MonthYear(month, year)} has already been processed (status: {existing.Status}). Reopen or delete the existing run if you need to re-run it.",
                false,
                true);
        }

        return (true, null, false, false);
    }

    private static (int PaidDays, int UnpaidDays) ComputeEmployeeLeaves(
        Guid employeeId,
        DateOnly start,
        DateOnly end,
        Dictionary<Guid, bool> leaveTypeMap,
        IReadOnlyList<LeaveRequest> approvedLeaves)
    {
        int paidDays = 0, unpaidDays = 0;
        foreach (var l in approvedLeaves.Where(x => x.EmployeeId == employeeId))
        {
            var from = l.FromDate > start ? l.FromDate : start;
            var to = l.ToDate < end ? l.ToDate : end;
            var overlap = (to.DayNumber - from.DayNumber) + 1;
            if (overlap <= 0) continue;

            var isUnpaid = (leaveTypeMap.TryGetValue(l.LeaveTypeId, out var isPaid) && !isPaid) ||
                           (l.Reason != null && l.Reason.Contains("unpaid", StringComparison.OrdinalIgnoreCase));
            if (isUnpaid) unpaidDays += overlap;
            else paidDays += overlap;
        }
        return (paidDays, unpaidDays);
    }

    private static (decimal UnpaidDeduction, decimal GroupReductionAmount, decimal TotalDeductions, decimal NetSalary) ComputePayAmounts(
        decimal basicSalary,
        decimal monthlyWorkingDays,
        int unpaidDays,
        decimal reductionPercent,
        decimal bonus,
        decimal extraDeductions,
        string deductionType = "Percentage",
        decimal deductionAmount = 0m,
        string percentageBase = "Gross",
        decimal allowances = 0m)
    {
        var safeBasic = Math.Max(0m, basicSalary);
        var safeAllowances = Math.Max(0m, allowances);
        var safePct = Math.Clamp(reductionPercent, 0m, 100m);
        var safeBonus = Math.Max(0m, bonus);
        var safeExtra = Math.Max(0m, extraDeductions);

        var dailyRate = monthlyWorkingDays > 0m ? (safeBasic / monthlyWorkingDays) : 0m;
        var unpaidDeduction = Math.Round(unpaidDays * dailyRate, 2);
        var salaryAfterUnpaid = Math.Max(0m, safeBasic - unpaidDeduction);

        decimal groupReductionAmount;
        if (string.Equals(deductionType, "Amount", StringComparison.OrdinalIgnoreCase))
        {
            groupReductionAmount = Math.Max(0m, Math.Round(deductionAmount, 2));
        }
        else
        {
            var pctBaseAmount = string.Equals(percentageBase, "Basic", StringComparison.OrdinalIgnoreCase)
                ? salaryAfterUnpaid
                : Math.Max(0m, salaryAfterUnpaid + safeAllowances);
            groupReductionAmount = Math.Round(pctBaseAmount * (safePct / 100m), 2);
        }

        var totalDeductions = Math.Round(unpaidDeduction + groupReductionAmount + safeExtra, 2);
        var netSalary = Math.Max(0m, Math.Round(safeBasic + safeAllowances + safeBonus - totalDeductions, 2));

        return (unpaidDeduction, groupReductionAmount, totalDeductions, netSalary);
    }

    private static List<string> FindMissingBankDetails(IEnumerable<Employee> employees) =>
        employees
            .Where(e =>
                (string.IsNullOrWhiteSpace(e.AccountNumber) || string.IsNullOrWhiteSpace(e.IfscCode)) &&
                !e.Banks.Any(b => !string.IsNullOrWhiteSpace(b.AccountNumber) && !string.IsNullOrWhiteSpace(b.IfscOrSwiftCode)))
            .Select(e => $"{e.FullName} ({e.EmployeeCode})")
            .ToList();

    public async Task<PayrollRunPreviewDto> GetRunPreviewAsync(
        int month,
        int year,
        decimal defaultReductionPercent = 0,
        CancellationToken ct = default)
    {
        if (defaultReductionPercent < 0m || defaultReductionPercent > 100m)
        {
            throw new ValidationException("Salary reduction percentage must be between 0 and 100.");
        }

        var ctx = await BuildCycleContextAsync(month, year, ct);
        var (canRun, blockReason, _, _) = await CheckPeriodEligibilityAsync(year, month, ctx.LocalToday, ct);

        if (ctx.ActiveEmployees.Count == 0 && canRun)
        {
            canRun = false;
            blockReason = "There are no active employees to run payroll for.";
        }
        else if (canRun)
        {
            var missingBank = FindMissingBankDetails(ctx.ActiveEmployees);
            if (missingBank.Count > 0)
            {
                canRun = false;
                blockReason = $"Missing compulsory bank details (Bank A/c No. & IFSC) for: {string.Join(", ", missingBank)}.";
            }
        }

        var roundedWorkingDays = (int)Math.Round(ctx.MonthlyWorkingDays);
        var rows = new List<PayrollRunPreviewRowDto>(ctx.ActiveEmployees.Count);

        foreach (var emp in ctx.ActiveEmployees)
        {
            var grp = emp.PayrollGroup ?? (emp.PayrollGroupId.HasValue && ctx.GroupMap.TryGetValue(emp.PayrollGroupId.Value, out var g) ? g : null);
            var ruleActive = grp is { IsActive: true } && (!grp.EffectiveFrom.HasValue || grp.EffectiveFrom.Value <= ctx.End);
            var effectivePct = ruleActive && !string.Equals(grp!.DeductionType, "Amount", StringComparison.OrdinalIgnoreCase)
                ? grp.DeductionPercent
                : (ruleActive ? 0m : defaultReductionPercent);
            var dedType = ruleActive ? grp!.DeductionType : "Percentage";
            var dedAmt = ruleActive ? grp!.DeductionAmount : 0m;
            var pctBase = ruleActive ? grp!.PercentageBase : "Gross";
            var empAllowances = emp.HousingAllowance + emp.TransportAllowance + emp.MobileAllowance + emp.OtherAllowances;
            var (paidDays, unpaidDays) = ComputeEmployeeLeaves(emp.Id, ctx.Start, ctx.End, ctx.LeaveTypeMap, ctx.ApprovedLeaves);

            var (unpaidDed, grpRedAmt, totalDed, netSal) = ComputePayAmounts(
                emp.BasicSalary,
                ctx.MonthlyWorkingDays,
                unpaidDays,
                effectivePct,
                0m,
                0m,
                dedType,
                dedAmt,
                pctBase,
                empAllowances);

            var jobTitle = !string.IsNullOrWhiteSpace(emp.Designation?.Name) ? emp.Designation.Name : emp.JobTitle;

            rows.Add(new PayrollRunPreviewRowDto(
                emp.Id,
                emp.EmployeeCode,
                emp.FullName,
                string.IsNullOrWhiteSpace(jobTitle) ? "Employee" : jobTitle,
                emp.Department?.Name ?? "—",
                grp is { IsActive: true } ? grp.Name : null,
                emp.BasicSalary,
                effectivePct,
                roundedWorkingDays,
                paidDays,
                unpaidDays,
                unpaidDed,
                grpRedAmt,
                0m,
                0m,
                totalDed,
                netSal));
        }

        return new PayrollRunPreviewDto(
            month,
            year,
            canRun,
            blockReason,
            roundedWorkingDays,
            ctx.HolidayCount,
            defaultReductionPercent,
            rows);
    }

    public async Task<PayrollRunDto> RunPayrollAsync(RunPayrollRequest request, CancellationToken ct = default)
    {
        var defaultReductionPct = request.ReductionPercent ?? 0m;
        if (defaultReductionPct < 0m || defaultReductionPct > 100m)
        {
            throw new ValidationException("Salary reduction percentage must be between 0 and 100.");
        }

        var ctx = await BuildCycleContextAsync(request.Month, request.Year, ct);
        var (canRun, blockReason, isTooRecent, isDuplicate) =
            await CheckPeriodEligibilityAsync(request.Year, request.Month, ctx.LocalToday, ct);

        if (!canRun)
        {
            if (isDuplicate) throw new ConflictException(blockReason!);
            throw new ValidationException(blockReason!);
        }

        if (ctx.ActiveEmployees.Count == 0)
        {
            throw new ValidationException("There are no employees to run payroll for.");
        }

        var missingBankDetails = FindMissingBankDetails(ctx.ActiveEmployees);
        if (missingBankDetails.Count > 0)
        {
            throw new ValidationException(
                $"Cannot process payroll. Bank details (Bank A/c No. and IFSC Code) are compulsory and missing for {missingBankDetails.Count} active employee(s): {string.Join(", ", missingBankDetails)}. Please fill these missing bank details before running payroll.");
        }

        var overrideMap = new Dictionary<Guid, RunPayrollEmployeeOverrideRequest>();
        if (request.Overrides is not null)
        {
            foreach (var ov in request.Overrides)
            {
                if (ov.BasicSalary < 0m) throw new ValidationException("Base salary cannot be negative.");
                if (ov.ReductionPercent < 0m || ov.ReductionPercent > 100m) throw new ValidationException("Reduction percentage must be between 0 and 100.");
                if (ov.Bonus < 0m) throw new ValidationException("Bonus cannot be negative.");
                if (ov.ExtraDeductions < 0m) throw new ValidationException("Additional deductions cannot be negative.");
                overrideMap[ov.EmployeeId] = ov;
            }
        }

        var effectivePayDate = request.PayDate ?? ctx.LocalToday;
        var run = new PayrollRun
        {
            Month = request.Month,
            Year = request.Year,
            PayDate = effectivePayDate,
            PaymentMethod = request.PaymentMethod,
            Status = PayrollStatus.Processed,
            EmployeeCount = ctx.ActiveEmployees.Count,
            ProcessedAtUtc = DateTime.UtcNow,
            ReductionPercent = defaultReductionPct,
        };

        var payslips = new List<Payslip>(ctx.ActiveEmployees.Count);

        foreach (var employee in ctx.ActiveEmployees)
        {
            var grp = employee.PayrollGroup ?? (employee.PayrollGroupId.HasValue && ctx.GroupMap.TryGetValue(employee.PayrollGroupId.Value, out var g) ? g : null);
            var ruleActive = grp is { IsActive: true } && (!grp.EffectiveFrom.HasValue || grp.EffectiveFrom.Value <= ctx.End);
            var (_, unpaidDays) = ComputeEmployeeLeaves(employee.Id, ctx.Start, ctx.End, ctx.LeaveTypeMap, ctx.ApprovedLeaves);

            var hasOverride = overrideMap.TryGetValue(employee.Id, out var ov);
            var basic = hasOverride ? ov!.BasicSalary : employee.BasicSalary;
            var empAllowances = employee.HousingAllowance + employee.TransportAllowance + employee.MobileAllowance + employee.OtherAllowances;
            var reductionPct = hasOverride
                ? ov!.ReductionPercent
                : (ruleActive && !string.Equals(grp!.DeductionType, "Amount", StringComparison.OrdinalIgnoreCase)
                    ? grp.DeductionPercent
                    : (ruleActive ? 0m : defaultReductionPct));
            var dedType = hasOverride ? "Percentage" : (ruleActive ? grp!.DeductionType : "Percentage");
            var dedAmt = hasOverride ? 0m : (ruleActive ? grp!.DeductionAmount : 0m);
            var pctBase = ruleActive ? grp!.PercentageBase : "Gross";
            var bonus = hasOverride ? ov!.Bonus : 0m;
            var extraDeductions = hasOverride ? ov!.ExtraDeductions : 0m;

            var (_, _, totalDeductions, net) = ComputePayAmounts(
                basic,
                ctx.MonthlyWorkingDays,
                unpaidDays,
                reductionPct,
                bonus,
                extraDeductions,
                dedType,
                dedAmt,
                pctBase,
                empAllowances);

            payslips.Add(new Payslip
            {
                PayrollRunId = run.Id,
                EmployeeId = employee.Id,
                Month = request.Month,
                Year = request.Year,
                BasicSalary = basic,
                Allowances = bonus,
                Deductions = totalDeductions,
                NetPay = net,
                WorkingDays = (int)Math.Round(ctx.MonthlyWorkingDays),
                Status = PayrollStatus.Processed,
                PayDate = effectivePayDate,
                ReductionPercent = reductionPct,
            });
        }

        run.TotalGross = payslips.Sum(p => p.BasicSalary);
        run.TotalAllowances = payslips.Sum(p => p.Allowances);
        run.TotalDeductions = payslips.Sum(p => p.Deductions);
        run.TotalNet = payslips.Sum(p => p.NetPay);

        await _uow.PayrollRuns.AddAsync(run, ct);
        await _uow.Payslips.AddRangeAsync(payslips, ct);

        // HR Broadcast Notification & Employee Notifications
        var monthDate = new DateTime(request.Year, request.Month, 1);
        var currencySymbol = Formatting.CurrencySymbol(ctx.Settings?.PayrollCurrency);
        await _uow.Notifications.AddAsync(new Notification
        {
            IconKey = "card",
            Title = $"Payroll Finalized — {monthDate:MMMM yyyy}",
            Message = $"Payroll for {monthDate:MMMM yyyy} has been finalized for {payslips.Count} employee(s). Total Net Payable: {currencySymbol}{run.TotalNet:N2}.",
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        var employeeIds = payslips.Select(p => p.EmployeeId).Distinct().ToList();
        var empEmails = ctx.ActiveEmployees
            .Where(e => !string.IsNullOrWhiteSpace(e.Email))
            .Select(e => e.Email.Trim().ToLowerInvariant())
            .ToHashSet();

        var empUsers = await _uow.Users.ToListAsync(
            _uow.Users.Query().Where(u =>
                (u.EmployeeId.HasValue && employeeIds.Contains(u.EmployeeId.Value)) ||
                empEmails.Contains(u.Email.ToLower())),
            ct);

        foreach (var p in payslips)
        {
            var emp = ctx.ActiveEmployees.FirstOrDefault(e => e.Id == p.EmployeeId);
            var u = empUsers.FirstOrDefault(usr => usr.EmployeeId == p.EmployeeId)
                    ?? (emp != null && !string.IsNullOrWhiteSpace(emp.Email)
                        ? empUsers.FirstOrDefault(usr => string.Equals(usr.Email, emp.Email, StringComparison.OrdinalIgnoreCase))
                        : null);
            var empName = emp != null ? $"{emp.FirstName} {emp.LastName}".Trim() : "Employee";
            await _uow.Notifications.AddAsync(new Notification
            {
                UserId = u?.Id,
                IconKey = "card",
                Title = $"Payslip Finalized — {monthDate:MMMM yyyy}",
                Message = $"Your payslip for {monthDate:MMMM yyyy} is ready ({empName}). Net Pay: {currencySymbol}{p.NetPay:N2}.",
                TimeLabel = "Just now",
                IsRead = false,
                CreatedAtUtc = DateTime.UtcNow,
            }, ct);
        }

        await _uow.SaveChangesAsync(ct);

        return ToRunDto(run);
    }

    public async Task<PayrollRunDto> ReopenRunAsync(Guid runId, string reason, string? actorEmail = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationException("A mandatory reason is required to reopen a finalized payroll run.");
        }

        var run = await _uow.PayrollRuns.GetByIdAsync(runId, ct)
                  ?? throw NotFoundException.For("PayrollRun", runId);

        if (run.Status != PayrollStatus.Processed)
        {
            throw new ConflictException("Only finalized (Processed) payroll runs can be reopened.");
        }

        var actor = string.IsNullOrWhiteSpace(actorEmail) ? "Admin" : actorEmail.Trim();
        var auditEntry = $"[Reopened by {actor} on {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC] Reason: {reason.Trim()}";

        run.Status = PayrollStatus.Draft;
        run.ReopenAuditLog = string.IsNullOrWhiteSpace(run.ReopenAuditLog)
            ? auditEntry
            : $"{run.ReopenAuditLog}\n{auditEntry}";
        _uow.PayrollRuns.Update(run);

        var runPayslips = await _uow.Payslips.ListForRunAsync(runId, ct);
        foreach (var ps in runPayslips)
        {
            ps.Status = PayrollStatus.Draft;
            _uow.Payslips.Update(ps);
        }

        await _uow.Notifications.AddAsync(new Notification
        {
            UserId = null,
            IconKey = "alert",
            Title = $"Payroll Reopened — {Formatting.MonthYear(run.Month, run.Year)}",
            Message = $"Payroll for {Formatting.MonthYear(run.Month, run.Year)} was reopened by {actor}. Reason: {reason.Trim()}",
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        await _uow.SaveChangesAsync(ct);
        return ToRunDto(run);
    }

    public async Task<SendPayslipsResultDto> SendPayslipsAsync(SendPayslipsRequest request, CancellationToken ct = default)
    {
        if (request.EmployeeIds == null || request.EmployeeIds.Count == 0)
        {
            throw new ValidationException("No employees selected for payslip distribution.");
        }

        var companyName = _tenantContext?.Tenant?.Name ?? "HRNexus Corp";
        var monthName = new DateTime(request.Year, request.Month, 1).ToString("MMMM yyyy");
        var daysInMonth = DateTime.DaysInMonth(request.Year, request.Month);
        var periodLabel = $"01-{new DateTime(request.Year, request.Month, 1):MMM-yyyy} to {daysInMonth:D2}-{new DateTime(request.Year, request.Month, 1):MMM-yyyy}";

        int sentCount = 0;

        foreach (var empId in request.EmployeeIds)
        {
            var employee = await _uow.Employees.GetWithDetailsAsync(empId, ct);
            if (employee == null) continue;

            var payslip = await _uow.Payslips.FirstOrDefaultAsync(
                _uow.Payslips.Query().Where(p => p.EmployeeId == empId && p.Month == request.Month && p.Year == request.Year),
                ct);

            var basic = payslip?.BasicSalary ?? employee.BasicSalary;
            var allowances = payslip?.Allowances ?? 0m;
            var deductions = payslip?.Deductions ?? 0m;
            var netPay = payslip?.NetPay ?? Math.Max(0m, basic + allowances - deductions);
            var workingDays = payslip?.WorkingDays > 0 ? payslip.WorkingDays : daysInMonth;
            var dailyRate = workingDays > 0 ? (basic / workingDays) : 0m;
            var unpaidDays = dailyRate > 0 ? (int)Math.Round(deductions / dailyRate) : 0;
            var payableDays = Math.Max(0, workingDays - unpaidDays);
            var unpaidDeduction = deductions;
            var deptName = employee.Department?.Name ?? "General";
            var bankName = employee.BankName ?? "—";
            var accountNum = employee.AccountNumber ?? "—";

            // In-app notification for the employee
            var empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.EmployeeId == employee.Id), ct);
            if (empUser == null && !string.IsNullOrWhiteSpace(employee.Email))
            {
                empUser = await _uow.Users.FirstOrDefaultAsync(_uow.Users.Query().Where(u => u.Email == employee.Email), ct);
            }

            var empName = $"{employee.FirstName} {employee.LastName}".Trim();
            await _uow.Notifications.AddAsync(new Notification
            {
                UserId = empUser?.Id,
                IconKey = "card",
                Title = "Payslip Dispatched",
                Message = $"Your payslip for {monthName} has been dispatched to {empName}. Net Pay: ₹{netPay:N2}.",
                TimeLabel = "Just now",
                IsRead = false,
                CreatedAtUtc = DateTime.UtcNow,
            }, ct);

            var html = $@"
<!DOCTYPE html>
<html>
<head>
<meta charset='utf-8'/>
<style>
  body {{ font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; color: #1e293b; background: #f8fafc; margin: 0; padding: 20px; }}
  .box {{ max-width: 650px; margin: 0 auto; background: #ffffff; border-radius: 8px; border: 1px solid #e2e8f0; overflow: hidden; }}
  .header {{ padding: 24px; border-bottom: 2px solid #e2e8f0; display: flex; justify-content: space-between; align-items: flex-start; }}
  .company-title {{ font-size: 20px; font-weight: 800; color: #0f172a; margin-bottom: 4px; }}
  .sub {{ font-size: 12px; color: #64748b; line-height: 1.4; }}
  .period {{ font-size: 13px; font-weight: 700; color: #2563eb; text-align: right; }}
  .section-title {{ font-size: 13px; font-weight: 700; color: #0f172a; margin: 16px 24px 8px; border-bottom: 1px solid #e2e8f0; padding-bottom: 4px; }}
  .details-grid {{ display: grid; grid-template-columns: 1fr 1fr; gap: 8px 16px; padding: 0 24px 16px; font-size: 12px; }}
  .details-row {{ display: flex; justify-content: space-between; }}
  .lbl {{ color: #64748b; }}
  .val {{ font-weight: 600; color: #0f172a; }}
  table.payslip-tbl {{ width: 100%; border-collapse: collapse; font-size: 12px; }}
  table.payslip-tbl th {{ background: #f1f5f9; text-align: left; padding: 8px 12px; font-weight: 700; color: #475569; border-top: 1px solid #e2e8f0; border-bottom: 1px solid #e2e8f0; }}
  table.payslip-tbl td {{ padding: 8px 12px; border-bottom: 1px solid #f1f5f9; }}
  .net-banner {{ margin: 20px 24px; background: #ecfdf5; border: 1.5px solid #a7f3d0; border-radius: 8px; padding: 14px 18px; }}
  .net-val {{ font-size: 22px; font-weight: 800; color: #059669; }}
  .footer {{ text-align: center; font-size: 11px; color: #94a3b8; padding: 16px; border-top: 1px solid #f1f5f9; }}
</style>
</head>
<body>
<div class='box'>
  <div class='header'>
    <div>
      <div class='company-title'>{companyName}</div>
      <div class='sub'>Enterprise HRMS & Payroll Service</div>
    </div>
    <div style='text-align: right;'>
      <div class='period'>Payslip from {periodLabel}</div>
    </div>
  </div>

  <div class='section-title'>Employee Details</div>
  <div class='details-grid'>
    <div class='details-row'><span class='lbl'>Employee Name:</span> <span class='val'>{employee.FirstName} {employee.LastName}</span></div>
    <div class='details-row'><span class='lbl'>Code:</span> <span class='val'>{employee.EmployeeCode}</span></div>
    <div class='details-row'><span class='lbl'>Designation:</span> <span class='val'>{employee.JobTitle}</span></div>
    <div class='details-row'><span class='lbl'>Department:</span> <span class='val'>{deptName}</span></div>
    <div class='details-row'><span class='lbl'>Date of Joining:</span> <span class='val'>{employee.JoinDate:dd-MMM-yyyy}</span></div>
    <div class='details-row'><span class='lbl'>Bank Name:</span> <span class='val'>{bankName}</span></div>
    <div class='details-row'><span class='lbl'>Account Number:</span> <span class='val'>{accountNum}</span></div>
    <div class='details-row'><span class='lbl'>Work Location:</span> <span class='val'>{companyName}</span></div>
  </div>

  <table class='payslip-tbl'>
    <thead>
      <tr>
        <th style='width: 35%;'>Earnings</th>
        <th style='width: 15%; text-align: right;'>Amount</th>
        <th style='width: 35%;'>Deductions</th>
        <th style='width: 15%; text-align: right;'>Amount</th>
      </tr>
    </thead>
    <tbody>
      <tr>
        <td>Basic Salary</td>
        <td style='text-align: right; font-weight: 600;'>{basic:N2}</td>
        <td>Unpaid Leave (LOP) Deduction</td>
        <td style='text-align: right; font-weight: 600; color: #dc2626;'>{unpaidDeduction:N2}</td>
      </tr>
      {(allowances > 0 ? $@"<tr><td>Allowances (HRA / Special)</td><td style='text-align: right; font-weight: 600;'>{allowances:N2}</td><td></td><td></td></tr>" : "")}
      <tr style='background: #f8fafc; font-weight: 700;'>
        <td>Total Gross Earnings</td>
        <td style='text-align: right;'>{(basic + allowances):N2}</td>
        <td>Total Deductions</td>
        <td style='text-align: right; color: #dc2626;'>{deductions:N2}</td>
      </tr>
    </tbody>
  </table>

  <div style='margin: 16px 24px; padding: 12px; background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 6px; font-size: 12px; display: flex; justify-content: space-around; text-align: center;'>
    <div><span class='lbl'>Total Days:</span> <span class='val'>{daysInMonth}</span></div>
    <div><span class='lbl'>Payable Days:</span> <span class='val'>{payableDays}</span></div>
    <div><span class='lbl'>Unpaid Days:</span> <span class='val' style='color: #dc2626;'>{unpaidDays}</span></div>
  </div>

  <div class='net-banner'>
    <div style='font-size: 12px; font-weight: 700; color: #065f46;'>Total Net Payable:</div>
    <div class='net-val'>₹{netPay:N2}</div>
    <div style='font-size: 11px; color: #047857; margin-top: 4px;'>Total Net Payable = Gross Earnings - Total Deductions</div>
  </div>

  <div class='footer'>This PDF is system-generated, no signature required.</div>
</div>
</body>
</html>";

            if (_emailSender != null && !string.IsNullOrWhiteSpace(employee.Email))
            {
                var msg = new EmailMessage(
                    employee.Email,
                    $"Your Payslip for {monthName} - {companyName}",
                    html,
                    $"Your payslip for {monthName} is ready. Net Payable: ₹{netPay:N2}.");
                var res = await _emailSender.SendAsync(msg, ct);
                if (res.Delivered || res.Simulated) sentCount++;
            }
        }

        await _uow.SaveChangesAsync(ct);

        return new SendPayslipsResultDto(
            request.EmployeeIds.Count,
            sentCount,
            $"Payslips successfully emailed to {sentCount} of {request.EmployeeIds.Count} employees.");
    }

    private static PayrollRunDto ToRunDto(PayrollRun run) => new(
        run.Id,
        run.Month,
        run.Year,
        run.PayDate,
        run.Status.ToString(),
        run.EmployeeCount,
        run.TotalGross,
        run.TotalAllowances,
        run.TotalDeductions,
        run.TotalNet,
        run.ReductionPercent);

    private static PayslipDto ToPayslipDto(Payslip p) => ToPayslipDto(p, null, null);

    private static PayslipDto ToPayslipDto(Payslip p, int? actualUnpaid, int? actualPaid = null)
    {
        var name = p.Employee is null ? "—" : $"{p.Employee.FirstName} {p.Employee.LastName}".Trim();
        var unpaidDays = actualUnpaid ?? 0;
        var paidDays = actualPaid ?? 0;
        var workedDays = p.WorkingDays;

        return new PayslipDto(
            p.Id,
            p.EmployeeId,
            name,
            p.Employee?.Department?.Name ?? "—",
            p.Month,
            p.Year,
            p.BasicSalary,
            p.Allowances,
            p.Deductions,
            p.NetPay,
            p.WorkingDays,
            p.Status.ToString(),
            p.PayDate,
            p.Employee?.EmployeeCode,
            p.Employee?.JobTitle ?? "Specialist",
            p.Employee?.BankName ?? "—",
            p.Employee?.AccountNumber ?? "—",
            p.Employee?.IfscCode ?? "—",
            workedDays,
            paidDays,
            unpaidDays,
            8,
            p.Employee?.Email,
            p.ReductionPercent);
    }

    public async Task<bool> DeletePayrollRunAsync(Guid runId, CancellationToken ct = default)
    {
        var run = await _uow.PayrollRuns.GetByIdAsync(runId, ct);
        if (run is null) return false;

        var payslips = await _uow.Payslips.ToListAsync(
            _uow.Payslips.Query().Where(p => p.PayrollRunId == runId),
            ct);

        if (payslips.Count > 0)
        {
            _uow.Payslips.RemoveRange(payslips);
        }

        _uow.PayrollRuns.Remove(run);
        await _uow.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<PayrollGroupDto>> GetGroupsAsync(CancellationToken ct = default)
    {
        var groups = await _uow.PayrollGroups.ToListAsync(
            _uow.PayrollGroups.Query().OrderBy(g => g.Name),
            ct);
        var assignedRows = await _uow.Employees.ToListAsync(
            _uow.Employees.Query()
                .Where(e => e.PayrollGroupId.HasValue)
                .Select(e => new { e.Id, GroupId = e.PayrollGroupId!.Value }),
            ct);
        var empIdsByGroup = assignedRows
            .GroupBy(x => x.GroupId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(x => x.Id).ToList());

        return groups.Select(g =>
        {
            var empIds = empIdsByGroup.GetValueOrDefault(g.Id) ?? Array.Empty<Guid>();
            return new PayrollGroupDto(
                g.Id,
                g.Name,
                g.Code,
                g.Description,
                g.DefaultBasicSalary,
                g.PayFrequency,
                g.IsActive,
                empIds.Count,
                g.DeductionPercent,
                empIds,
                g.DeductionType,
                g.DeductionAmount,
                g.PercentageBase,
                g.EffectiveFrom);
        }).ToList();
    }

    private static (string DeductionType, decimal DeductionAmount, string PercentageBase) ValidateGroupDeductionRule(SavePayrollGroupRequest request)
    {
        var dedType = string.IsNullOrWhiteSpace(request.DeductionType) ? "Percentage" : request.DeductionType.Trim();
        if (!dedType.Equals("Percentage", StringComparison.OrdinalIgnoreCase) &&
            !dedType.Equals("Amount", StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("Deduction type must be 'Percentage' or 'Amount'.");
        }
        var normalizedType = dedType.Equals("Amount", StringComparison.OrdinalIgnoreCase) ? "Amount" : "Percentage";

        if (request.DeductionAmount < 0m)
        {
            throw new ValidationException("Deduction amount cannot be negative.");
        }

        var pctBase = string.IsNullOrWhiteSpace(request.PercentageBase) ? "Gross" : request.PercentageBase.Trim();
        if (!pctBase.Equals("Basic", StringComparison.OrdinalIgnoreCase) &&
            !pctBase.Equals("Gross", StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("Percentage base must be 'Basic' or 'Gross'.");
        }
        var normalizedBase = pctBase.Equals("Basic", StringComparison.OrdinalIgnoreCase) ? "Basic" : "Gross";

        return (normalizedType, Math.Round(request.DeductionAmount, 2), normalizedBase);
    }

    public async Task<PayrollGroupDto> CreateGroupAsync(SavePayrollGroupRequest request, CancellationToken ct = default)
    {
        var name = request.Name.Trim();
        var code = request.Code.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(code))
        {
            throw new ValidationException("Payroll group name and code are required.");
        }
        if (request.DeductionPercent < 0m || request.DeductionPercent > 100m)
        {
            throw new ValidationException("Deduction percentage must be between 0 and 100.");
        }
        var (dedType, dedAmt, pctBase) = ValidateGroupDeductionRule(request);

        var exists = await _uow.PayrollGroups.AnyAsync(
            _uow.PayrollGroups.Query().Where(g => g.Code.ToUpper() == code || g.Name.ToLower() == name.ToLower()),
            ct);
        if (exists)
        {
            throw new ConflictException($"A payroll group with name '{name}' or code '{code}' already exists.");
        }

        var group = new PayrollGroup
        {
            Name = name,
            Code = code,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            DeductionPercent = Math.Round(request.DeductionPercent, 2),
            DeductionType = dedType,
            DeductionAmount = dedAmt,
            PercentageBase = pctBase,
            EffectiveFrom = request.EffectiveFrom,
            DefaultBasicSalary = request.DefaultBasicSalary,
            PayFrequency = string.IsNullOrWhiteSpace(request.PayFrequency) ? "Monthly" : request.PayFrequency.Trim(),
            IsActive = request.IsActive,
        };

        await _uow.PayrollGroups.AddAsync(group, ct);

        var assignedIds = request.EmployeeIds?.Distinct().ToList() ?? new List<Guid>();
        if (assignedIds.Count > 0)
        {
            var targets = await _uow.Employees.ToListAsync(
                _uow.Employees.Query().Where(e => assignedIds.Contains(e.Id)),
                ct);
            foreach (var emp in targets)
            {
                emp.PayrollGroupId = group.Id;
                _uow.Employees.Update(emp);
            }
            assignedIds = targets.Select(t => t.Id).ToList();
        }

        await _uow.SaveChangesAsync(ct);

        return new PayrollGroupDto(
            group.Id, group.Name, group.Code, group.Description,
            group.DefaultBasicSalary, group.PayFrequency, group.IsActive,
            assignedIds.Count, group.DeductionPercent, assignedIds,
            group.DeductionType, group.DeductionAmount, group.PercentageBase, group.EffectiveFrom);
    }

    public async Task<PayrollGroupDto> UpdateGroupAsync(Guid id, SavePayrollGroupRequest request, CancellationToken ct = default)
    {
        var group = await _uow.PayrollGroups.GetByIdAsync(id, ct)
                    ?? throw NotFoundException.For("PayrollGroup", id);

        var name = request.Name.Trim();
        var code = request.Code.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(code))
        {
            throw new ValidationException("Payroll group name and code are required.");
        }
        if (request.DeductionPercent < 0m || request.DeductionPercent > 100m)
        {
            throw new ValidationException("Deduction percentage must be between 0 and 100.");
        }
        var (dedType, dedAmt, pctBase) = ValidateGroupDeductionRule(request);

        var duplicate = await _uow.PayrollGroups.AnyAsync(
            _uow.PayrollGroups.Query().Where(g => g.Id != id && (g.Code.ToUpper() == code || g.Name.ToLower() == name.ToLower())),
            ct);
        if (duplicate)
        {
            throw new ConflictException($"A payroll group with name '{name}' or code '{code}' already exists.");
        }

        group.Name = name;
        group.Code = code;
        group.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        group.DeductionPercent = Math.Round(request.DeductionPercent, 2);
        group.DeductionType = dedType;
        group.DeductionAmount = dedAmt;
        group.PercentageBase = pctBase;
        group.EffectiveFrom = request.EffectiveFrom;
        group.DefaultBasicSalary = request.DefaultBasicSalary;
        group.PayFrequency = string.IsNullOrWhiteSpace(request.PayFrequency) ? "Monthly" : request.PayFrequency.Trim();
        group.IsActive = request.IsActive;

        _uow.PayrollGroups.Update(group);

        if (request.EmployeeIds is not null)
        {
            var targetSet = request.EmployeeIds.ToHashSet();
            var affected = await _uow.Employees.ToListAsync(
                _uow.Employees.Query().Where(e => e.PayrollGroupId == id || targetSet.Contains(e.Id)),
                ct);
            foreach (var emp in affected)
            {
                if (targetSet.Contains(emp.Id)) emp.PayrollGroupId = id;
                else if (emp.PayrollGroupId == id) emp.PayrollGroupId = null;
                _uow.Employees.Update(emp);
            }
        }

        await _uow.SaveChangesAsync(ct);

        var empIds = await _uow.Employees.ToListAsync(
            _uow.Employees.Query().Where(e => e.PayrollGroupId == id).Select(e => e.Id),
            ct);

        return new PayrollGroupDto(
            group.Id, group.Name, group.Code, group.Description,
            group.DefaultBasicSalary, group.PayFrequency, group.IsActive,
            empIds.Count, group.DeductionPercent, empIds,
            group.DeductionType, group.DeductionAmount, group.PercentageBase, group.EffectiveFrom);
    }

    public async Task DeleteGroupAsync(Guid id, CancellationToken ct = default)
    {
        var group = await _uow.PayrollGroups.GetByIdAsync(id, ct)
                    ?? throw NotFoundException.For("PayrollGroup", id);

        var assigned = await _uow.Employees.ToListAsync(
            _uow.Employees.Query().Where(e => e.PayrollGroupId == id),
            ct);
        foreach (var emp in assigned)
        {
            emp.PayrollGroupId = null;
            _uow.Employees.Update(emp);
        }

        _uow.PayrollGroups.Remove(group);
        await _uow.SaveChangesAsync(ct);
    }
}
