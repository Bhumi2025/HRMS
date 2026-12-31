using System.Net;
using System.Security.Cryptography;
using Hrms.Application.Abstractions.Notifications;
using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrms.Application.Services;

public sealed class EmployeeService : IEmployeeService
{
    private readonly IUnitOfWork _uow;
    private readonly ICurrentUser _currentUser;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IEmailSender? _emailSender;
    private readonly ITenantContext? _tenantContext;
    private readonly ILogger<EmployeeService>? _logger;
    private readonly IJwtTokenService? _tokenService;
    private readonly AppOptions _appOptions;
    private readonly IGlobalEmailUniquenessService? _emailUniqueness;

    public EmployeeService(
        IUnitOfWork uow,
        ICurrentUser currentUser,
        IPasswordHasher passwordHasher,
        IEmailSender? emailSender = null,
        ITenantContext? tenantContext = null,
        ILogger<EmployeeService>? logger = null,
        IJwtTokenService? tokenService = null,
        IOptions<AppOptions>? appOptions = null,
        IGlobalEmailUniquenessService? emailUniqueness = null)
    {
        _uow = uow;
        _currentUser = currentUser;
        _passwordHasher = passwordHasher;
        _emailSender = emailSender;
        _tenantContext = tenantContext;
        _logger = logger;
        _tokenService = tokenService;
        _appOptions = appOptions?.Value ?? new AppOptions();
        _emailUniqueness = emailUniqueness;
    }

    public async Task<PagedResult<EmployeeListItemDto>> SearchAsync(EmployeeQuery query, CancellationToken ct = default)
    {
        var (page, pageSize) = Paging.Normalise(query.Page, query.PageSize);
        IReadOnlyCollection<Guid>? only = RoleGuard.IsTeamManager(_currentUser.Role) ? _currentUser.TeamScope() : null;
        if (query.Id is { } one) only = only is null || only.Contains(one) ? [one] : [];

        var hiddenProfiles = await HiddenProfileIdsAsync(ct);
        IReadOnlyCollection<Guid>? except = query.For switch
        {
            ForProfile => hiddenProfiles,
            ForAttendance when _currentUser.EmployeeId is { } own && !RoleGuard.IsAdmin(_currentUser.Role) => [own],
            ForWorking => await _uow.Employees.ToListAsync(_uow.Employees.Query()
                .Where(e => e.Status == EmploymentStatus.Terminated || e.Status == EmploymentStatus.Resigned).Select(e => e.Id), ct),
            _ => null,
        };
        var (items, total) = await _uow.Employees.SearchAsync(query.Search, query.DepartmentId, query.Status, page, pageSize, ct,
            only, query.Sort, query.Descending, except);

        var empIds = items.Select(e => e.Id).ToList();
        var empEmails = items.Select(e => e.Email.Trim().ToUpperInvariant()).Distinct().ToList();

        var linkedUsers = items.Count == 0
            ? new List<(Guid? EmployeeId, string NormalizedEmail, string? RoleCode, string? RoleName)>()
            : (await _uow.Users.ToListAsync(
                _uow.Users.Query()
                    .Where(u => (u.EmployeeId != null && empIds.Contains(u.EmployeeId.Value)) || empEmails.Contains(u.NormalizedEmail))
                    .Select(u => new
                    {
                        u.EmployeeId,
                        u.NormalizedEmail,
                        RoleCode = u.Role != null ? u.Role.Code : null,
                        RoleName = u.Role != null ? u.Role.Name : null,
                    }),
                ct))
                .Select(u => (u.EmployeeId, u.NormalizedEmail, u.RoleCode, u.RoleName))
                .ToList();

        var byEmpId = linkedUsers
            .Where(u => u.EmployeeId.HasValue)
            .GroupBy(u => u.EmployeeId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        var byEmail = linkedUsers
            .GroupBy(u => u.NormalizedEmail)
            .ToDictionary(g => g.Key, g => g.First());

        var dtos = items.Select(e =>
        {
            string? roleCode = null;
            string? roleName = null;
            if (byEmpId.TryGetValue(e.Id, out var uById))
            {
                roleCode = uById.RoleCode;
                roleName = uById.RoleName;
            }
            else if (byEmail.TryGetValue(e.Email.Trim().ToUpperInvariant(), out var uByEmail))
            {
                roleCode = uByEmail.RoleCode;
                roleName = uByEmail.RoleName;
            }

            if (string.IsNullOrWhiteSpace(roleCode))
            {
                var isHrTitle = !string.IsNullOrWhiteSpace(e.JobTitle) &&
                    (e.JobTitle.Contains("HR", StringComparison.OrdinalIgnoreCase) ||
                     e.JobTitle.Contains("Human Resources", StringComparison.OrdinalIgnoreCase));
                roleCode = isHrTitle ? "HrManager" : "Employee";
                roleName = isHrTitle ? "HR Manager" : "Employee";
            }

            var item = ToListDto(e, roleCode, roleName) with { CanOpenProfile = !hiddenProfiles.Contains(e.Id) };
            return HidesPrivateDetails(e.Id) ? item with { Salary = 0, PayrollGroupId = null, PayrollGroupName = null } : item;
        }).ToList();

        return new PagedResult<EmployeeListItemDto>(dtos, total, page, pageSize);
    }

    /// <summary>Only people whose profile the caller may open.</summary>
    public const string ForProfile = "profile";

    /// <summary>Only people whose attendance the caller may change: HR does not change their own.</summary>
    public const string ForAttendance = "attendance";

    /// <summary>Only people who have not left, for example to put them in a payroll group.</summary>
    public const string ForWorking = "working";

    private async Task<IReadOnlyCollection<Guid>> HiddenProfileIdsAsync(CancellationToken ct)
    {
        var roleIds = (await _uow.Roles.ListAsync(ct)).Where(r => RoleGuard.HidesProfileFrom(_currentUser, r.Code)).Select(r => r.Id).ToList();
        if (roleIds.Count == 0) return [];

        var users = await _uow.Users.ToListAsync(
            _uow.Users.Query().Where(u => roleIds.Contains(u.RoleId)).Select(u => new { u.EmployeeId, u.Email }), ct);
        var ids = users.Where(u => u.EmployeeId != null).Select(u => u.EmployeeId!.Value).ToHashSet();
        var emails = users.Where(u => u.EmployeeId == null).Select(u => u.Email).ToList();
        if (emails.Count > 0)
        {
            ids.UnionWith(await _uow.Employees.ToListAsync(_uow.Employees.Query().Where(e => emails.Contains(e.Email)).Select(e => e.Id), ct));
        }
        if (_currentUser.EmployeeId is { } own) ids.Remove(own);
        return ids;
    }

    public async Task<bool> IsEmailAvailableAsync(string email, Guid? excludeEmployeeId = null, CancellationToken ct = default) =>
        (await CheckEmailAvailabilityAsync(email, excludeEmployeeId, ct)).Available;

    public async Task<EmailAvailabilityResult> CheckEmailAvailabilityAsync(string email, Guid? excludeEmployeeId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return new EmailAvailabilityResult(false, "Please provide a valid email address.");
        }

        var lowerEmail = email.Trim().ToLowerInvariant();
        if (!IsValidEmailFormat(lowerEmail))
        {
            return new EmailAvailabilityResult(false, "Please provide a valid email address (e.g. name@company.com).");
        }
        var normEmail = lowerEmail.ToUpperInvariant();

        string? existingEmpEmail = null;
        if (excludeEmployeeId.HasValue)
        {
            var currentEmp = await _uow.Employees.GetByIdAsync(excludeEmployeeId.Value, ct);
            existingEmpEmail = currentEmp?.Email?.Trim().ToLowerInvariant();
        }
        var isUnchangedEmail = excludeEmployeeId.HasValue &&
                               !string.IsNullOrWhiteSpace(existingEmpEmail) &&
                               string.Equals(existingEmpEmail, lowerEmail, StringComparison.OrdinalIgnoreCase);

        var userExists = await _uow.Users.AnyAsync(
            _uow.Users.Query().Where(u =>
                (u.NormalizedEmail == normEmail || u.Email.ToLower() == lowerEmail) &&
                (!excludeEmployeeId.HasValue ||
                    (u.EmployeeId != null && u.EmployeeId != excludeEmployeeId.Value) ||
                    (u.EmployeeId == null && (!isUnchangedEmail || u.Email.ToLower() != existingEmpEmail)))),
            ct);
        if (userExists)
        {
            return new EmailAvailabilityResult(false, $"A user with email '{lowerEmail}' already exists in this company. Email ID must be unique.");
        }

        var empExists = await _uow.Employees.AnyAsync(
            _uow.Employees.Query().Where(e => e.Email.ToLower() == lowerEmail && (!excludeEmployeeId.HasValue || e.Id != excludeEmployeeId.Value)),
            ct);
        if (empExists)
        {
            return new EmailAvailabilityResult(false, $"A user with email '{lowerEmail}' already exists in this company. Email ID must be unique.");
        }

        if (!isUnchangedEmail && _emailUniqueness is not null)
        {
            var conflict = await _emailUniqueness.FindConflictAsync(
                lowerEmail,
                _tenantContext?.CompanyId,
                EmailCheckScope.ForEmployeeInTenant,
                ct);
            if (conflict is not null)
            {
                return new EmailAvailabilityResult(
                    false,
                    $"Email '{lowerEmail}' is already registered in the system. Each email must be unique across all tenants and associated with one role only.");
            }
        }

        return new EmailAvailabilityResult(true, null);
    }

    public async Task<EmployeeDetailDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        if (RoleGuard.IsTeamManager(_currentUser.Role)) _currentUser.EnsureCanViewEmployee(id);

        var employee = await _uow.Employees.GetWithDetailsAsync(id, ct)
                       ?? throw NotFoundException.For("Employee", id);
        if (_currentUser.EmployeeId != id && RoleGuard.HidesProfileFrom(_currentUser, await RoleGuard.RoleOfAsync(_uow, employee, ct)))
        {
            throw new ForbiddenException("Only an administrator can open the profile of an HR person or an administrator.");
        }
        return await LoadDetailAsync(employee, ct);
    }

    private async Task<EmployeeDetailDto> LoadDetailAsync(Employee employee, CancellationToken ct)
    {
        var id = employee.Id;

        var normEmpEmail = employee.Email.Trim().ToUpperInvariant();
        var linkedUser = await _uow.Users.FirstOrDefaultAsync(
            _uow.Users.Query()
                .Where(u => u.EmployeeId == id || u.NormalizedEmail == normEmpEmail || u.Email == employee.Email)
                .OrderByDescending(u => u.EmployeeId == id),
            ct);
        string? roleCode = null;
        string? roleName = null;
        if (linkedUser != null)
        {
            var role = await _uow.Roles.GetByIdAsync(linkedUser.RoleId, ct);
            roleCode = role?.Code.ToString();
            roleName = role?.Name;
        }

        var hasPassword = !string.IsNullOrWhiteSpace(linkedUser?.PasswordHash);

        var detail = ToDetailDto(employee, roleCode, roleName, hasPassword) with { HasSignedIn = linkedUser?.LastLoginAtUtc != null };
        return HidesPrivateDetails(id) ? WithoutPrivateDetails(detail) : detail;
    }

    /// <summary>A Team Manager sees the work side of their team, not pay, bank, identity or home details.</summary>
    private bool HidesPrivateDetails(Guid employeeId) =>
        RoleGuard.IsTeamManager(_currentUser.Role) && _currentUser.EmployeeId != employeeId;

    private static EmployeeDetailDto WithoutPrivateDetails(EmployeeDetailDto e) => e with
    {
        BasicSalary = 0,
        HousingAllowance = 0,
        TransportAllowance = 0,
        MobileAllowance = 0,
        OtherAllowances = 0,
        GrossSalary = 0,
        BankName = null,
        AccountName = null,
        AccountNumber = null,
        IfscCode = null,
        PaymentMode = string.Empty,
        PassportNumber = null,
        PassportExpiry = null,
        VisaNumber = null,
        VisaExpiry = null,
        EmiratesId = null,
        DateOfBirth = null,
        MaritalStatus = string.Empty,
        BloodGroup = null,
        Address = null,
        MobilePunchAuditLog = null,
        PayrollGroupId = null,
        PayrollGroupName = null,
    };

    public async Task<EmployeeDetailDto> CreateAsync(CreateEmployeeRequest request, CancellationToken ct = default)
    {
        var firstName = PersonName.Clean(request.FirstName, "First name", required: true, minLetters: 2)!;
        var middleName = PersonName.Clean(request.MiddleName, "Middle name", required: false, minLetters: 1);
        var lastName = PersonName.Clean(request.LastName, "Last name", required: true, minLetters: 1)!;
        PersonName.EnsureDifferent(firstName, middleName, lastName);

        RoleGuard.EnsureCanAssign(_currentUser, request.RoleCode);

        if (string.IsNullOrWhiteSpace(request.JobTitle))
        {
            throw new ValidationException("Job title is required.");
        }

        if (request.BasicSalary < 0)
        {
            throw new ValidationException("Basic salary must be non-negative.");
        }

        if (!string.IsNullOrWhiteSpace(request.Password))
        {
            PasswordValidator.ValidateOrThrow(request.Password.Trim());
        }

        var email = request.Email.Trim().ToLowerInvariant();
        if (!IsValidEmailFormat(email))
        {
            throw new ValidationException("Please provide a valid email address.");
        }

        if (!string.IsNullOrWhiteSpace(request.Phone))
        {
            var cleanPhone = System.Text.RegularExpressions.Regex.Replace(request.Phone.Trim(), @"[\s\-]", "");
            if (!System.Text.RegularExpressions.Regex.IsMatch(cleanPhone, @"^(?:\+?\d{7,15})$"))
            {
                throw new ValidationException("Please provide a valid contact number.");
            }
        }

        if (await _uow.Users.EmailExistsAsync(email, ct) ||
            await _uow.Employees.AnyAsync(_uow.Employees.Query().Where(e => e.Email.ToLower() == email), ct))
        {
            throw new ConflictException($"A user with email '{email}' already exists in this company. Email ID must be unique.");
        }

        if (_emailUniqueness is not null)
        {
            var conflict = await _emailUniqueness.FindConflictAsync(
                email,
                _tenantContext?.CompanyId,
                EmailCheckScope.ForEmployeeInTenant,
                ct);
            if (conflict is not null)
            {
                throw new ConflictException($"Email '{email}' is already registered in the system. Each email must be unique across all tenants and associated with one role only.");
            }
        }

        var department = await _uow.Departments.GetByIdAsync(request.DepartmentId, ct)
                         ?? throw NotFoundException.For("Department", request.DepartmentId);
        if (!department.IsActive)
        {
            throw new ValidationException("Selected department is inactive. Please choose an active department.");
        }

        ValidateEmploymentDates(request.DateOfBirth, request.JoinDate);
        var (probationDays, probationEndDate) = ResolveProbation(request.JoinDate, request.ProbationDays, request.ProbationEndDate);

        var normalizedDesignationId = await ValidateDesignationAsync(request.DesignationId, department.Id, ct);

        Guid? normalizedShiftId = request.ShiftId.HasValue && request.ShiftId.Value != Guid.Empty
            ? request.ShiftId.Value
            : null;
        if (normalizedShiftId.HasValue)
        {
            var shiftExists = await _uow.Shifts.GetByIdAsync(normalizedShiftId.Value, ct);
            if (shiftExists is null)
            {
                throw new ValidationException("Selected shift does not exist or is inactive.");
            }
        }

        var existingCodes = await _uow.Employees.ToListAsync(
            _uow.Employees.Query().Select(e => e.EmployeeCode), ct);

        var nextNum = 1001;
        foreach (var c in existingCodes)
        {
            if (c.StartsWith("EMP-", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(c[4..], out var num) && num >= nextNum)
            {
                nextNum = num + 1;
            }
        }

        var employee = new Employee
        {
            EmployeeCode = $"EMP-{nextNum}",
            Salutation = string.IsNullOrWhiteSpace(request.Salutation) ? null : request.Salutation.Trim(),
            FirstName = firstName,
            MiddleName = middleName,
            LastName = lastName,
            Email = email,
            Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
            DepartmentId = department.Id,
            DesignationId = normalizedDesignationId,
            BranchId = request.BranchId,
            ShiftId = normalizedShiftId,
            ReportingManagerId = request.ReportingManagerId,
            ReportsToRole = NormalizeReportsToRole(request.ReportingManagerId, request.ReportsToRole),
            PayrollGroupId = request.PayrollGroupId,
            JobTitle = request.JobTitle.Trim(),
            Grade = string.IsNullOrWhiteSpace(request.Grade) ? string.Empty : request.Grade.Trim(),
            EmploymentType = request.EmploymentType,
            Status = EmploymentStatus.Active,
            JoinDate = request.JoinDate,
            ProbationDays = probationDays,
            ProbationEndDate = probationEndDate,
            BasicSalary = request.BasicSalary,
            HousingAllowance = request.HousingAllowance,
            TransportAllowance = request.TransportAllowance,
            MobileAllowance = request.MobileAllowance,
            OtherAllowances = request.OtherAllowances,
            Currency = string.IsNullOrWhiteSpace(request.Currency) ? "INR" : request.Currency.Trim(),
            DateOfBirth = request.DateOfBirth,
            Gender = request.Gender ?? Gender.Female,
            MaritalStatus = request.MaritalStatus ?? MaritalStatus.Single,
            BloodGroup = string.IsNullOrWhiteSpace(request.BloodGroup) ? null : request.BloodGroup.Trim(),
            Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim(),
            City = string.IsNullOrWhiteSpace(request.City) ? null : request.City.Trim(),
            State = string.IsNullOrWhiteSpace(request.State) ? null : request.State.Trim(),
            Country = string.IsNullOrWhiteSpace(request.Country) ? null : request.Country.Trim(),
            CountryCode = LocationCodes.Resolve(request.CountryCode, request.Country, null, null),
            StateCode = LocationCodes.Resolve(request.StateCode, request.State, null, null),
            EmergencyContactName = string.IsNullOrWhiteSpace(request.EmergencyContactName) ? null : request.EmergencyContactName.Trim(),
            EmergencyContactPhone = string.IsNullOrWhiteSpace(request.EmergencyContactPhone) ? null : request.EmergencyContactPhone.Trim(),
            BankName = string.IsNullOrWhiteSpace(request.BankName) ? null : request.BankName.Trim(),
            AccountName = string.IsNullOrWhiteSpace(request.AccountName) ? null : request.AccountName.Trim(),
            AccountNumber = string.IsNullOrWhiteSpace(request.AccountNumber) ? null : request.AccountNumber.Trim(),
            IfscCode = string.IsNullOrWhiteSpace(request.IfscCode) ? null : request.IfscCode.Trim(),
            PaymentMode = request.PaymentMode ?? PaymentMode.BankTransfer,
        };

        await _uow.Employees.AddAsync(employee, ct);
        await _uow.SaveChangesAsync(ct);

        var rawPassword = string.IsNullOrWhiteSpace(request.Password) ? null : request.Password.Trim();
        var passwordToHash = rawPassword ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        var role = await ResolveRoleAsync(request.RoleCode, ct);

        // Elevated roles are only ever granted explicitly, never inferred from a job title or department name.
        role ??= await ResolveRoleAsync("Employee", ct) ?? (await _uow.Roles.ListAsync(ct)).First();

        var firstInitial = firstName.Length > 0 ? firstName[0] : 'E';
        var lastInitial = lastName.Length > 0 ? lastName[0] : 'M';
        var initials = $"{firstInitial}{lastInitial}".Trim().ToUpperInvariant();

        var user = new User
        {
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            PasswordHash = _passwordHasher.Hash(passwordToHash),
            FullName = $"{firstName} {lastName}".Trim(),
            Initials = string.IsNullOrWhiteSpace(initials) ? "EM" : initials,
            RoleId = role.Id,
            EmployeeId = employee.Id,
            IsActive = true,
        };
        await _uow.Users.AddAsync(user, ct);
        var linkedUserId = user.Id;

        await _uow.SaveChangesAsync(ct);

        var emailStatus = (Sent: false, Error: (string?)null, SetPasswordUrl: (string?)null);
        if (request.SendWelcomeEmail)
        {
            emailStatus = await SendOnboardingWelcomeEmailAsync(employee, linkedUserId, role.Name, ct);
        }

        var detail = await LoadDetailAsync(await _uow.Employees.GetWithDetailsAsync(employee.Id, ct) ?? employee, ct);
        return detail with
        {
            WelcomeEmailSent = emailStatus.Sent,
            WelcomeEmailError = emailStatus.Error,
            SetPasswordUrl = emailStatus.SetPasswordUrl,
        };
    }

        public async Task<EmployeeDetailDto> UpdateAsync(Guid id, UpdateEmployeeRequest request, CancellationToken ct = default)
        {
            var employee = await _uow.Employees.GetWithDetailsAsync(id, ct)
                        ?? throw NotFoundException.For("Employee", id);

            await EnsureCallerCanEditEmployeeAsync(employee, ct);
            RoleGuard.EnsureCanAssign(_currentUser, _currentUser.IsSelfServiceOnly() || _currentUser.EmployeeId == employee.Id ? null : request.RoleCode);

            var firstName = PersonName.Clean(request.FirstName, "First name", required: true, minLetters: 2)!;
            var middleName = PersonName.Clean(request.MiddleName, "Middle name", required: false, minLetters: 1);
            var lastName = PersonName.Clean(request.LastName, "Last name", required: true, minLetters: 1)!;
            if (firstName != employee.FirstName || middleName != employee.MiddleName || lastName != employee.LastName)
            {
                // Names saved before this rule do not stop other edits.
                PersonName.EnsureDifferent(firstName, middleName, lastName);
            }

            var email = request.Email.Trim().ToLowerInvariant();
            if (!IsValidEmailFormat(email))
            {
                throw new ValidationException("Please provide a valid email address.");
            }

            if (!string.IsNullOrWhiteSpace(request.Phone))
            {
                var cleanPhone = System.Text.RegularExpressions.Regex.Replace(request.Phone.Trim(), @"[\s\-]", "");
                if (!System.Text.RegularExpressions.Regex.IsMatch(cleanPhone, @"^(?:\+?\d{7,15})$"))
                {
                    throw new ValidationException("Please provide a valid contact number.");
                }
            }

            var normEmail = email.ToUpperInvariant();
            var previousEmailLower = (employee.Email ?? string.Empty).Trim().ToLowerInvariant();
            var emailChanged = !string.Equals(previousEmailLower, email, StringComparison.OrdinalIgnoreCase);

            if (await _uow.Employees.AnyAsync(_uow.Employees.Query().Where(e => e.Email.ToLower() == email && e.Id != id), ct) ||
                await _uow.Users.AnyAsync(_uow.Users.Query().Where(u =>
                    (u.NormalizedEmail == normEmail || u.Email.ToLower() == email) &&
                    ((u.EmployeeId != null && u.EmployeeId != id) ||
                     (u.EmployeeId == null && (emailChanged || u.Email.ToLower() != previousEmailLower)))), ct))
            {
                throw new ConflictException($"A user with email '{email}' already exists in this company. Email ID must be unique.");
            }

            if (emailChanged && _emailUniqueness is not null)
            {
                var conflict = await _emailUniqueness.FindConflictAsync(
                    email,
                    _tenantContext?.CompanyId,
                    EmailCheckScope.ForEmployeeInTenant,
                    ct);
                if (conflict is not null)
                {
                    throw new ConflictException($"Email '{email}' is already registered in the system. Each email must be unique across all tenants and associated with one role only.");
                }
            }

            // Only an administrator may change the job and pay part of their own record.
            var editingOwnRecord = _currentUser.IsAuthenticated && _currentUser.EmployeeId == employee.Id && !RoleGuard.IsAdmin(_currentUser.Role);
            if (_currentUser.IsSelfServiceOnly() || editingOwnRecord)
            {
                // Employees edit personal details only; job, pay, shift, status and role stay as HR set them.
                _currentUser.EnsureCanAccessEmployee(employee.Id);
                if (!string.IsNullOrWhiteSpace(request.Password))
                {
                    throw new ValidationException("Use Change Password to set a new password. It asks for your current one.");
                }
                request = request with
                {
                    DepartmentId = employee.DepartmentId,
                    DesignationId = employee.DesignationId,
                    BranchId = employee.BranchId,
                    ReportingManagerId = employee.ReportingManagerId,
                    ReportsToRole = employee.ReportsToRole,
                    ShiftId = employee.ShiftId ?? Guid.Empty,
                    JobTitle = employee.JobTitle,
                    Grade = employee.Grade,
                    EmploymentType = employee.EmploymentType,
                    Status = employee.Status,
                    JoinDate = employee.JoinDate,
                    NoticePeriodDays = employee.NoticePeriodDays,
                    BasicSalary = employee.BasicSalary,
                    HousingAllowance = employee.HousingAllowance,
                    TransportAllowance = employee.TransportAllowance,
                    MobileAllowance = employee.MobileAllowance,
                    OtherAllowances = employee.OtherAllowances,
                    Currency = employee.Currency,
                    PayrollGroupId = employee.PayrollGroupId,
                    ProbationDays = employee.ProbationDays,
                    ProbationEndDate = employee.ProbationEndDate,
                    RoleCode = null,
                    RoleName = null,
                };
            }

            var department = await _uow.Departments.GetByIdAsync(request.DepartmentId, ct)
                ?? throw NotFoundException.For("Department", request.DepartmentId);
            if (!department.IsActive)
            {
                throw new ValidationException("Selected department is inactive. Please choose an active department.");
            }

            ValidateEmploymentDates(request.DateOfBirth, request.JoinDate);
            var (probationDays, probationEndDate) = ResolveProbation(request.JoinDate, request.ProbationDays ?? employee.ProbationDays, request.ProbationEndDate);

            var normalizedDesignationId = await ValidateDesignationAsync(request.DesignationId, request.DepartmentId, ct);

            var previousEmail = employee.Email;
            employee.Salutation = string.IsNullOrWhiteSpace(request.Salutation) ? null : request.Salutation.Trim();
            employee.FirstName = firstName;
            employee.MiddleName = middleName;
            employee.LastName = lastName;
            employee.Email = email;
            employee.Phone = request.Phone;
            employee.DepartmentId = request.DepartmentId;
            employee.DesignationId = normalizedDesignationId;
            employee.BranchId = request.BranchId;
            employee.ReportingManagerId = request.ReportingManagerId;
            employee.ReportsToRole = NormalizeReportsToRole(request.ReportingManagerId, request.ReportsToRole);
            employee.PayrollGroupId = (request.PayrollGroupId is null || request.PayrollGroupId == Guid.Empty)
                ? null
                : request.PayrollGroupId.Value;
            if (request.ShiftId.HasValue)
            {
                if (request.ShiftId.Value == Guid.Empty)
                {
                    employee.ShiftId = null;
                }
                else
                {
                    var shiftExists = await _uow.Shifts.GetByIdAsync(request.ShiftId.Value, ct);
                    if (shiftExists is null)
                    {
                        throw new ValidationException("Selected shift does not exist.");
                    }
                    employee.ShiftId = request.ShiftId.Value;
                }
            }
            employee.JobTitle = request.JobTitle.Trim();
            employee.Grade = string.IsNullOrWhiteSpace(request.Grade) ? string.Empty : request.Grade.Trim();

        var emailLinkedUser = await _uow.Users.FirstOrDefaultAsync(
                _uow.Users.Query()
                    .Where(u => u.EmployeeId == employee.Id || u.Email == previousEmail)
                    .OrderByDescending(u => u.EmployeeId == employee.Id),
                ct);
            if (emailLinkedUser is not null)
            {
                await SyncLinkedUserAsync(emailLinkedUser, employee, request, email, normEmail, ct);
            }
            employee.EmploymentType = request.EmploymentType;
            employee.Status = request.Status;
            employee.JoinDate = request.JoinDate;
            employee.ProbationDays = probationDays;
            employee.ProbationEndDate = probationEndDate;
            employee.NoticePeriodDays = request.NoticePeriodDays;
            employee.BasicSalary = request.BasicSalary;
            employee.HousingAllowance = request.HousingAllowance;
            employee.TransportAllowance = request.TransportAllowance;
            employee.MobileAllowance = request.MobileAllowance;
            employee.OtherAllowances = request.OtherAllowances;
            employee.Currency = request.Currency;
            employee.BankName = request.BankName is null ? employee.BankName : (string.IsNullOrWhiteSpace(request.BankName) ? null : request.BankName.Trim());
            employee.AccountName = !string.IsNullOrWhiteSpace(request.AccountName) ? request.AccountName.Trim() : (employee.AccountName ?? $"{employee.FirstName} {employee.LastName}".Trim());
            employee.AccountNumber = !string.IsNullOrWhiteSpace(request.AccountNumber) ? request.AccountNumber.Trim() : employee.AccountNumber;
            employee.Iban = null;
            employee.IfscCode = request.IfscCode is null ? employee.IfscCode : (string.IsNullOrWhiteSpace(request.IfscCode) ? null : request.IfscCode.Trim());
            employee.SwiftCode = null;
            employee.PaymentMode = request.PaymentMode;
            employee.WpsId = null;
            employee.PassportNumber = request.PassportNumber;
            employee.PassportExpiry = request.PassportExpiry;
            employee.VisaNumber = request.VisaNumber;
            employee.VisaExpiry = request.VisaExpiry;
            employee.EmiratesId = request.EmiratesId;

        if (request.DateOfBirth.HasValue) employee.DateOfBirth = request.DateOfBirth.Value;
        if (request.Gender.HasValue) employee.Gender = request.Gender.Value;
        if (request.MaritalStatus.HasValue) employee.MaritalStatus = request.MaritalStatus.Value;
        if (request.BloodGroup != null) employee.BloodGroup = string.IsNullOrWhiteSpace(request.BloodGroup) ? null : request.BloodGroup.Trim();
        if (request.Nationality != null) employee.Nationality = string.IsNullOrWhiteSpace(request.Nationality) ? null : request.Nationality.Trim();
        if (request.Address != null) employee.Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim();
        // Codes first: they are compared with the names saved until now.
        employee.CountryCode = LocationCodes.Resolve(request.CountryCode, request.Country ?? employee.Country, employee.Country, employee.CountryCode);
        employee.StateCode = LocationCodes.Resolve(request.StateCode, request.State ?? employee.State, employee.State, employee.StateCode);
        if (request.City != null) employee.City = string.IsNullOrWhiteSpace(request.City) ? null : request.City.Trim();
        if (request.State != null) employee.State = string.IsNullOrWhiteSpace(request.State) ? null : request.State.Trim();
        if (request.Country != null) employee.Country = string.IsNullOrWhiteSpace(request.Country) ? null : request.Country.Trim();
        if (request.EmergencyContactName != null) employee.EmergencyContactName = string.IsNullOrWhiteSpace(request.EmergencyContactName) ? null : request.EmergencyContactName.Trim();
        if (request.EmergencyContactPhone != null) employee.EmergencyContactPhone = string.IsNullOrWhiteSpace(request.EmergencyContactPhone) ? null : request.EmergencyContactPhone.Trim();
        if (!string.IsNullOrWhiteSpace(request.Password))
        {
            PasswordValidator.ValidateOrThrow(request.Password.Trim());
            employee.Password = null;
            var userToUpdate = await _uow.Users.FirstOrDefaultAsync(
                _uow.Users.Query().Where(u => u.EmployeeId == employee.Id || u.Email == employee.Email), ct);
            if (userToUpdate != null)
            {
                userToUpdate.PasswordHash = _passwordHasher.Hash(request.Password.Trim());
                _uow.Users.Update(userToUpdate);

                var roles = (await _uow.Roles.ListAsync(ct)).ToDictionary(r => r.Id);
                var users = await _uow.Users.ListAsync(ct);
                foreach (var u in users) u.Role ??= roles.GetValueOrDefault(u.RoleId);
                await _uow.Notifications.AddRangeAsync(
                    PasswordNotice.For(users, employee.FullName, employee.EmployeeCode, $"password was reset by {_currentUser.Email ?? "HR"}"), ct);
            }
        }

        var normEmpEmail = employee.Email.Trim().ToUpperInvariant();
        var linkedUser = await _uow.Users.FirstOrDefaultAsync(
            _uow.Users.Query()
                .Where(u => u.EmployeeId == employee.Id || u.NormalizedEmail == normEmpEmail || u.Email == employee.Email)
                .OrderByDescending(u => u.EmployeeId == employee.Id),
            ct);
        if (linkedUser is not null)
        {
            await SyncLinkedUserAsync(linkedUser, employee, request, employee.Email, normEmpEmail, ct);
        }

        // Keep dedicated EmployeeBanks table in sync with primary employee bank details
        if (!string.IsNullOrWhiteSpace(employee.AccountNumber) || !string.IsNullOrWhiteSpace(employee.BankName) || !string.IsNullOrWhiteSpace(employee.IfscCode))
        {
            var primaryBank = await _uow.EmployeeBanks.FirstOrDefaultAsync(
                _uow.EmployeeBanks.Query().Where(b => b.EmployeeId == employee.Id && b.IsPrimary), ct);

            if (primaryBank == null)
            {
                primaryBank = await _uow.EmployeeBanks.FirstOrDefaultAsync(
                    _uow.EmployeeBanks.Query().Where(b => b.EmployeeId == employee.Id), ct);
            }

            var resolvedBankName = !string.IsNullOrWhiteSpace(employee.BankName) ? employee.BankName : "Not Set";
            var resolvedAccountHolder = !string.IsNullOrWhiteSpace(employee.AccountName) ? employee.AccountName : $"{employee.FirstName} {employee.LastName}".Trim();
            var resolvedAccountNo = !string.IsNullOrWhiteSpace(employee.AccountNumber) ? employee.AccountNumber : "Not Set";
            var resolvedIfsc = employee.IfscCode;

            if (primaryBank != null)
            {
                primaryBank.BankName = resolvedBankName;
                primaryBank.AccountHolderName = resolvedAccountHolder;
                primaryBank.AccountNumber = resolvedAccountNo;
                primaryBank.IfscOrSwiftCode = resolvedIfsc;
                primaryBank.IsPrimary = true;
                _uow.EmployeeBanks.Update(primaryBank);
            }
            else
            {
                primaryBank = new EmployeeBank
                {
                    EmployeeId = employee.Id,
                    BankName = resolvedBankName,
                    AccountHolderName = resolvedAccountHolder,
                    AccountNumber = resolvedAccountNo,
                    IfscOrSwiftCode = resolvedIfsc,
                    IsPrimary = true,
                };
                await _uow.EmployeeBanks.AddAsync(primaryBank, ct);
            }
        }

        _uow.Employees.Update(employee);
        await _uow.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var employee = await _uow.Employees.GetByIdAsync(id, ct)
                       ?? throw NotFoundException.For("Employee", id);
        RoleGuard.EnsureNotSelfService(_currentUser);
        await RoleGuard.EnsureCanManageAsync(_uow, _currentUser, employee, ct);

        var subordinates = await _uow.Employees.ToListAsync(
            _uow.Employees.Query().Where(e => e.ReportingManagerId == id), ct);
        foreach (var sub in subordinates)
        {
            sub.ReportingManagerId = null;
            _uow.Employees.Update(sub);
        }

        var users = await _uow.Users.ToListAsync(
            _uow.Users.Query().Where(u => u.EmployeeId == id), ct);
        foreach (var u in users)
        {
            _uow.Users.Remove(u);
        }

        var payslips = await _uow.Payslips.ToListAsync(
            _uow.Payslips.Query().Where(p => p.EmployeeId == id), ct);
        foreach (var p in payslips)
        {
            _uow.Payslips.Remove(p);
        }

        var punches = await _uow.Punches.ToListAsync(
            _uow.Punches.Query().Where(p => p.EmployeeId == id), ct);
        foreach (var p in punches)
        {
            _uow.Punches.Remove(p);
        }

        var attendance = await _uow.Attendance.ToListAsync(
            _uow.Attendance.Query().Where(a => a.EmployeeId == id), ct);
        foreach (var a in attendance)
        {
            _uow.Attendance.Remove(a);
        }

        var leaves = await _uow.LeaveRequests.ToListAsync(
            _uow.LeaveRequests.Query().Where(l => l.EmployeeId == id), ct);
        foreach (var l in leaves)
        {
            _uow.LeaveRequests.Remove(l);
        }

        var tasks = await _uow.Tasks.ToListAsync(
            _uow.Tasks.Query().Where(t => t.EmployeeId == id), ct);
        foreach (var t in tasks)
        {
            _uow.Tasks.Remove(t);
        }

        _uow.Employees.Remove(employee);
        await _uow.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<DepartmentHeadcountDto>> DepartmentHeadcountAsync(CancellationToken ct = default)
    {
        var rows = await _uow.Departments.ToListAsync(
            _uow.Departments.Query()
                .OrderBy(d => d.Name)
                .Select(d => new DepartmentHeadcountDto(d.Name, d.Employees.Count)),
            ct);

        return rows;
    }

    public async Task UpdatePhotoAsync(Guid id, string photoUrl, CancellationToken ct = default)
    {
        var employee = await _uow.Employees.GetByIdAsync(id, ct)
            ?? throw NotFoundException.For("Employee", id);

        await EnsureCallerCanEditEmployeeAsync(employee, ct);

        employee.FacePhotoUrl = photoUrl;
        _uow.Employees.Update(employee);
        await _uow.SaveChangesAsync(ct);
    }

    private async Task EnsureCallerCanEditEmployeeAsync(Employee target, CancellationToken ct)
    {
        await RoleGuard.EnsureCanManageAsync(_uow, _currentUser, target, ct);

        var callerRole = _currentUser.Role?.Trim();
        if (string.IsNullOrWhiteSpace(callerRole))
        {
            return;
        }

        var isHrCaller = callerRole.Equals("HR Manager", StringComparison.OrdinalIgnoreCase) ||
                         callerRole.Equals("HrManager", StringComparison.OrdinalIgnoreCase);
        if (!isHrCaller)
        {
            return;
        }

        var linkedUser = await _uow.Users.FirstOrDefaultAsync(
            _uow.Users.Query().Where(u => u.EmployeeId == target.Id || u.Email == target.Email), ct);
        string? targetRoleCode = null;
        if (linkedUser is not null)
        {
            var role = await _uow.Roles.GetByIdAsync(linkedUser.RoleId, ct);
            targetRoleCode = role?.Code;
        }

        var targetIsHrOrAdmin =
            string.Equals(targetRoleCode, "HrManager", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(targetRoleCode, "CompanyAdmin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(targetRoleCode, "SuperAdmin", StringComparison.OrdinalIgnoreCase) ||
            (string.IsNullOrWhiteSpace(targetRoleCode) &&
             !string.IsNullOrWhiteSpace(target.JobTitle) &&
             target.JobTitle.Contains("HR", StringComparison.OrdinalIgnoreCase));

        if (targetIsHrOrAdmin)
        {
            throw new ForbiddenException("HR Managers can only edit employee profiles, not HR Manager profiles.");
        }
    }

    public async Task<Guid> ResolveEmployeeIdAsync(Guid? explicitEmployeeId, CancellationToken ct = default)
    {
        if (explicitEmployeeId is { } id && id != Guid.Empty)
        {
            _currentUser.EnsureCanAccessEmployee(id);
            return id;
        }

        if (_currentUser.EmployeeId is { } own)
        {
            return own;
        }

        // The "first employee" fallback is only for admins without an employee record.
        _currentUser.EnsureCanAccessEmployee(Guid.Empty);

        var first = await _uow.Employees.FirstOrDefaultAsync(
            _uow.Employees.Query().OrderBy(e => e.EmployeeCode).Select(e => (Guid?)e.Id),
            ct);

        return first ?? throw new NotFoundException("No employees exist yet.");
    }

    private static EmployeeListItemDto ToListDto(Employee e, string? roleCode = null, string? roleName = null) => new(
        e.Id,
        e.EmployeeCode,
        $"{e.FirstName} {e.LastName}".Trim(),
        e.Email,
        e.Department?.Name ?? "—",
        e.Grade,
        e.Status.ToString(),
        e.JoinDate,
        Gross(e),
        e.Currency,
        e.JobTitle,
        e.IsFaceEnrolled,
        e.FacePhotoUrl,
        roleCode,
        roleName,
        e.PayrollGroupId,
        e.PayrollGroup?.Name,
        e.Designation?.Name ?? e.JobTitle,
        e.Shift?.Name,
        e.MobilePunchAllowed);

    private static EmployeeDetailDto ToDetailDto(Employee e, string? roleCode = null, string? roleName = null, bool hasPassword = false) => new(
        e.Id,
        e.EmployeeCode,
        e.Salutation,
        e.FirstName,
        e.MiddleName,
        e.LastName,
        $"{e.FirstName} {e.LastName}".Trim(),
        e.Email,
        e.Phone,
        e.DateOfBirth,
        e.Gender.ToString(),
        e.MaritalStatus.ToString(),
        e.BloodGroup,
        e.Nationality,
        e.Address,
        e.City,
        e.State,
        e.Country,
        e.DepartmentId,
        e.Department?.Name ?? "—",
        e.DesignationId,
        e.Designation?.Name,
        e.BranchId,
        e.Branch?.Name,
        e.ReportingManager is null ? ReportsToRoleLabel(e.ReportsToRole) : $"{e.ReportingManager.FirstName} {e.ReportingManager.LastName}".Trim(),
        e.JobTitle,
        e.Grade,
        e.EmploymentType.ToString(),
        e.Status.ToString(),
        e.JoinDate,
        e.NoticePeriodDays,
        e.BasicSalary,
        e.HousingAllowance,
        e.TransportAllowance,
        e.MobileAllowance,
        e.OtherAllowances,
        Gross(e),
        e.Currency,
        e.BankName,
        e.AccountName,
        e.AccountNumber,
        e.IfscCode,
        e.PaymentMode.ToString(),
        e.PassportNumber,
        e.PassportExpiry,
        e.VisaNumber,
        e.VisaExpiry,
        e.EmiratesId,
        roleCode,
        roleName,
        e.IsFaceEnrolled,
        e.FacePhotoUrl,
        e.EmergencyContactName,
        e.EmergencyContactPhone,
        null, // Passwords are never returned to any client.
        hasPassword,
        e.PayrollGroupId,
        e.PayrollGroup?.Name,
        ProbationDays: e.ProbationDays,
        ProbationEndDate: e.ProbationEndDate,
        MobilePunchAllowed: e.MobilePunchAllowed,
        MobilePunchAuditLog: e.MobilePunchAuditLog,
        ReportingManagerId: e.ReportingManagerId,
        ReportsToRole: e.ReportsToRole,
        ShiftId: e.ShiftId,
        ShiftName: e.Shift?.Name,
        CountryCode: e.CountryCode,
        StateCode: e.StateCode);

    private const string ReportsToHr = "HrManager";
    private const string ReportsToCompanyAdmin = "CompanyAdmin";

    /// <summary>A named manager always wins; otherwise only the two known roles are kept.</summary>
    private static string? NormalizeReportsToRole(Guid? managerId, string? role)
    {
        if (managerId.HasValue) return null;
        var value = role?.Trim();
        if (string.Equals(value, ReportsToHr, StringComparison.OrdinalIgnoreCase)) return ReportsToHr;
        if (string.Equals(value, ReportsToCompanyAdmin, StringComparison.OrdinalIgnoreCase)) return ReportsToCompanyAdmin;
        return null;
    }

    private static string? ReportsToRoleLabel(string? role) => role switch
    {
        ReportsToHr => "HR Manager",
        ReportsToCompanyAdmin => "Company Admin",
        _ => null,
    };

    public async Task<EmployeeDetailDto> SetMobilePunchAccessAsync(Guid id, bool allowed, string? reason, CancellationToken ct = default)
    {
        if (!_currentUser.IsHrOrAdmin())
        {
            throw new ForbiddenException("Only HR or Admin users can change mobile punch access.");
        }

        var employee = await _uow.Employees.GetWithDetailsAsync(id, ct)
                       ?? await _uow.Employees.GetByIdAsync(id, ct)
                       ?? throw NotFoundException.For("Employee", id);

        RoleGuard.EnsureNotSelfService(_currentUser);
        await RoleGuard.EnsureCanManageAsync(_uow, _currentUser, employee, ct);

        employee.MobilePunchAllowed = allowed;
        var actor = _currentUser.Email ?? _currentUser.Role ?? "HR";
        var entry = $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC] {(allowed ? "Enabled" : "Disabled")} by {actor}{(string.IsNullOrWhiteSpace(reason) ? "" : $" | Reason: {reason.Trim()}")}";
        employee.MobilePunchAuditLog = string.IsNullOrWhiteSpace(employee.MobilePunchAuditLog)
            ? entry
            : $"{employee.MobilePunchAuditLog}\n{entry}";

        _uow.Employees.Update(employee);

        var targetUser = await _uow.Users.FirstOrDefaultAsync(
            _uow.Users.Query().Where(u => u.EmployeeId == employee.Id || u.Email == employee.Email),
            ct);
        await _uow.Notifications.AddAsync(new Notification
        {
            UserId = targetUser?.Id,
            IconKey = "bell",
            Title = allowed ? "Mobile Punch Enabled" : "Mobile Punch Disabled",
            Message = $"Your mobile punch access was {(allowed ? "enabled" : "disabled")} by {actor}.",
            TimeLabel = "Just now",
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);

        await _uow.SaveChangesAsync(ct);
        return ToDetailDto(employee, hasPassword: !string.IsNullOrWhiteSpace(targetUser?.PasswordHash));
    }

    public async Task<IReadOnlyList<ProbationCompletedAlertDto>> CheckAndNotifyCompletedProbationsAsync(DateOnly? asOfDate = null, CancellationToken ct = default)
    {
        var today = asOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var isHrOrAdmin = _currentUser.IsHrOrAdmin();
        var currentEmpId = _currentUser.EmployeeId;

        if (!isHrOrAdmin && !currentEmpId.HasValue)
        {
            return Array.Empty<ProbationCompletedAlertDto>();
        }

        var completed = await _uow.Employees.ToListAsync(
            _uow.Employees.Query()
                .Where(e => e.Status == EmploymentStatus.Active &&
                            e.ProbationEndDate.HasValue &&
                            e.ProbationEndDate.Value <= today),
            ct);
        var deptMap = (await _uow.Departments.ListAsync(ct)).ToDictionary(d => d.Id, d => d.Name);

        var anyNotified = false;
        var alerts = new List<ProbationCompletedAlertDto>();

        foreach (var emp in completed)
        {
            var fullName = $"{emp.FirstName} {emp.LastName}".Trim();
            var endDate = emp.ProbationEndDate!.Value;
            var msg = $"Probation period ({emp.ProbationDays} days) for {fullName} ({emp.EmployeeCode}) ended on {endDate:MMM d, yyyy}. Review for confirmation.";

            if (!emp.ProbationNotifiedAtUtc.HasValue)
            {
                await _uow.Notifications.AddAsync(new Notification
                {
                    UserId = null,
                    IconKey = "bell",
                    Title = "Probation Period Completed",
                    Message = msg,
                    TimeLabel = "Just now",
                    IsRead = false,
                    CreatedAtUtc = DateTime.UtcNow,
                }, ct);

                if (emp.ReportingManagerId.HasValue)
                {
                    var managerUser = await _uow.Users.FirstOrDefaultAsync(
                        _uow.Users.Query().Where(u => u.EmployeeId == emp.ReportingManagerId.Value),
                        ct);
                    if (managerUser is not null)
                    {
                        await _uow.Notifications.AddAsync(new Notification
                        {
                            UserId = managerUser.Id,
                            IconKey = "bell",
                            Title = "Probation Period Completed",
                            Message = msg,
                            TimeLabel = "Just now",
                            IsRead = false,
                            CreatedAtUtc = DateTime.UtcNow,
                        }, ct);
                    }
                }

                emp.ProbationNotifiedAtUtc = DateTime.UtcNow;
                _uow.Employees.Update(emp);
                anyNotified = true;
            }

            if (isHrOrAdmin || (currentEmpId.HasValue && emp.ReportingManagerId == currentEmpId.Value))
            {
                alerts.Add(new ProbationCompletedAlertDto(
                    emp.Id,
                    fullName,
                    emp.EmployeeCode,
                    deptMap.TryGetValue(emp.DepartmentId, out var dn) ? dn : "—",
                    emp.JoinDate,
                    emp.ProbationDays,
                    endDate,
                    msg));
            }
        }

        if (anyNotified)
        {
            await _uow.SaveChangesAsync(ct);
        }

        return alerts;
    }

    public async Task<ResendWelcomeEmailResponse> ResendWelcomeEmailAsync(Guid id, CancellationToken ct = default)
    {
        var employee = await _uow.Employees.GetWithDetailsAsync(id, ct)
                       ?? throw NotFoundException.For("Employee", id);

        // The reply holds a link that sets the account's password.
        RoleGuard.EnsureNotSelfService(_currentUser);
        await RoleGuard.EnsureCanManageAsync(_uow, _currentUser, employee, ct);

        var normEmail = employee.Email.Trim().ToUpperInvariant();
        var linkedUser = await _uow.Users.FirstOrDefaultAsync(
            _uow.Users.Query().Where(u => u.EmployeeId == id || u.NormalizedEmail == normEmail || u.Email == employee.Email),
            ct);
        var userId = linkedUser?.Id ?? employee.Id;
        var roleName = "Employee";
        if (linkedUser is not null)
        {
            var role = await _uow.Roles.GetByIdAsync(linkedUser.RoleId, ct);
            if (!string.IsNullOrWhiteSpace(role?.Name)) roleName = role.Name;
        }

        var (sent, error, url) = await SendOnboardingWelcomeEmailAsync(employee, userId, roleName, ct);
        return new ResendWelcomeEmailResponse(sent, url, error);
    }

    private static (int Days, DateOnly? EndDate) ResolveProbation(DateOnly joinDate, int probationDays, DateOnly? explicitEndDate)
    {
        if (probationDays < 0 || probationDays > 365)
        {
            throw new ValidationException("Probation period must be between 0 and 365 days.");
        }

        var endDate = explicitEndDate ?? (probationDays > 0 ? joinDate.AddDays(probationDays) : null);
        if (endDate.HasValue && endDate.Value < joinDate)
        {
            throw new ValidationException("Probation end date must be on or after the join date.");
        }

        return (probationDays, endDate);
    }

    private static void ValidateEmploymentDates(DateOnly? dateOfBirth, DateOnly joinDate)
    {
        if (!dateOfBirth.HasValue)
        {
            return;
        }

        var dob = dateOfBirth.Value;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (dob >= today)
        {
            throw new ValidationException("Date of birth must be in the past.");
        }

        if (dob >= joinDate)
        {
            throw new ValidationException("Date of birth must be before join date.");
        }

        if (dob.AddYears(18) > joinDate)
        {
            throw new ValidationException("Employee must be at least 18 years old as of the join date.");
        }
    }

    private async Task<Guid?> ValidateDesignationAsync(Guid? designationId, Guid departmentId, CancellationToken ct)
    {
        if (!designationId.HasValue || designationId.Value == Guid.Empty)
        {
            return null;
        }

        var designation = await _uow.Designations.GetByIdAsync(designationId.Value, ct);
        if (designation is null)
        {
            throw new ValidationException("Selected designation does not exist in this company.");
        }

        if (designation.DepartmentId.HasValue && designation.DepartmentId.Value != departmentId)
        {
            throw new ValidationException("Selected designation does not belong to the chosen department.");
        }

        return designation.Id;
    }

    private static bool IsValidEmailFormat(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }
        return System.Text.RegularExpressions.Regex.IsMatch(
            email,
            @"^[A-Za-z0-9][A-Za-z0-9._%+\-]*@[A-Za-z0-9][A-Za-z0-9.\-]*\.[A-Za-z]{2,}$");
    }

    private static decimal Gross(Employee e) =>
        e.BasicSalary + e.HousingAllowance + e.TransportAllowance + e.MobileAllowance + e.OtherAllowances;

    private static string NormalizeRoleToken(string? value) =>
        new string((value ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private async Task<Role?> ResolveRoleAsync(string? target, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        var normalized = NormalizeRoleToken(target);
        var canonical = normalized switch
        {
            "manager" or "ca" or "companyadmin" => "companyadmin",
            "hr" or "hrmanager" => "hrmanager",
            "emp" or "employee" or "employeeselfserviceportal" => "employee",
            "sa" or "superadmin" => "superadmin",
            _ => normalized,
        };

        var roles = await _uow.Roles.ListAsync(ct);
        return roles.FirstOrDefault(r =>
            NormalizeRoleToken(r.Code) == canonical ||
            NormalizeRoleToken(r.Name) == canonical ||
            NormalizeRoleToken(r.Code) == normalized ||
            NormalizeRoleToken(r.Name) == normalized);
    }

    private async Task SyncLinkedUserAsync(
        User linkedUser,
        Employee employee,
        UpdateEmployeeRequest request,
        string email,
        string normEmail,
        CancellationToken ct)
    {
        var fullName = $"{employee.FirstName} {employee.LastName}".Trim();
        linkedUser.Email = email;
        linkedUser.NormalizedEmail = normEmail;
        linkedUser.FullName = fullName;
        linkedUser.Initials = Formatting.Initials(fullName);
        linkedUser.EmployeeId ??= employee.Id;

        if (!string.IsNullOrWhiteSpace(request.RoleCode))
        {
            var role = await ResolveRoleAsync(request.RoleCode, ct);
            if (role is not null)
            {
                linkedUser.RoleId = role.Id;
            }
        }

        if (employee.Status == EmploymentStatus.Active)
        {
            linkedUser.IsActive = true;
        }
        else if (employee.Status is EmploymentStatus.Terminated or EmploymentStatus.Resigned)
        {
            linkedUser.IsActive = false;
        }

        _uow.Users.Update(linkedUser);
    }

    private async Task<(bool Sent, string? Error, string? SetPasswordUrl)> SendOnboardingWelcomeEmailAsync(
        Employee employee,
        Guid userId,
        string roleName,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(employee.Email))
        {
            return (false, "Employee email is missing.", null);
        }

        string? setPasswordUrl = null;
        try
        {
            var companySettings = await _uow.CompanySettings.FirstOrDefaultAsync(
                _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
            var companyName = !string.IsNullOrWhiteSpace(companySettings?.CompanyName)
                ? companySettings.CompanyName
                : (!string.IsNullOrWhiteSpace(_tenantContext?.Tenant?.Name) ? _tenantContext.Tenant.Name : "HRMS Portal");

            var employeeName = string.Join(" ", new[] { employee.FirstName, employee.MiddleName, employee.LastName }
                .Where(s => !string.IsNullOrWhiteSpace(s)));

            var expiryHours = _appOptions.InvitationExpiryHours > 0 ? _appOptions.InvitationExpiryHours : 72;
            var baseUrl = string.IsNullOrWhiteSpace(_appOptions.FrontendBaseUrl)
                ? "http://localhost:4200"
                : _appOptions.FrontendBaseUrl.TrimEnd('/');

            var account = await _uow.Users.GetByIdAsync(userId, ct);
            var token = _tokenService?.CreateSetPasswordToken(
                new SetPasswordTokenSubject(
                    userId,
                    employee.Id,
                    employee.Email,
                    employee.EmployeeCode,
                    employeeName,
                    _tenantContext?.CompanyId,
                    _tenantContext?.Tenant?.Code,
                    companyName,
                    CredentialStamp.Compute(account?.PasswordHash)),
                TimeSpan.FromHours(expiryHours)) ?? string.Empty;

            setPasswordUrl = string.IsNullOrEmpty(token)
                ? $"{baseUrl}/set-password"
                : $"{baseUrl}/set-password?token={Uri.EscapeDataString(token)}";

            if (_emailSender is null)
            {
                return (false, "Email sender is not configured.", setPasswordUrl);
            }

            var resolvedRole = string.IsNullOrWhiteSpace(roleName) ? "Employee" : roleName.Trim();
            var safeCompany = WebUtility.HtmlEncode(companyName);
            var safeCode = WebUtility.HtmlEncode(employee.EmployeeCode);
            var safeName = WebUtility.HtmlEncode(employeeName);
            var safeEmail = WebUtility.HtmlEncode(employee.Email);
            var safeRole = WebUtility.HtmlEncode(resolvedRole);
            var safeUrl = WebUtility.HtmlEncode(setPasswordUrl);

            var htmlBody = $"""
                <div style="font-family: Arial, Helvetica, sans-serif; color: #1e293b; max-width: 560px; margin: 0 auto; border: 1px solid #e2e8f0; border-radius: 10px; overflow: hidden;">
                  <div style="background: #1e40af; color: #ffffff; padding: 18px 24px;">
                    <h2 style="margin: 0; font-size: 18px;">Welcome to {safeCompany}</h2>
                  </div>
                  <div style="padding: 20px 24px; background: #ffffff;">
                    <p style="margin: 0 0 16px; font-size: 14px;">Hello <strong>{safeName}</strong>, your onboarding is complete. Here are your account details:</p>
                    <table style="width: 100%; border-collapse: collapse; font-size: 14px; margin-bottom: 22px;">
                      <tr>
                        <td style="padding: 8px 12px; border: 1px solid #e2e8f0; background: #f8fafc; font-weight: 600; width: 40%;">Company Name</td>
                        <td style="padding: 8px 12px; border: 1px solid #e2e8f0;">{safeCompany}</td>
                      </tr>
                      <tr>
                        <td style="padding: 8px 12px; border: 1px solid #e2e8f0; background: #f8fafc; font-weight: 600;">Employee Code</td>
                        <td style="padding: 8px 12px; border: 1px solid #e2e8f0;">{safeCode}</td>
                      </tr>
                      <tr>
                        <td style="padding: 8px 12px; border: 1px solid #e2e8f0; background: #f8fafc; font-weight: 600;">Employee Name</td>
                        <td style="padding: 8px 12px; border: 1px solid #e2e8f0;">{safeName}</td>
                      </tr>
                      <tr>
                        <td style="padding: 8px 12px; border: 1px solid #e2e8f0; background: #f8fafc; font-weight: 600;">Email</td>
                        <td style="padding: 8px 12px; border: 1px solid #e2e8f0;">{safeEmail}</td>
                      </tr>
                      <tr>
                        <td style="padding: 8px 12px; border: 1px solid #e2e8f0; background: #f8fafc; font-weight: 600;">Role</td>
                        <td style="padding: 8px 12px; border: 1px solid #e2e8f0;">{safeRole}</td>
                      </tr>
                    </table>
                    <div style="text-align: center; margin-top: 8px;">
                      <a href="{safeUrl}" style="display: inline-block; padding: 12px 28px; background: #1e40af; color: #ffffff; text-decoration: none; border-radius: 8px; font-weight: 700; font-size: 14px;">Set Password</a>
                    </div>
                  </div>
                </div>
                """;

            var textBody =
                $"Welcome to {companyName}\n\n" +
                $"Company Name: {companyName}\n" +
                $"Employee Code: {employee.EmployeeCode}\n" +
                $"Employee Name: {employeeName}\n" +
                $"Email: {employee.Email}\n" +
                $"Role: {resolvedRole}\n\n" +
                $"Set Password: {setPasswordUrl}";

            var result = await _emailSender.SendAsync(
                new EmailMessage(
                    employee.Email,
                    $"Welcome to {companyName} - Onboarding Details",
                    htmlBody,
                    textBody),
                ct);

            if (!result.Delivered && !result.Simulated)
            {
                _logger?.LogWarning("Onboarding email delivery failed for {EmployeeCode}: {Error}", employee.EmployeeCode, result.Error);
                return (false, result.Error ?? "Email delivery failed.", setPasswordUrl);
            }

            return result.Delivered
                ? (true, null, setPasswordUrl)
                : (false, "Email sending is turned off, so no email was sent. Share the set-password link with the employee.", setPasswordUrl);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Unexpected error sending onboarding email for {EmployeeCode}.", employee.EmployeeCode);
            return (false, ex.Message, setPasswordUrl);
        }
    }
}
