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
using Microsoft.Extensions.Options;

namespace Hrms.Application.Services;

/// <summary>Validates and consumes company admin activation invitations.</summary>
public sealed class AccountActivationService : IAccountActivationService
{
    private readonly IMasterUnitOfWork _master;
    private readonly ITenantDatabaseService _tenantDb;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IJwtTokenService _tokenService;
    private readonly ITenantResolutionService? _tenantResolver;
    private readonly IEmailSender? _emailSender;
    private readonly AppOptions _appOptions;

    public AccountActivationService(
        IMasterUnitOfWork master,
        ITenantDatabaseService tenantDb,
        IPasswordHasher passwordHasher,
        IJwtTokenService tokenService,
        ITenantResolutionService? tenantResolver = null,
        IEmailSender? emailSender = null,
        IOptions<AppOptions>? appOptions = null)
    {
        _master = master;
        _tenantDb = tenantDb;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
        _tenantResolver = tenantResolver;
        _emailSender = emailSender;
        _appOptions = appOptions?.Value ?? new AppOptions();
    }

    public async Task SendPasswordResetAsync(ForgotPasswordRequest request, CancellationToken ct = default)
    {
        if (_emailSender is null || _tenantResolver is null) return;

        var email = request.Email.Trim().ToLowerInvariant();
        var tenant = !string.IsNullOrWhiteSpace(request.CompanyCode)
            ? await _tenantResolver.ResolveByCodeAsync(request.CompanyCode.Trim(), ct)
            : await _tenantResolver.ResolveByEmailAsync(email, ct) ?? await _tenantResolver.ResolveDefaultAsync(ct);
        if (tenant is null || string.IsNullOrWhiteSpace(tenant.DatabaseName) || tenant.Status == CompanyStatus.Suspended) return;

        var user = await _tenantDb.FindUserByEmailAsync(tenant.DatabaseName, email, ct);
        if (user is null || !CanSignIn(user)) return;

        var token = _tokenService.CreateSetPasswordToken(
            new SetPasswordTokenSubject(
                user.Id, user.EmployeeId ?? Guid.Empty, user.Email, string.Empty, user.FullName,
                tenant.CompanyId, tenant.Code, tenant.Name, CredentialStamp.Compute(user.PasswordHash)),
            TimeSpan.FromHours(1));
        var url = $"{_appOptions.FrontendBaseUrl.TrimEnd('/')}/set-password?token={Uri.EscapeDataString(token)}";
        var safeUrl = WebUtility.HtmlEncode(url);

        await _emailSender.SendAsync(
            new EmailMessage(
                user.Email,
                "Reset your HRMS password",
                $"""
                <div style="font-family: Arial, Helvetica, sans-serif; color: #1e293b; max-width: 560px; margin: 0 auto;">
                  <p>Hello {WebUtility.HtmlEncode(user.FullName)},</p>
                  <p>We received a request to reset your password for {WebUtility.HtmlEncode(tenant.Name)}. This link works once and expires in 1 hour.</p>
                  <p><a href="{safeUrl}" style="display: inline-block; padding: 12px 28px; background: #1e40af; color: #ffffff; text-decoration: none; border-radius: 8px; font-weight: 700;">Reset Password</a></p>
                  <p>If you did not ask for this, ignore this email. Your password has not changed.</p>
                </div>
                """,
                $"Hello {user.FullName},\n\nReset your password (works once, expires in 1 hour):\n{url}\n\nIf you did not ask for this, ignore this email."),
            ct);
    }

    private static bool CanSignIn(TenantUserRecord user) =>
        user.IsActive && !user.IsOffboarded &&
        user.EmployeeStatus is not (EmploymentStatus.Offboarding or EmploymentStatus.Terminated or EmploymentStatus.Resigned);

    /// <summary>False once the password was changed after the link was sent (so a link works only once).</summary>
    private static bool LinkStillValid(SetPasswordTokenPayload payload, TenantUserRecord? user) =>
        payload.CredentialStamp is null || (user is not null && CredentialStamp.Compute(user.PasswordHash) == payload.CredentialStamp);

    public async Task<ActivationInfoResponse> ValidateAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return new ActivationInfoResponse(false, null, null, null, "This activation link is not valid.");
        }

        var invitation = await _master.Invitations.GetByTokenHashAsync(TenantNaming.HashToken(token), ct);
        if (invitation is null)
        {
            return new ActivationInfoResponse(false, null, null, null, "This activation link is not valid.");
        }

        var company = await _master.Companies.GetByIdAsync(invitation.CompanyId, ct);
        return Describe(invitation, company);
    }

    public async Task<LoginResponse> ActivateAsync(ActivateAccountRequest request, CancellationToken ct = default)
    {
        var invitation = await _master.Invitations.GetByTokenHashAsync(TenantNaming.HashToken(request.Token), ct)
                         ?? throw new ValidationException("This activation link is not valid.");

        if (invitation.Status == InvitationStatus.Accepted)
        {
            throw new ValidationException("This account has already been activated.");
        }

        if (invitation.ExpiresAtUtc < DateTime.UtcNow)
        {
            invitation.Status = InvitationStatus.Expired;
            _master.Invitations.Update(invitation);
            await _master.SaveChangesAsync(ct);
            throw new ValidationException("This activation link has expired. Ask your administrator to resend it.");
        }

        var company = await _master.Companies.GetByIdAsync(invitation.CompanyId, ct)
                      ?? throw new NotFoundException("The company for this invitation no longer exists.");

        if (string.IsNullOrWhiteSpace(company.DatabaseName))
        {
            throw new ValidationException("The company database is not ready yet.");
        }

        if (company.Status == CompanyStatus.Suspended)
        {
            throw new ForbiddenException("This company has been suspended.");
        }

        PasswordValidator.ValidateOrThrow(request.NewPassword);

        var email = invitation.Email.Trim().ToLowerInvariant();
        await _tenantDb.SetUserPasswordAsync(company.DatabaseName, email, _passwordHasher.Hash(request.NewPassword), ct);

        var user = await _tenantDb.FindUserByEmailAsync(company.DatabaseName, email, ct)
                   ?? throw new NotFoundException("The company administrator account was not found.");

        invitation.Status = InvitationStatus.Accepted;
        invitation.AcceptedAtUtc = DateTime.UtcNow;
        invitation.LastError = null;
        _master.Invitations.Update(invitation);

        if (company.Status != CompanyStatus.Active)
        {
            company.Status = CompanyStatus.Active;
            company.ProvisionedAtUtc ??= DateTime.UtcNow;
            _master.Companies.Update(company);
        }

        await _master.SaveChangesAsync(ct);
        _tenantResolver?.InvalidateCache(company.Id, company.Code);
        await _tenantDb.RecordLoginAsync(company.DatabaseName, user.Id, ct);

        var token = _tokenService.CreateToken(new TokenSubject(
            user.Id,
            user.FullName,
            user.Initials,
            user.Email,
            user.RoleName,
            user.EmployeeId,
            company.Id,
            company.Code,
            CredentialStamp.Compute(user.PasswordHash)));

        var dto = new UserDto(
            user.Id,
            user.FullName,
            user.Email,
            user.Initials,
            user.RoleName,
            user.RoleCode,
            user.EmployeeId,
            company.Id,
            company.Name,
            company.Code);

        return new LoginResponse(token.AccessToken, token.ExpiresAtUtc, dto);
    }

    public async Task<SetPasswordInfoResponse> ValidateSetPasswordAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return new SetPasswordInfoResponse(false, null, null, null, null, null, "This set-password link is missing its token.");
        }

        var payload = await _tokenService.ValidateSetPasswordTokenAsync(token, ct);
        if (payload is null)
        {
            return new SetPasswordInfoResponse(false, null, null, null, null, null, "This set-password link is invalid or has expired.");
        }

        var company = await ResolveCompanyForTokenAsync(payload, ct);
        if (company is null)
        {
            return new SetPasswordInfoResponse(false, payload.CompanyName, payload.CompanyCode, payload.EmployeeCode, payload.EmployeeName, payload.Email, "The company for this account no longer exists.");
        }

        if (company.Status == CompanyStatus.Suspended)
        {
            return new SetPasswordInfoResponse(false, company.Name, company.Code, payload.EmployeeCode, payload.EmployeeName, payload.Email, "This company has been suspended.");
        }

        var account = await _tenantDb.FindUserByEmailAsync(company.DatabaseName ?? string.Empty, payload.Email.Trim().ToLowerInvariant(), ct);
        if (!LinkStillValid(payload, account))
        {
            return new SetPasswordInfoResponse(false, company.Name, company.Code, payload.EmployeeCode, payload.EmployeeName, payload.Email, "This link has already been used. Request a new one from the sign-in page.");
        }

        return new SetPasswordInfoResponse(
            true,
            string.IsNullOrWhiteSpace(payload.CompanyName) ? company.Name : payload.CompanyName,
            company.Code,
            payload.EmployeeCode,
            payload.EmployeeName,
            payload.Email,
            null);
    }

    public async Task<LoginResponse> SetPasswordAsync(SetPasswordRequest request, CancellationToken ct = default)
    {
        var payload = await _tokenService.ValidateSetPasswordTokenAsync(request.Token, ct)
                      ?? throw new ValidationException("This set-password link is invalid or has expired.");

        var company = await ResolveCompanyForTokenAsync(payload, ct)
                      ?? throw new NotFoundException("The company for this account no longer exists.");

        if (company.Status == CompanyStatus.Suspended)
        {
            throw new ForbiddenException("This company has been suspended.");
        }

        PasswordValidator.ValidateOrThrow(request.NewPassword);

        var dbName = company.DatabaseName ?? string.Empty;
        var email = payload.Email.Trim().ToLowerInvariant();
        var current = await _tenantDb.FindUserByEmailAsync(dbName, email, ct);
        if (!LinkStillValid(payload, current))
        {
            throw new ValidationException("This link has already been used. Request a new one from the sign-in page.");
        }
        if (current is not null && !CanSignIn(current))
        {
            throw new ForbiddenException("Your account has been deactivated. Please contact HR.");
        }

        await _tenantDb.SetUserPasswordAsync(dbName, email, _passwordHasher.Hash(request.NewPassword), ct);

        var user = await _tenantDb.FindUserByEmailAsync(dbName, email, ct)
                   ?? throw new NotFoundException("The employee account was not found.");

        if (!user.IsActive || user.IsOffboarded || user.EmployeeStatus is EmploymentStatus.Offboarding or EmploymentStatus.Terminated or EmploymentStatus.Resigned)
        {
            throw new ForbiddenException("Your account has been deactivated. Please contact HR.");
        }

        await _tenantDb.RecordLoginAsync(dbName, user.Id, ct);

        var authToken = _tokenService.CreateToken(new TokenSubject(
            user.Id,
            user.FullName,
            user.Initials,
            user.Email,
            user.RoleName,
            user.EmployeeId,
            company.Id,
            company.Code,
            CredentialStamp.Compute(user.PasswordHash)));

        var dto = new UserDto(
            user.Id,
            user.FullName,
            user.Email,
            user.Initials,
            user.RoleName,
            user.RoleCode,
            user.EmployeeId,
            company.Id,
            company.Name,
            company.Code,
            company.LogoUrl);

        return new LoginResponse(authToken.AccessToken, authToken.ExpiresAtUtc, dto);
    }

    private async Task<Company?> ResolveCompanyForTokenAsync(SetPasswordTokenPayload payload, CancellationToken ct)
    {
        if (payload.CompanyId is { } companyId)
        {
            var byId = await _master.Companies.GetByIdAsync(companyId, ct);
            if (byId is not null) return byId;
        }

        if (!string.IsNullOrWhiteSpace(payload.CompanyCode))
        {
            var byCode = await _master.Companies.GetByCodeAsync(payload.CompanyCode, ct);
            if (byCode is not null) return byCode;
        }

        return await _master.Companies.GetDefaultAsync(ct);
    }

    private static ActivationInfoResponse Describe(CompanyInvitation invitation, Company? company)
    {
        var name = company?.Name;
        var code = company?.Code;

        if (invitation.Status == InvitationStatus.Accepted)
        {
            return new ActivationInfoResponse(false, name, code, invitation.Email, "This account has already been activated.");
        }

        if (invitation.ExpiresAtUtc < DateTime.UtcNow)
        {
            return new ActivationInfoResponse(false, name, code, invitation.Email, "This activation link has expired. Ask your administrator to resend it.");
        }

        return new ActivationInfoResponse(true, name, code, invitation.Email, null);
    }
}
