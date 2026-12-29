using System.Security.Claims;
using Hrms.Api.Middleware;
using Hrms.Application.Abstractions.Persistence;
using Microsoft.AspNetCore.Http;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence.Master;
using Hrms.Infrastructure.Persistence.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrms.Tests;

public sealed class CompanyProvisioningTests
{
    [Fact]
    public async Task CreateCompany_ProvisionsDedicatedDatabase_AndRetryIsIdempotent()
    {
        var (_, uow) = NewMaster();
        var tenant = new FakeTenantDatabaseService();
        var email = new FakeEmailSender();
        var service = NewService(uow, tenant, email, new FakePasswordHasher());

        var result = await service.CreateAsync(
            new CreateCompanyRequest("Acme Widgets", null, "Acme Admin", "Admin@Acme.test", null, null, null));

        Assert.Equal("Active", result.Status);
        Assert.True(result.DatabaseReady);
        Assert.True(result.AdminCreated);
        Assert.Equal("Sent", result.InvitationStatus);
        Assert.False(string.IsNullOrWhiteSpace(result.ActivationUrl));
        Assert.Equal("HRMSAcmeWidgets", result.DatabaseName);
        Assert.DoesNotContain("_", result.DatabaseName);
        Assert.Single(tenant.Databases);
        Assert.Single(tenant.Users);
        Assert.Single(email.Sent);

        var databaseName = result.DatabaseName;

        // A retry must not create a second database, admin, invitation or company.
        var retry = await service.RetryProvisioningAsync(result.CompanyId);

        Assert.Equal("Active", retry.Status);
        Assert.Equal(databaseName, retry.DatabaseName);
        Assert.Single(tenant.Databases);
        Assert.Single(tenant.Users);
        Assert.Single(await uow.Invitations.ListAsync());
        Assert.Single(await uow.Companies.ListAsync(null));
    }

    [Fact]
    public async Task ResendInvitation_WhenEmailFails_ReturnsReasonAndTheNewLink()
    {
        var options = new DbContextOptionsBuilder<HrmsMasterDbContext>().UseInMemoryDatabase("master-" + Guid.NewGuid()).Options;
        var email = new FakeEmailSender { Fail = true };
        var tenant = new FakeTenantDatabaseService();
        // Like the real API: every request gets its own database session.
        CompanyManagementService Request() =>
            NewService(new MasterUnitOfWork(new HrmsMasterDbContext(options)), tenant, email, new FakePasswordHasher());

        var created = await Request().CreateAsync(
            new CreateCompanyRequest("Acme Widgets", null, "Acme Admin", "admin@acme.test", null, null, null));

        var failed = await Request().ResendInvitationAsync(created.CompanyId);

        // The first link was cancelled by the resend, so the new one must be handed over.
        Assert.Equal("Failed", failed.InvitationStatus);
        Assert.False(string.IsNullOrWhiteSpace(failed.Error));
        Assert.False(string.IsNullOrWhiteSpace(failed.ActivationUrl));
        Assert.NotEqual(created.ActivationUrl, failed.ActivationUrl);
        Assert.Equal(failed.Error, (await Request().ListAsync(null)).Single().InvitationError);

        email.Fail = false;
        var sent = await Request().ResendInvitationAsync(created.CompanyId);
        Assert.Equal("Sent", sent.InvitationStatus);
        Assert.True(string.IsNullOrEmpty(sent.Error));
    }

    [Fact]
    public async Task ProvisioningFailure_MarksCompanyFailed_AndRetryRecovers()
    {
        var (_, uow) = NewMaster();
        var tenant = new FakeTenantDatabaseService { ThrowOnProvision = true };
        var service = NewService(uow, tenant, new FakeEmailSender(), new FakePasswordHasher());

        var failed = await service.CreateAsync(
            new CreateCompanyRequest("Broken Co", null, "Admin", "admin@broken.test", null, null, null));

        Assert.Equal("Failed", failed.Status);
        Assert.False(failed.DatabaseReady);
        Assert.NotNull(failed.Error);

        var company = await uow.Companies.GetByIdAsync(failed.CompanyId);
        Assert.NotNull(company);
        Assert.Equal(CompanyStatus.Failed, company!.Status);
        Assert.Contains(await uow.ProvisioningLogs.ListAsync(), log => !log.Succeeded);

        tenant.ThrowOnProvision = false;
        var recovered = await service.RetryProvisioningAsync(failed.CompanyId);

        Assert.Equal("Active", recovered.Status);
        Assert.True(recovered.DatabaseReady);
        Assert.True(recovered.AdminCreated);
    }

    [Fact]
    public async Task CreateCompany_RejectsDuplicateCode()
    {
        var (_, uow) = NewMaster();
        var service = NewService(uow, new FakeTenantDatabaseService(), new FakeEmailSender(), new FakePasswordHasher());

        await service.CreateAsync(new CreateCompanyRequest("Acme", "SHARED", "A", "a@acme.test", null, null, null));

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateAsync(new CreateCompanyRequest("Acme Two", "SHARED", "B", "b@acme.test", null, null, null)));
    }

    [Fact]
    public async Task Activation_SetsPassword_AndCannotBeReused()
    {
        var (_, uow) = NewMaster();
        var tenant = new FakeTenantDatabaseService();
        var hasher = new FakePasswordHasher();
        var service = NewService(uow, tenant, new FakeEmailSender(), hasher);

        var created = await service.CreateAsync(
            new CreateCompanyRequest("Acme", null, "Acme Admin", "admin@acme.test", null, null, null));
        var token = QueryValue(created.ActivationUrl!, "token");

        var activation = new AccountActivationService(uow, tenant, hasher, new FakeJwtTokenService());

        var info = await activation.ValidateAsync(token);
        Assert.True(info.Valid);
        Assert.Equal("Acme", info.CompanyName);

        var login = await activation.ActivateAsync(new ActivateAccountRequest(token, "Secret@123"));
        Assert.Equal("CompanyAdmin", login.User.RoleCode);
        Assert.Equal("ACME", login.User.CompanyCode);

        var user = await tenant.FindUserByEmailAsync(created.DatabaseName!, "admin@acme.test");
        Assert.NotNull(user);
        Assert.True(hasher.Verify("Secret@123", user!.PasswordHash));

        // A consumed invitation cannot be used again.
        await Assert.ThrowsAsync<ValidationException>(() =>
            activation.ActivateAsync(new ActivateAccountRequest(token, "Other@123")));
        Assert.False((await activation.ValidateAsync(token)).Valid);
    }

    [Fact]
    public async Task Activation_ExpiredToken_IsRejected()
    {
        var (_, uow) = NewMaster();
        var tenant = new FakeTenantDatabaseService();
        var hasher = new FakePasswordHasher();
        var service = NewService(uow, tenant, new FakeEmailSender(), hasher);

        var created = await service.CreateAsync(
            new CreateCompanyRequest("Acme", null, "Acme Admin", "admin@acme.test", null, null, null));
        var token = QueryValue(created.ActivationUrl!, "token");

        var invitation = await uow.Invitations.GetLatestForCompanyAsync(created.CompanyId);
        Assert.NotNull(invitation);
        invitation!.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        uow.Invitations.Update(invitation);
        await uow.SaveChangesAsync();

        var activation = new AccountActivationService(uow, tenant, hasher, new FakeJwtTokenService());

        Assert.False((await activation.ValidateAsync(token)).Valid);
        await Assert.ThrowsAsync<ValidationException>(() =>
            activation.ActivateAsync(new ActivateAccountRequest(token, "Secret@123")));
    }

    [Fact]
    public async Task Login_ResolvesDefaultTenant_AndTenantByCode()
    {
        var (_, uow) = NewMaster();
        var tenant = new FakeTenantDatabaseService();
        var hasher = new FakePasswordHasher();
        var auth = await BuildAuth(uow, tenant, hasher);

        var defaultLogin = await auth.LoginAsync(new LoginRequest("admin@hrnexus.com", "Admin@12345"));
        Assert.Equal("HRNEXUS", defaultLogin.User.CompanyCode);
        Assert.Equal("SuperAdmin", defaultLogin.User.RoleCode);

        var defaultCompanyAdminLogin = await auth.LoginAsync(new LoginRequest("companyadmin@hrnexus.com", "Admin@123", "HRNEXUS"));
        Assert.Equal("HRNEXUS", defaultCompanyAdminLogin.User.CompanyCode);
        Assert.Equal("CompanyAdmin", defaultCompanyAdminLogin.User.RoleCode);

        var acmeLogin = await auth.LoginAsync(new LoginRequest("admin@acme.test", "Acme@123", "acme"));
        Assert.Equal("ACME", acmeLogin.User.CompanyCode);

        // When company code is omitted, admin email resolves to ACME tenant automatically
        var emailResolvedLogin = await auth.LoginAsync(new LoginRequest("admin@acme.test", "Acme@123"));
        Assert.Equal("ACME", emailResolvedLogin.User.CompanyCode);

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            auth.LoginAsync(new LoginRequest("admin@acme.test", "Acme@123", "NOPE")));

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            auth.LoginAsync(new LoginRequest("admin@acme.test", "wrong", "ACME")));
    }

    [Fact]
    public async Task Login_BlocksSuspendedCompany()
    {
        var (_, uow) = NewMaster();
        var tenant = new FakeTenantDatabaseService();
        var hasher = new FakePasswordHasher();
        var auth = await BuildAuth(uow, tenant, hasher, suspendAcme: true);

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            auth.LoginAsync(new LoginRequest("admin@acme.test", "Acme@123", "ACME")));
    }

    [Fact]
    public void ConnectionResolver_RoutesToResolvedTenant_AndFallsBackToDefault()
    {
        var context = new StubTenantContext();
        var resolver = new TenantConnectionResolver(context, new FakeTenantConnectionFactory());

        Assert.Equal("default", resolver.GetConnectionString());

        context.Set(new ResolvedTenant(Guid.NewGuid(), "ACME", "Acme", "hrms_t_acme", CompanyStatus.Active, false));
        Assert.Equal("tenant:hrms_t_acme", resolver.GetConnectionString());
    }

    // ── helpers ──

    private static (HrmsMasterDbContext Db, MasterUnitOfWork Uow) NewMaster()
    {
        var db = new HrmsMasterDbContext(new DbContextOptionsBuilder<HrmsMasterDbContext>()
            .UseInMemoryDatabase("master-" + Guid.NewGuid())
            .Options);

        return (db, new MasterUnitOfWork(db));
    }

    private static CompanyManagementService NewService(
        MasterUnitOfWork uow,
        FakeTenantDatabaseService tenant,
        FakeEmailSender email,
        FakePasswordHasher hasher) =>
        new(
            uow,
            tenant,
            hasher,
            email,
            Options.Create(new AppOptions { FrontendBaseUrl = "http://localhost:4200", InvitationExpiryHours = 72 }),
            NullLogger<CompanyManagementService>.Instance);

    private static async Task<AuthService> BuildAuth(
        IMasterUnitOfWork uow,
        FakeTenantDatabaseService tenant,
        FakePasswordHasher hasher,
        bool suspendAcme = false)
    {
        var defaultCompany = new Company
        {
            Name = "HRNexus Corp",
            Code = "HRNEXUS",
            DatabaseName = "HRMS",
            IsDefault = true,
            AdminFullName = "David Vance",
            AdminEmail = "companyadmin@hrnexus.com",
            Status = CompanyStatus.Active,
        };
        var acme = new Company
        {
            Name = "Acme",
            Code = "ACME",
            DatabaseName = "hrms_t_acme",
            AdminFullName = "Acme Admin",
            AdminEmail = "admin@acme.test",
            Status = suspendAcme ? CompanyStatus.Suspended : CompanyStatus.Active,
        };

        await uow.Companies.AddAsync(defaultCompany);
        await uow.Companies.AddAsync(acme);
        await uow.SaveChangesAsync();

        tenant.SeedUser("HRMS", "admin@hrnexus.com", hasher.Hash("Admin@12345"), "Super Admin", "SuperAdmin");
        tenant.SeedUser("HRMS", "companyadmin@hrnexus.com", hasher.Hash("Admin@123"), "Company Admin", "CompanyAdmin");
        tenant.SeedUser("hrms_t_acme", "admin@acme.test", hasher.Hash("Acme@123"));

        // IUnitOfWork is only used by the authenticated flows, not by LoginAsync.
        return new AuthService(null!, tenant, new TenantResolutionService(uow), new StubTenantContext(), hasher, new FakeJwtTokenService());
    }

    [Fact]
    public async Task TenantResolutionMiddleware_BlocksSuspendedCompany_AndRestoresOnReactivation()
    {
        var (_, uow) = NewMaster();
        var tenantService = new FakeTenantDatabaseService();
        var resolver = new TenantResolutionService(uow);
        var svc = NewService(uow, tenantService, new FakeEmailSender(), new FakePasswordHasher());

        var created = await svc.CreateAsync(new CreateCompanyRequest(
            "Beta Corp", "BETA", "Beta Admin", "admin@beta.test", null, null, null));
        await svc.ActivateAsync(created.CompanyId);

        var nextCalled = false;
        var middleware = new TenantResolutionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        // 1. Suspend company -> authenticated user and X-Company-Code requests are both blocked (403)
        await svc.SuspendAsync(created.CompanyId);

        var authCtx = new DefaultHttpContext();
        authCtx.User = new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim("companyId", created.CompanyId.ToString()),
                new Claim(ClaimTypes.Role, "HrManager"),
            },
            authenticationType: "TestAuth"));
        await middleware.InvokeAsync(authCtx, resolver, new StubTenantContext());
        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, authCtx.Response.StatusCode);

        var headerCtx = new DefaultHttpContext();
        headerCtx.Request.Headers["X-Company-Code"] = "BETA";
        await middleware.InvokeAsync(headerCtx, resolver, new StubTenantContext());
        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, headerCtx.Response.StatusCode);

        // 2. Reactivate company -> data is kept and access is restored
        await svc.ActivateAsync(created.CompanyId);
        var restoredCtx = new DefaultHttpContext();
        restoredCtx.User = authCtx.User;
        await middleware.InvokeAsync(restoredCtx, resolver, new StubTenantContext());
        Assert.True(nextCalled);
        Assert.NotNull(await uow.Companies.GetByIdAsync(created.CompanyId));
    }

    private static string QueryValue(string url, string key)
    {
        var query = new Uri(url).Query.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0] == key)
            {
                return Uri.UnescapeDataString(parts[1]);
            }
        }

        throw new InvalidOperationException($"'{key}' was not found in '{url}'.");
    }
}
