using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Application.Common;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Persistence.Master;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Hrms.Tests;

public sealed class CompanyLogoTests
{
    private static readonly byte[] ValidPngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00];

    [Fact]
    public async Task UploadLogoAsync_EnforcesSafeTypesSize_AndOnlyUpdatesOwningCompany()
    {
        var masterDb = new HrmsMasterDbContext(new DbContextOptionsBuilder<HrmsMasterDbContext>()
            .UseInMemoryDatabase("logo-master-" + Guid.NewGuid())
            .Options);
        var tenantDb = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase("logo-tenant-" + Guid.NewGuid())
            .Options);

        var defaultComp = new Company
        {
            Name = "Default Corp",
            Code = "DEF",
            DatabaseName = "HrmsDefault",
            IsDefault = true,
            Status = CompanyStatus.Active,
            LogoUrl = "https://existing.example/default-logo.png",
        };
        var targetComp = new Company
        {
            Name = "Target Corp",
            Code = "TGT",
            DatabaseName = "HrmsTarget",
            IsDefault = false,
            Status = CompanyStatus.Active,
            LogoUrl = null,
        };
        masterDb.Companies.AddRange(defaultComp, targetComp);
        await masterDb.SaveChangesAsync();

        var uow = new UnitOfWork(tenantDb);
        var masterUow = new MasterUnitOfWork(masterDb);
        var tenantContext = new MutableTenantContext();
        var resolver = new StubTenantResolver();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();

        var svc = new CompanyService(uow, masterUow, tenantContext, resolver, config);
        tenantContext.Set(new ResolvedTenant(targetComp.Id, targetComp.Code, targetComp.Name, targetComp.DatabaseName, CompanyStatus.Active, false));

        // 1. Empty stream (0 bytes) must be rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.UploadLogoAsync(new MemoryStream(), "logo.png", "image/png", 0));

        // 2. Oversized (> 2MB) must be rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.UploadLogoAsync(new MemoryStream(ValidPngBytes), "logo.png", "image/png", (2 * 1024 * 1024) + 1));

        // 3. Unsupported extension (.svg / .pdf) must be rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.UploadLogoAsync(new MemoryStream("<svg/>"u8.ToArray()), "logo.svg", "image/svg+xml", 6));

        // 4. Spoofed PNG magic bytes must be rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.UploadLogoAsync(new MemoryStream("NOTAPNG!"u8.ToArray()), "logo.png", "image/png", 8));

        // 5. Missing TenantContext.CompanyId must NOT fall back to GetDefaultAsync and overwrite defaultComp
        tenantContext.Set(null);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            svc.UploadLogoAsync(new MemoryStream(ValidPngBytes), "logo.png", "image/png", ValidPngBytes.Length));
        Assert.Equal("https://existing.example/default-logo.png", (await masterDb.Companies.FindAsync(defaultComp.Id))!.LogoUrl);

        // 6. Valid upload for targetComp updates ONLY targetComp, leaving defaultComp untouched
        tenantContext.Set(new ResolvedTenant(targetComp.Id, targetComp.Code, targetComp.Name, targetComp.DatabaseName, CompanyStatus.Active, false));
        var url = await svc.UploadLogoAsync(new MemoryStream(ValidPngBytes), "logo.png", "image/png", ValidPngBytes.Length);

        Assert.False(string.IsNullOrWhiteSpace(url));
        Assert.Equal(url, (await masterDb.Companies.FindAsync(targetComp.Id))!.LogoUrl);
        Assert.Equal("https://existing.example/default-logo.png", (await masterDb.Companies.FindAsync(defaultComp.Id))!.LogoUrl);
    }

    private sealed class MutableTenantContext : ITenantContext
    {
        public ResolvedTenant? Tenant { get; private set; }
        public Guid? CompanyId => Tenant?.CompanyId;
        public void Set(ResolvedTenant? tenant) => Tenant = tenant;
    }

    private sealed class StubTenantResolver : ITenantResolutionService
    {
        public Task<ResolvedTenant?> ResolveByCodeAsync(string companyCode, CancellationToken ct = default) => Task.FromResult<ResolvedTenant?>(null);
        public Task<ResolvedTenant?> ResolveByIdAsync(Guid companyId, CancellationToken ct = default) => Task.FromResult<ResolvedTenant?>(null);
        public Task<ResolvedTenant?> ResolveDefaultAsync(CancellationToken ct = default) => Task.FromResult<ResolvedTenant?>(null);
        public Task<ResolvedTenant?> ResolveByEmailAsync(string email, CancellationToken ct = default) => Task.FromResult<ResolvedTenant?>(null);
        public void InvalidateCache(Guid companyId, string companyCode) { }
    }
}
