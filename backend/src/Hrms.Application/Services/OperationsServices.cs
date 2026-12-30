using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;

namespace Hrms.Application.Services;

public sealed class CompanyService : ICompanyService
{
    private readonly IUnitOfWork _uow;
    private readonly IMasterUnitOfWork _masterUow;
    private readonly ITenantContext _tenantContext;
    private readonly ITenantResolutionService _tenantResolver;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _config;
    private readonly IGlobalEmailUniquenessService? _emailUniqueness;

    public CompanyService(
        IUnitOfWork uow,
        IMasterUnitOfWork masterUow,
        ITenantContext tenantContext,
        ITenantResolutionService tenantResolver,
        Microsoft.Extensions.Configuration.IConfiguration config,
        IGlobalEmailUniquenessService? emailUniqueness = null)
    {
        _uow = uow;
        _masterUow = masterUow;
        _tenantContext = tenantContext;
        _tenantResolver = tenantResolver;
        _config = config;
        _emailUniqueness = emailUniqueness;
    }

    public async Task<CompanySettingsDto> GetAsync(CancellationToken ct = default)
    {
        var settings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);

        if (settings is null)
        {
            var companyId = _tenantContext.CompanyId;
            var masterComp = companyId.HasValue
                ? await _masterUow.Companies.GetByIdAsync(companyId.Value, ct)
                : await _masterUow.Companies.GetDefaultAsync(ct);

            settings = new CompanySettings
            {
                CompanyName = masterComp?.Name ?? "HR Nexus",
                HrEmail = masterComp?.ContactEmail ?? masterComp?.AdminEmail ?? "admin@hrnexus.com",
                TimeZone = masterComp?.TimeZone ?? string.Empty,
                LogoUrl = masterComp?.LogoUrl
            };
            await _uow.CompanySettings.AddAsync(settings, ct);
            await _uow.SaveChangesAsync(ct);
        }

        return ToDto(settings);
    }

    public async Task<CompanySettingsDto> UpdateAsync(SaveCompanySettingsRequest request, CancellationToken ct = default)
    {
        var companyId = _tenantContext.CompanyId;
        var masterComp = companyId.HasValue
            ? await _masterUow.Companies.GetByIdAsync(companyId.Value, ct)
            : await _masterUow.Companies.GetDefaultAsync(ct);

        var normalizedHrEmail = string.IsNullOrWhiteSpace(request.HrEmail)
            ? string.Empty
            : request.HrEmail.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(normalizedHrEmail) &&
            _emailUniqueness is not null &&
            !string.Equals(masterComp?.ContactEmail?.Trim(), normalizedHrEmail, StringComparison.OrdinalIgnoreCase))
        {
            var conflict = await _emailUniqueness.FindConflictAsync(
                normalizedHrEmail,
                masterComp?.Id,
                EmailCheckScope.OtherTenantsOnly,
                ct);
            if (conflict is not null)
            {
                throw new ConflictException(
                    $"Email '{normalizedHrEmail}' is already registered in another organization. Each email must be unique across all tenants and associated with one role only.");
            }
        }

        var settings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);

        if (settings is null)
        {
            settings = new CompanySettings();
            Apply(settings, request);
            await _uow.CompanySettings.AddAsync(settings, ct);
        }
        else
        {
            Apply(settings, request);
            _uow.CompanySettings.Update(settings);
        }

        await _uow.SaveChangesAsync(ct);

        // Synchronize central currency to all existing employees in this tenant
        if (!string.IsNullOrWhiteSpace(settings.PayrollCurrency))
        {
            try
            {
                var employees = await _uow.Employees.ListAsync(ct);
                foreach (var emp in employees)
                {
                    emp.Currency = settings.PayrollCurrency;
                    _uow.Employees.Update(emp);
                }
                await _uow.SaveChangesAsync(ct);
            }
            catch
            {
                // Non-fatal if employee sync fails
            }
        }

        // Single write path: Synchronize Master DB Company entity and invalidate cache
        if (masterComp != null)
        {
            masterComp.Name = settings.CompanyName;
            masterComp.ContactEmail = string.IsNullOrWhiteSpace(normalizedHrEmail) ? null : normalizedHrEmail;
            masterComp.TimeZone = settings.TimeZone;
            masterComp.LogoUrl = settings.LogoUrl;
            _masterUow.Companies.Update(masterComp);
            await _masterUow.SaveChangesAsync(ct);

            _tenantResolver.InvalidateCache(masterComp.Id, masterComp.Code);
        }

        return ToDto(settings);
    }

    public async Task<string> UploadLogoAsync(Stream stream, string fileName, string contentType, long length, CancellationToken ct = default)
    {
        if (!_tenantContext.CompanyId.HasValue)
        {
            throw new ForbiddenException("Company context is required to update the company logo.");
        }

        if (length <= 0)
        {
            throw new ValidationException("Logo file cannot be empty.");
        }

        if (length > 2 * 1024 * 1024)
        {
            throw new ValidationException("File size exceeds the 2MB limit.");
        }

        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg"))
        {
            throw new ValidationException("Invalid file type. Allowed formats are PNG and JPG (up to 2MB).");
        }

        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();

        // Validate magic numbers / signatures
        if (ext == ".png")
        {
            if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != 0x50 || bytes[2] != 0x4E || bytes[3] != 0x47)
            {
                throw new ValidationException("The uploaded file is not a valid PNG image.");
            }
        }
        else if (ext is ".jpg" or ".jpeg")
        {
            if (bytes.Length < 3 || bytes[0] != 0xFF || bytes[1] != 0xD8 || bytes[2] != 0xFF)
            {
                throw new ValidationException("The uploaded file is not a valid JPEG image.");
            }
        }
        else if (ext == ".webp")
        {
            if (bytes.Length < 12 || bytes[0] != 0x52 || bytes[1] != 0x49 || bytes[2] != 0x46 || bytes[3] != 0x46 ||
                bytes[8] != 0x57 || bytes[9] != 0x45 || bytes[10] != 0x42 || bytes[11] != 0x50)
            {
                throw new ValidationException("The uploaded file is not a valid WebP image.");
            }
        }
        else if (ext == ".svg")
        {
            if (!Hrms.Application.Common.SvgSanitizer.TrySanitize(bytes, out var sanitized))
            {
                throw new ValidationException("The uploaded SVG is malformed or contains unsupported script elements.");
            }
            bytes = sanitized;
        }

        var tenantCode = _tenantContext.Tenant?.Code ?? "default";
        var slug = Hrms.Application.Common.Tenancy.TenantNaming.SlugifyCode(tenantCode);

        var webRoot = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        var targetFolder = Path.Combine(webRoot, "uploads", "tenants", slug);
        Directory.CreateDirectory(targetFolder);

        var savedFileName = $"logo_{DateTime.UtcNow:yyyyMMddHHmmssfff}{ext}";
        var targetPath = Path.Combine(targetFolder, savedFileName);
        await File.WriteAllBytesAsync(targetPath, bytes, ct);

        // Upload to Cloudinary for global CDN distribution
        var cloudName = _config["Cloudinary:CloudName"];
        var apiKey = _config["Cloudinary:ApiKey"];
        var apiSecret = _config["Cloudinary:ApiSecret"];

        var cloudinaryUrl = await Hrms.Application.Common.CloudinaryUploader.UploadAsync(
            bytes, savedFileName, $"hrms-logos/{slug}", cloudName, apiKey, apiSecret, ct);

        var publicUrl = !string.IsNullOrWhiteSpace(cloudinaryUrl)
            ? cloudinaryUrl
            : $"/uploads/tenants/{slug}/{savedFileName}";

        // Single write path: Update CompanySettings in tenant DB
        var settings = await _uow.CompanySettings.FirstOrDefaultAsync(
            _uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);

        // Delete previous logo file if exists
        var previousLogo = settings?.LogoUrl;
        if (!string.IsNullOrWhiteSpace(previousLogo) && previousLogo.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var relPath = previousLogo.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                var oldFilePath = Path.Combine(webRoot, relPath);
                if (File.Exists(oldFilePath) && !string.Equals(oldFilePath, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(oldFilePath);
                }
            }
            catch
            {
                // Best effort cleanup
            }
        }

        if (settings is null)
        {
            settings = new CompanySettings { LogoUrl = publicUrl };
            await _uow.CompanySettings.AddAsync(settings, ct);
        }
        else
        {
            settings.LogoUrl = publicUrl;
            _uow.CompanySettings.Update(settings);
        }
        await _uow.SaveChangesAsync(ct);

        // Single write path: Update Master DB owning Company entity & invalidate cache
        var companyId = _tenantContext.CompanyId.Value;
        var masterComp = await _masterUow.Companies.GetByIdAsync(companyId, ct);

        if (masterComp != null)
        {
            masterComp.LogoUrl = publicUrl;
            _masterUow.Companies.Update(masterComp);
            await _masterUow.SaveChangesAsync(ct);

            _tenantResolver.InvalidateCache(masterComp.Id, masterComp.Code);
        }

        return publicUrl;
    }

    private static void Apply(CompanySettings settings, SaveCompanySettingsRequest request)
    {
        settings.CompanyName = request.CompanyName.Trim();
        settings.HrEmail = request.HrEmail.Trim();
        settings.TimeZone = string.IsNullOrWhiteSpace(request.TimeZone) ? string.Empty : request.TimeZone.Trim();
        settings.TradeLicense = request.TradeLicense?.Trim() ?? string.Empty;
        settings.Trn = request.Trn?.Trim() ?? string.Empty;
        settings.Industry = string.IsNullOrWhiteSpace(request.Industry) ? "Technology" : request.Industry.Trim();
        settings.FoundedYear = request.FoundedYear ?? 2018;
        settings.Website = request.Website?.Trim() ?? string.Empty;
        settings.Address = request.Address?.Trim() ?? string.Empty;
        // State came later, so a caller that does not know it must not wipe it.
        settings.CountryCode = LocationCodes.Resolve(request.CountryCode, request.Country, settings.Country, settings.CountryCode);
        settings.StateCode = LocationCodes.Resolve(request.StateCode, request.State ?? settings.State, settings.State, settings.StateCode);
        if (request.State is not null) settings.State = string.IsNullOrWhiteSpace(request.State) ? null : request.State.Trim();
        settings.City = request.City?.Trim() ?? string.Empty;
        settings.Country = request.Country?.Trim() ?? string.Empty;
        settings.Phone = request.Phone?.Trim() ?? string.Empty;
        settings.PayrollCurrency = string.IsNullOrWhiteSpace(request.PayrollCurrency) ? "INR" : request.PayrollCurrency.Trim();
        settings.TaxNumberLabel = string.IsNullOrWhiteSpace(request.TaxNumberLabel) ? "Tax Number" : request.TaxNumberLabel.Trim();
        settings.RegistrationNumberLabel = string.IsNullOrWhiteSpace(request.RegistrationNumberLabel) ? "Registration Number" : request.RegistrationNumberLabel.Trim();
        settings.LogoUrl = string.IsNullOrWhiteSpace(request.LogoUrl) ? null : request.LogoUrl.Trim();
        if (request.WorkingDaysPerWeek.HasValue && request.WorkingDaysPerWeek.Value >= 1.0m && request.WorkingDaysPerWeek.Value <= 7.0m)
        {
            settings.WorkingDaysPerWeek = request.WorkingDaysPerWeek.Value;
        }

        // Only screens that show the location send this, so saving elsewhere can't wipe it.
        if (request.UpdateOfficeLocation)
        {
            if (request.OfficeLatitude.HasValue != request.OfficeLongitude.HasValue)
            {
                throw new ValidationException("Enter both latitude and longitude for the office, or leave both empty.");
            }
            settings.OfficeLatitude = request.OfficeLatitude;
            settings.OfficeLongitude = request.OfficeLongitude;
            settings.OfficeRadiusMeters = request.OfficeLatitude.HasValue ? request.OfficeRadiusMeters : null;
        }
    }

    private static CompanySettingsDto ToDto(CompanySettings s) => new(
        s.CompanyName,
        s.TradeLicense,
        s.Trn,
        s.Industry,
        s.FoundedYear,
        s.Website,
        s.Address,
        s.City,
        s.Country,
        s.Phone,
        s.HrEmail,
        s.PayrollCurrency,
        s.LogoUrl,
        s.TimeZone,
        s.TaxNumberLabel,
        s.RegistrationNumberLabel,
        s.WorkingDaysPerWeek,
        s.OfficeLatitude,
        s.OfficeLongitude,
        s.OfficeRadiusMeters,
        s.State,
        s.CountryCode,
        s.StateCode);
}

public sealed class TaskService : ITaskService
{
    private readonly IUnitOfWork _uow;
    private readonly ICurrentUser _currentUser;

    public TaskService(IUnitOfWork uow, ICurrentUser currentUser)
    {
        _uow = uow;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<TaskDto>> ListAsync(Guid? employeeId, CancellationToken ct = default)
    {
        var query = _uow.Tasks.Query();
        employeeId = _currentUser.SelfServiceScope() ?? employeeId;

        if (employeeId is { } id && (id != Guid.Empty || _currentUser.IsSelfServiceOnly()))
        {
            query = query.Where(t => t.EmployeeId == id);
        }

        var items = await _uow.Tasks.ToListAsync(
            query.OrderBy(t => t.DueDate).Select(t => new
            {
                t.Id,
                t.EmployeeId,
                EmployeeName = t.Employee!.FirstName + " " + t.Employee.LastName,
                t.Title,
                t.Description,
                t.DueDate,
                t.Status,
                t.Priority,
                t.AssignedBy,
            }),
            ct);

        return items.Select(t => new TaskDto(
            t.Id,
            t.EmployeeId,
            t.EmployeeName,
            t.Title,
            t.Description,
            t.DueDate,
            Formatting.ShortDate(t.DueDate),
            t.Status.ToString(),
            t.Priority.ToString(),
            t.AssignedBy)).ToList();
    }

    public async Task<TaskDto> CreateAsync(CreateTaskRequest request, CancellationToken ct = default)
    {
        var employeeId = await ResolveEmployeeIdAsync(request.EmployeeId, ct);

        var task = new TaskItem
        {
            EmployeeId = employeeId,
            Title = request.Title.Trim(),
            Description = request.Description,
            DueDate = request.DueDate,
            Status = TaskItemStatus.Pending,
            Priority = request.Priority,
            AssignedBy = string.IsNullOrWhiteSpace(request.AssignedBy) ? "Self" : request.AssignedBy.Trim(),
        };

        await _uow.Tasks.AddAsync(task, ct);
        await _uow.SaveChangesAsync(ct);

        var loaded = await ListAsync(employeeId, ct);
        return loaded.First(t => t.Id == task.Id);
    }

    public async Task<TaskDto> UpdateStatusAsync(Guid id, TaskItemStatus status, CancellationToken ct = default)
    {
        var task = await _uow.Tasks.GetByIdAsync(id, ct)
                   ?? throw NotFoundException.For("Task", id);
        _currentUser.EnsureCanAccessEmployee(task.EmployeeId);

        task.Status = status;
        _uow.Tasks.Update(task);
        await _uow.SaveChangesAsync(ct);

        var emp = task.EmployeeId != Guid.Empty ? await _uow.Employees.GetByIdAsync(task.EmployeeId, ct) : null;
        var empName = emp != null ? $"{emp.FirstName} {emp.LastName}".Trim() : "You";

        return new TaskDto(
            task.Id,
            task.EmployeeId,
            empName,
            task.Title,
            task.Description,
            task.DueDate,
            Formatting.ShortDate(task.DueDate),
            task.Status.ToString(),
            task.Priority.ToString(),
            task.AssignedBy);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var task = await _uow.Tasks.GetByIdAsync(id, ct)
                   ?? throw NotFoundException.For("Task", id);
        _currentUser.EnsureCanAccessEmployee(task.EmployeeId);

        _uow.Tasks.Remove(task);
        await _uow.SaveChangesAsync(ct);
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
}

public sealed class PerformanceService : IPerformanceService
{
    private readonly IUnitOfWork _uow;

    public PerformanceService(IUnitOfWork uow)
    {
        _uow = uow;
    }

    public async Task<PerformanceReviewDto> GetForEmployeeAsync(Guid employeeId, CancellationToken ct = default)
    {
        var review = await _uow.PerformanceReviews.GetLatestForEmployeeAsync(employeeId, ct)
                     ?? throw new NotFoundException("No performance review has been recorded for this employee yet.");

        return ToDto(review);
    }

    public async Task<IReadOnlyList<PerformanceReviewDto>> ListAsync(CancellationToken ct = default)
    {
        var reviews = await _uow.PerformanceReviews.ListWithDetailsAsync(ct);
        return reviews.Select(ToDto).ToList();
    }

    private static PerformanceReviewDto ToDto(PerformanceReview review)
    {
        var name = review.Employee is null
            ? "—"
            : $"{review.Employee.FirstName} {review.Employee.LastName}".Trim();

        return new PerformanceReviewDto(
            review.Id,
            review.EmployeeId,
            name,
            review.Period,
            review.OverallRating,
            review.GoalsAchieved,
            review.GoalsTotal,
            review.FeedbackScore,
            review.Rank,
            review.Metrics.OrderBy(m => m.Name).Select(m => new PerformanceMetricDto(m.Name, m.Score)).ToList(),
            review.Feedbacks
                .OrderByDescending(f => f.Date)
                .Select(f => new PerformanceFeedbackDto(
                    f.FromName,
                    f.FromRole,
                    f.Message,
                    Formatting.FullDate(f.Date),
                    f.Rating))
                .ToList());
    }
}
