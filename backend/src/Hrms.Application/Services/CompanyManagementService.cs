using System.Net;
using Hrms.Application.Abstractions.Notifications;
using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.Common.Tenancy;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrms.Application.Services;

/// <summary>
/// Super Admin company management. Owns the idempotent provisioning workflow: create the
/// company record, provision a dedicated database, bootstrap the schema, create the admin
/// login and send the activation invitation.
/// </summary>
public sealed class CompanyManagementService : ICompanyManagementService
{
    private const string StepName = "database-name";
    private const string StepCreate = "create-database";
    private const string StepBootstrap = "bootstrap";
    private const string StepInvitation = "invitation";
    private const string StepEmail = "email";
    private const string StepActivate = "activate";

    private readonly IMasterUnitOfWork _master;
    private readonly ITenantDatabaseService _tenantDb;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IEmailSender _emailSender;
    private readonly AppOptions _app;
    private readonly ILogger<CompanyManagementService> _logger;
    private readonly ITenantResolutionService? _tenantResolver;
    private readonly IGlobalEmailUniquenessService _emailUniqueness;

    public CompanyManagementService(
        IMasterUnitOfWork master,
        ITenantDatabaseService tenantDb,
        IPasswordHasher passwordHasher,
        IEmailSender emailSender,
        IOptions<AppOptions> app,
        ILogger<CompanyManagementService> logger,
        ITenantResolutionService? tenantResolver = null,
        IGlobalEmailUniquenessService? emailUniqueness = null)
    {
        _master = master;
        _tenantDb = tenantDb;
        _passwordHasher = passwordHasher;
        _emailSender = emailSender;
        _app = app.Value;
        _logger = logger;
        _tenantResolver = tenantResolver;
        _emailUniqueness = emailUniqueness ?? new GlobalEmailUniquenessService(master, tenantDb);
    }

    public async Task<IReadOnlyList<CompanyListItemDto>> ListAsync(string? search, CancellationToken ct = default)
    {
        var companies = await _master.Companies.ListAsync(search, ct);
        var invitations = await _master.Invitations.ToListAsync(_master.Invitations.Query(), ct);
        var latestByCompany = invitations
            .GroupBy(i => i.CompanyId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(i => i.CreatedAtUtc).First());

        return companies
            .Select(c =>
            {
                latestByCompany.TryGetValue(c.Id, out var invitation);
                return ToListItem(c, invitation);
            })
            .ToList();
    }

    public async Task<CompanyDetailDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        var company = await _master.Companies.GetByIdAsync(id, ct)
                      ?? throw NotFoundException.For("Company", id);

        var invitation = await _master.Invitations.GetLatestForCompanyAsync(id, ct);
        var logs = await _master.ProvisioningLogs.ToListAsync(
            _master.ProvisioningLogs.Query().Where(l => l.CompanyId == id).OrderBy(l => l.OccurredAtUtc),
            ct);

        IReadOnlyList<CompanyEmployeeSummaryDto> employees = Array.Empty<CompanyEmployeeSummaryDto>();
        if (!string.IsNullOrWhiteSpace(company.DatabaseName))
        {
            try
            {
                employees = await _tenantDb.GetEmployeesAsync(company.DatabaseName, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load employees for tenant database {DbName}", company.DatabaseName);
            }
        }

        return ToDetail(company, invitation, logs, employees);
    }

    public async Task<IReadOnlyList<CompanyEmployeeSummaryDto>> SearchEmployeesAsync(Guid id, string? search, CancellationToken ct = default)
    {
        var company = await _master.Companies.GetByIdAsync(id, ct)
                      ?? throw NotFoundException.For("Company", id);
        if (string.IsNullOrWhiteSpace(company.DatabaseName)) return Array.Empty<CompanyEmployeeSummaryDto>();

        var employees = await _tenantDb.GetEmployeesAsync(company.DatabaseName, ct);
        return employees.Matching(search, e => e.FullName, e => e.EmployeeCode, e => e.Email, e => e.Department, e => e.Designation);
    }

    public async Task<CompanyProvisioningResultDto> CreateAsync(CreateCompanyRequest request, CancellationToken ct = default)
    {
        var name = request.Name.Trim();
        if (name.Length == 0)
        {
            throw new ValidationException("Company name is required.");
        }

        var existing = await _master.Companies.ListAsync(null, ct);
        var codes = new HashSet<string>(existing.Select(c => c.Code), StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(request.Code))
        {
            var requested = TenantNaming.SlugifyCode(request.Code);
            if (codes.Contains(requested))
            {
                throw new ConflictException($"Company code '{requested}' is already in use.");
            }
        }

        var code = TenantNaming.GenerateCode(request.Code, name, codes.Contains);
        var adminEmail = request.AdminEmail.Trim().ToLowerInvariant();
        var contactEmail = string.IsNullOrWhiteSpace(request.ContactEmail) ? null : request.ContactEmail.Trim().ToLowerInvariant();

        await EnsureEmailUniqueAsync(adminEmail, excludeCompanyId: null, EmailCheckScope.AllTenants, ct);
        if (!string.IsNullOrWhiteSpace(contactEmail) &&
            !string.Equals(contactEmail, adminEmail, StringComparison.OrdinalIgnoreCase))
        {
            await EnsureEmailUniqueAsync(contactEmail, excludeCompanyId: null, EmailCheckScope.AllTenants, ct);
        }

        var company = new Company
        {
            Name = name,
            Code = code,
            AdminFullName = request.AdminFullName.Trim(),
            AdminEmail = adminEmail,
            ContactName = string.IsNullOrWhiteSpace(request.ContactName) ? null : request.ContactName.Trim(),
            ContactEmail = contactEmail,
            TimeZone = string.IsNullOrWhiteSpace(request.TimeZone) ? "UTC" : request.TimeZone.Trim(),
            LogoUrl = string.IsNullOrWhiteSpace(request.LogoUrl) ? null : request.LogoUrl.Trim(),
            Status = CompanyStatus.Provisioning,
        };

        await _master.Companies.AddAsync(company, ct);
        await _master.SaveChangesAsync(ct);

        return await ProvisionAsync(company, ct);
    }

    public async Task<CompanyDetailDto> UpdateAsync(Guid id, UpdateCompanyRequest request, CancellationToken ct = default)
    {
        var company = await _master.Companies.GetByIdAsync(id, ct)
                      ?? throw NotFoundException.For("Company", id);

        var oldCode = company.Code;
        var oldAdminEmail = company.AdminEmail.Trim().ToLowerInvariant();
        var newAdminEmail = oldAdminEmail;

        if (!string.IsNullOrWhiteSpace(request.AdminEmail))
        {
            newAdminEmail = request.AdminEmail.Trim().ToLowerInvariant();
            if (!System.Text.RegularExpressions.Regex.IsMatch(newAdminEmail, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
            {
                throw new ValidationException("Please provide a valid administrator email address.");
            }

            if (!string.Equals(oldAdminEmail, newAdminEmail, StringComparison.OrdinalIgnoreCase))
            {
                await EnsureEmailUniqueAsync(newAdminEmail, excludeCompanyId: company.Id, EmailCheckScope.OtherTenantsOnly, ct);
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Name)) company.Name = request.Name.Trim();
        if (!string.IsNullOrWhiteSpace(request.AdminFullName)) company.AdminFullName = request.AdminFullName.Trim();
        if (request.ContactName is not null) company.ContactName = string.IsNullOrWhiteSpace(request.ContactName) ? null : request.ContactName.Trim();
        if (request.ContactEmail is not null)
        {
            var contactEmail = string.IsNullOrWhiteSpace(request.ContactEmail) ? null : request.ContactEmail.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(contactEmail) &&
                !string.Equals(company.ContactEmail?.Trim(), contactEmail, StringComparison.OrdinalIgnoreCase))
            {
                await EnsureEmailUniqueAsync(contactEmail, excludeCompanyId: company.Id, EmailCheckScope.OtherTenantsOnly, ct);
            }
            company.ContactEmail = contactEmail;
        }
        if (request.TimeZone is not null) company.TimeZone = string.IsNullOrWhiteSpace(request.TimeZone) ? "UTC" : request.TimeZone.Trim();
        if (request.LogoUrl is not null) company.LogoUrl = string.IsNullOrWhiteSpace(request.LogoUrl) ? null : request.LogoUrl.Trim();
        company.AdminEmail = newAdminEmail;
        var adminEmailChanged = !string.Equals(oldAdminEmail, company.AdminEmail, StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(company.DatabaseName))
        {
            var resetPasswordHash = adminEmailChanged
                ? _passwordHasher.Hash($"invite:{Guid.NewGuid():N}:{Guid.NewGuid():N}")
                : null;

            await _tenantDb.SyncCompanyMetadataAsync(
                company.DatabaseName,
                oldAdminEmail,
                company.AdminEmail,
                company.AdminFullName,
                company.Name,
                company.ContactEmail,
                company.TimeZone,
                company.LogoUrl,
                company.IsDefault,
                resetPasswordHash,
                ct);
        }

        _master.Companies.Update(company);
        await _master.SaveChangesAsync(ct);

        string? activationUrl = null;
        if (adminEmailChanged)
        {
            if (!string.IsNullOrWhiteSpace(company.DatabaseName))
            {
                await ExpirePendingInvitationsAsync(company.Id, ct);

                var (invitation, token) = await CreateInvitationAsync(company, isResend: true, ct);
                activationUrl = BuildActivationUrl(token, company.Code);
                await DeliverInvitationAsync(company, invitation, activationUrl, ct, isPasswordReset: true);
            }
            else
            {
                var openInvitations = await _master.Invitations.ToListAsync(
                    _master.Invitations.Query().Where(i => i.CompanyId == company.Id && i.Status != InvitationStatus.Accepted),
                    ct);
                foreach (var inv in openInvitations)
                {
                    inv.Email = company.AdminEmail;
                    _master.Invitations.Update(inv);
                }
                if (openInvitations.Count > 0)
                {
                    await _master.SaveChangesAsync(ct);
                }
            }
        }

        _tenantResolver?.InvalidateCache(company.Id, company.Code);
        if (!string.Equals(oldCode, company.Code, StringComparison.OrdinalIgnoreCase))
        {
            _tenantResolver?.InvalidateCache(company.Id, oldCode);
        }

        var detail = await GetAsync(id, ct);
        return activationUrl is null ? detail : detail with { ActivationUrl = activationUrl };
    }

    public async Task<CompanyDetailDto> ActivateAsync(Guid id, CancellationToken ct = default)
    {
        var company = await _master.Companies.GetByIdAsync(id, ct)
                      ?? throw NotFoundException.For("Company", id);

        if (string.IsNullOrWhiteSpace(company.DatabaseName))
        {
            throw new ValidationException("The company database has not been provisioned yet. Run the provisioning workflow first.");
        }

        company.Status = CompanyStatus.Active;
        company.SuspendedAtUtc = null;
        company.LastProvisioningError = null;
        _master.Companies.Update(company);
        await _master.SaveChangesAsync(ct);

        _tenantResolver?.InvalidateCache(company.Id, company.Code);

        return await GetAsync(id, ct);
    }

    public async Task<CompanyDetailDto> SuspendAsync(Guid id, CancellationToken ct = default)
    {
        var company = await _master.Companies.GetByIdAsync(id, ct)
                      ?? throw NotFoundException.For("Company", id);

        if (company.IsDefault)
        {
            throw new ValidationException("The default company cannot be suspended.");
        }

        company.Status = CompanyStatus.Suspended;
        company.SuspendedAtUtc = DateTime.UtcNow;
        _master.Companies.Update(company);
        await _master.SaveChangesAsync(ct);

        _tenantResolver?.InvalidateCache(company.Id, company.Code);

        return await GetAsync(id, ct);
    }

    public async Task<CompanyProvisioningResultDto> RetryProvisioningAsync(Guid id, CancellationToken ct = default)
    {
        var company = await _master.Companies.GetByIdAsync(id, ct)
                      ?? throw NotFoundException.For("Company", id);

        return await ProvisionAsync(company, ct);
    }

    public async Task<ResendInvitationResponse> ResendInvitationAsync(Guid id, CancellationToken ct = default)
    {
        var company = await _master.Companies.GetByIdAsync(id, ct)
                      ?? throw NotFoundException.For("Company", id);

        if (string.IsNullOrWhiteSpace(company.DatabaseName))
        {
            throw new ValidationException("The company database has not been provisioned yet.");
        }

        await ExpirePendingInvitationsAsync(company.Id, ct);

        var (invitation, token) = await CreateInvitationAsync(company, isResend: true, ct);
        var activationUrl = BuildActivationUrl(token, company.Code);
        await DeliverInvitationAsync(company, invitation, activationUrl, ct);

        return new ResendInvitationResponse(
            invitation.Status.ToString(),
            // Also given when the email failed: the earlier link has just been cancelled, so this is the only one that works.
            activationUrl,
            invitation.LastError);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var company = await _master.Companies.GetByIdAsync(id, ct)
                      ?? throw NotFoundException.For("Company", id);

        if (company.IsDefault)
        {
            throw new ValidationException("The default company cannot be deleted.");
        }

        if (!string.IsNullOrWhiteSpace(company.DatabaseName))
        {
            try
            {
                await _tenantDb.DropDatabaseAsync(company.DatabaseName, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to drop tenant database {DbName} while deleting company {CompanyId}.", company.DatabaseName, id);
            }
        }

        var invitations = await _master.Invitations.ToListAsync(
            _master.Invitations.Query().Where(i => i.CompanyId == id), ct);
        foreach (var inv in invitations)
        {
            _master.Invitations.Remove(inv);
        }

        var logs = await _master.ProvisioningLogs.ToListAsync(
            _master.ProvisioningLogs.Query().Where(l => l.CompanyId == id), ct);
        foreach (var log in logs)
        {
            _master.ProvisioningLogs.Remove(log);
        }

        _master.Companies.Remove(company);
        await _master.SaveChangesAsync(ct);

        _tenantResolver?.InvalidateCache(company.Id, company.Code);
    }

    // ── Provisioning workflow ──

    private async Task<CompanyProvisioningResultDto> ProvisionAsync(Company company, CancellationToken ct)
    {
        var dbReady = false;
        var adminCreated = false;
        string? activationUrl = null;
        CompanyInvitation? invitation = null;

        try
        {
            company.Status = CompanyStatus.Provisioning;
            _master.Companies.Update(company);
            await _master.SaveChangesAsync(ct);

            // 1. Database name — generated once, never regenerated on retry.
            if (string.IsNullOrWhiteSpace(company.DatabaseName))
            {
                var others = await _master.Companies.ListAsync(null, ct);
                var taken = new HashSet<string>(
                    others.Where(c => c.Id != company.Id && c.DatabaseName is not null).Select(c => c.DatabaseName!),
                    StringComparer.OrdinalIgnoreCase);

                company.DatabaseName = TenantNaming.GenerateDatabaseName(company.Name, company.Id, taken.Contains);
                _master.Companies.Update(company);
                await _master.SaveChangesAsync(ct);
            }

            await LogAsync(company.Id, StepName, true, company.DatabaseName, ct);

            // 2. Create the database and apply the schema migrations only (idempotent).
            await _tenantDb.ProvisionSchemaAsync(company.DatabaseName!, ct);
            dbReady = await _tenantDb.DatabaseExistsAsync(company.DatabaseName!, ct);
            await LogAsync(company.Id, StepCreate, dbReady, dbReady ? "Schema applied." : "Database not reachable.", ct);

            if (!dbReady)
            {
                throw new InvalidOperationException("The tenant database could not be created.");
            }

            // 3. Bootstrap schema defaults + the initial admin login.
            var bootstrap = new TenantBootstrap(
                company.Name,
                company.AdminEmail,
                company.AdminFullName,
                // Unusable random password — the account only becomes usable after activation.
                _passwordHasher.Hash($"invite:{Guid.NewGuid():N}:{Guid.NewGuid():N}"),
                LogoUrl: company.LogoUrl);

            await _tenantDb.BootstrapAsync(company.DatabaseName!, bootstrap, ct);
            adminCreated = await _tenantDb.FindUserByEmailAsync(company.DatabaseName!, company.AdminEmail, ct) is not null;
            await LogAsync(company.Id, StepBootstrap, adminCreated, adminCreated ? "Admin login created." : "Admin login missing.", ct);

            if (!adminCreated)
            {
                throw new InvalidOperationException("The company administrator login could not be created.");
            }

            // 4. Invitation (reuses any pending one so retries are safe).
            var created = await CreateInvitationAsync(company, isResend: false, ct);
            invitation = created.Invitation;
            activationUrl = BuildActivationUrl(created.Token, company.Code);
            await LogAsync(company.Id, StepInvitation, true, invitation.Status.ToString(), ct);

            // 5. Email (best-effort: never blocks the company becoming active).
            await DeliverInvitationAsync(company, invitation, activationUrl, ct);

            // 6. Mark active only once the database + admin + invitation exist.
            company.Status = CompanyStatus.Active;
            company.ProvisionedAtUtc = DateTime.UtcNow;
            company.LastProvisioningError = null;
            _master.Companies.Update(company);
            await _master.SaveChangesAsync(ct);
            _tenantResolver?.InvalidateCache(company.Id, company.Code);
            await LogAsync(company.Id, StepActivate, true, "Company activated.", ct);

            return new CompanyProvisioningResultDto(
                company.Id,
                company.Status.ToString(),
                company.DatabaseName,
                dbReady,
                adminCreated,
                invitation.Status.ToString(),
                activationUrl,
                null);
        }
        catch (Exception ex)
        {
            var message = Sensitive.Redact(ex.Message);
            _logger.LogError(ex, "Provisioning failed for company {CompanyId}", company.Id);

            company.Status = CompanyStatus.Failed;
            company.LastProvisioningError = message;
            _master.Companies.Update(company);
            await _master.SaveChangesAsync(ct);
            _tenantResolver?.InvalidateCache(company.Id, company.Code);
            await LogAsync(company.Id, "provisioning", false, message, ct);

            return new CompanyProvisioningResultDto(
                company.Id,
                company.Status.ToString(),
                company.DatabaseName,
                dbReady,
                adminCreated,
                invitation?.Status.ToString() ?? InvitationStatus.Pending.ToString(),
                null,
                message);
        }
    }

    private async Task<(CompanyInvitation Invitation, string Token)> CreateInvitationAsync(
        Company company,
        bool isResend,
        CancellationToken ct)
    {
        var token = TenantNaming.CreateToken();

        var invitation = isResend ? null : await _master.Invitations.GetOpenForCompanyAsync(company.Id, ct);
        if (invitation is null)
        {
            invitation = new CompanyInvitation { CompanyId = company.Id, ResentCount = isResend ? 1 : 0 };
            await _master.Invitations.AddAsync(invitation, ct);
        }
        else if (isResend)
        {
            invitation.ResentCount++;
        }

        invitation.Email = company.AdminEmail;
        invitation.TokenHash = TenantNaming.HashToken(token);
        invitation.ExpiresAtUtc = DateTime.UtcNow.AddHours(_app.InvitationExpiryHours);
        invitation.Status = InvitationStatus.Pending;
        invitation.SentAtUtc = null;
        invitation.AcceptedAtUtc = null;
        invitation.LastError = null;
        await _master.SaveChangesAsync(ct);

        return (invitation, token);
    }

    private async Task ExpirePendingInvitationsAsync(Guid companyId, CancellationToken ct)
    {
        var pending = await _master.Invitations.ToListAsync(
            _master.Invitations.Query().Where(i => i.CompanyId == companyId && i.Status != InvitationStatus.Accepted),
            ct);

        foreach (var invitation in pending)
        {
            invitation.Status = InvitationStatus.Expired;
            _master.Invitations.Update(invitation);
        }

        if (pending.Count > 0)
        {
            await _master.SaveChangesAsync(ct);
        }
    }

    private async Task DeliverInvitationAsync(
        Company company,
        CompanyInvitation invitation,
        string activationUrl,
        CancellationToken ct,
        bool isPasswordReset = false)
    {
        var result = await SendInvitationEmailAsync(company, activationUrl, ct, isPasswordReset);

        invitation.SentAtUtc = DateTime.UtcNow;
        if (result.Delivered || result.Simulated)
        {
            invitation.Status = InvitationStatus.Sent;
            invitation.LastError = null;
        }
        else
        {
            invitation.Status = InvitationStatus.Failed;
            invitation.LastError = Sensitive.Redact(result.Error);
        }

        _master.Invitations.Update(invitation);
        await _master.SaveChangesAsync(ct);
        await LogAsync(company.Id, StepEmail, result.Delivered || result.Simulated, invitation.Status.ToString(), ct);
    }

    private async Task<EmailResult> SendInvitationEmailAsync(
        Company company,
        string activationUrl,
        CancellationToken ct,
        bool isPasswordReset = false)
    {
        var intro = isPasswordReset
            ? $"<p>Your administrator login email for <strong>{WebUtility.HtmlEncode(company.Name)}</strong> has been updated to <strong>{WebUtility.HtmlEncode(company.AdminEmail)}</strong>.</p>"
            : $"<p>The HR portal for <strong>{WebUtility.HtmlEncode(company.Name)}</strong> is ready.</p>";
        var actionPrompt = isPasswordReset
            ? "<p>Use the password reset link below to set a password and sign in with your new email address:</p>"
            : "<p>Set your password to activate your account:</p>";
        var linkLabel = isPasswordReset ? "Set your password" : "Activate your account";
        var subject = isPasswordReset
            ? $"Reset your {company.Name} administrator password"
            : $"Your {company.Name} HR portal account";

        var body = $"""
            <p>Hello {WebUtility.HtmlEncode(company.AdminFullName)},</p>
            {intro}
            <p>Company code: <strong>{WebUtility.HtmlEncode(company.Code)}</strong></p>
            <p>Login email: <strong>{WebUtility.HtmlEncode(company.AdminEmail)}</strong></p>
            {actionPrompt}
            <p><a href="{activationUrl}">{linkLabel}</a></p>
            <p>This link expires in {_app.InvitationExpiryHours} hours.</p>
            """;

        try
        {
            return await _emailSender.SendAsync(
                new EmailMessage(company.AdminEmail, subject, body),
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Invitation email failed for company {CompanyId}", company.Id);
            return EmailResult.Failed(ex.Message);
        }
    }

    private async Task EnsureEmailUniqueAsync(string email, Guid? excludeCompanyId, EmailCheckScope scope, CancellationToken ct)
    {
        if (string.Equals(email.Trim(), "admin@hrnexus.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new ConflictException(
                "Email 'admin@hrnexus.com' is reserved for the platform Super Admin account and cannot be assigned to a company.");
        }

        var conflict = await _emailUniqueness.FindConflictAsync(email, excludeCompanyId, scope, ct);
        if (conflict is not null)
        {
            var location = string.IsNullOrWhiteSpace(conflict.CompanyName)
                ? "another tenant"
                : $"'{conflict.CompanyName}' ({conflict.CompanyCode})";
            throw new ConflictException(
                $"Email '{conflict.Email}' is already registered under {location}. Each email must be unique across all tenants and associated with one role only.");
        }
    }

    private string BuildActivationUrl(string token, string code) =>
        $"{_app.FrontendBaseUrl.TrimEnd('/')}/activate?token={Uri.EscapeDataString(token)}&code={Uri.EscapeDataString(code)}";

    private async Task LogAsync(Guid companyId, string step, bool succeeded, string? message, CancellationToken ct)
    {
        await _master.ProvisioningLogs.AddAsync(new ProvisioningLog
        {
            CompanyId = companyId,
            Step = step,
            Succeeded = succeeded,
            Message = Sensitive.Redact(message),
            OccurredAtUtc = DateTime.UtcNow,
        }, ct);

        await _master.SaveChangesAsync(ct);
    }

    private static CompanyListItemDto ToListItem(Company c, CompanyInvitation? invitation) => new(
        c.Id,
        c.Name,
        c.Code,
        c.DatabaseName,
        c.Status.ToString(),
        c.IsDefault,
        c.AdminFullName,
        c.AdminEmail,
        c.ContactName,
        c.ContactEmail,
        c.TimeZone,
        c.CreatedAtUtc,
        c.ProvisionedAtUtc,
        c.LastProvisioningError,
        invitation?.Status.ToString() ?? (c.IsDefault ? InvitationStatus.Sent.ToString() : InvitationStatus.Pending.ToString()),
        invitation?.SentAtUtc ?? (c.IsDefault ? c.CreatedAtUtc : null),
        invitation?.LastError,
        c.LogoUrl);

    private static CompanyDetailDto ToDetail(Company c, CompanyInvitation? invitation, IReadOnlyList<ProvisioningLog> logs, IReadOnlyList<CompanyEmployeeSummaryDto>? employees = null) => new(
        c.Id,
        c.Name,
        c.Code,
        c.DatabaseName,
        c.Status.ToString(),
        c.IsDefault,
        c.AdminFullName,
        c.AdminEmail,
        c.ContactName,
        c.ContactEmail,
        c.TimeZone,
        c.CreatedAtUtc,
        c.ProvisionedAtUtc,
        c.SuspendedAtUtc,
        c.LastProvisioningError,
        invitation?.Status.ToString() ?? (c.IsDefault ? InvitationStatus.Sent.ToString() : InvitationStatus.Pending.ToString()),
        invitation?.Email ?? (c.IsDefault ? c.AdminEmail : null),
        invitation?.SentAtUtc ?? (c.IsDefault ? c.CreatedAtUtc : null),
        invitation?.AcceptedAtUtc,
        invitation?.LastError,
        logs.Select(l => new ProvisioningLogDto(l.Step, l.Succeeded, l.Message, l.OccurredAtUtc)).ToList(),
        employees?.Count ?? 0,
        employees ?? Array.Empty<CompanyEmployeeSummaryDto>(),
        c.LogoUrl);
}
