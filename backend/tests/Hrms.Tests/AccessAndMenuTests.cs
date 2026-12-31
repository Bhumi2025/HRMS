using System.Security.Claims;
using System.Text.RegularExpressions;
using Hrms.Api.Middleware;
using Hrms.Api.Security;
using Hrms.Api.Services;
using Hrms.Api.Startup;
using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Common;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hrms.Tests;

/// <summary>Who gets through the permission check, and where the menu leads (B10, B22 and the session findings).</summary>
public sealed class AccessAndMenuTests
{
    private readonly HrmsDbContext _db = new(new DbContextOptionsBuilder<HrmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly UnitOfWork _uow;
    private readonly Role _custom = new() { Code = "TeamLead", Name = "Team Lead" };
    private readonly User _user;

    public AccessAndMenuTests()
    {
        _uow = new UnitOfWork(_db);
        _db.Add(_custom);
        foreach (var (code, route) in new[] { ("COMP", "/company"), ("ONBD", "/onboarding"), ("ATTD", "/attendance"), ("LEAV", "/leave"), ("PAYR", "/payroll") })
            _db.Add(new NavigationItem { Code = code, Title = code, Route = route, IsActive = true });
        _db.Add(_user = new User { Email = "lead@x.test", NormalizedEmail = "LEAD@X.TEST", FullName = "Lead", RoleId = _custom.Id, PasswordHash = "x", IsActive = true });
        _db.SaveChanges();
    }

    private void Grant(string code, bool view = false, bool create = false, bool edit = false)
    {
        _db.Add(new RoleNavigation { RoleId = _custom.Id, NavigationItemId = _db.NavigationItems.Single(n => n.Code == code).Id, IsView = view, IsCreate = create, IsEdit = edit });
        _db.SaveChanges();
    }

    /// <summary>Status code of the refusal, or null when the request went through.</summary>
    private async Task<(int? Refused, HttpContext Http)> Send(string method, string path, string role = "Team Lead", string? password = "x")
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddScoped<IUnitOfWork>(_ => _uow).BuildServiceProvider() };
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Role, role), new Claim(ClaimTypes.NameIdentifier, _user.Id.ToString()),
            new Claim(ClaimTypes.Email, _user.Email), new Claim(CredentialStamp.ClaimType, CredentialStamp.Compute(password)!),
        ], "Bearer"));
        http.Request.Path = path;
        http.Request.Method = method;
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new Dictionary<string, object?>(), new object());
        var passed = false;
        await new PermissionAuthorizationFilter().OnActionExecutionAsync(context, () => { passed = true; return Task.FromResult<ActionExecutedContext>(null!); });
        return (passed ? null : (context.Result as ObjectResult)?.StatusCode ?? 403, http);
    }

    [Theory]
    [InlineData("/api/organization/departments")]
    [InlineData("/api/organization/designations")]
    public async Task B22_OnboardingRights_AllowCreatingADepartmentOrDesignation_AndNothingElse(string path)
    {
        Assert.Equal(403, (await Send("POST", path)).Refused);
        Grant("ONBD", create: true);
        Assert.Null((await Send("POST", path)).Refused);
        Assert.Equal(403, (await Send("PUT", path + "/" + Guid.NewGuid())).Refused);
        Assert.Equal(403, (await Send("DELETE", path + "/" + Guid.NewGuid())).Refused);
        Assert.Equal(403, (await Send("POST", "/api/organization/holidays")).Refused);
    }

    [Fact]
    public async Task SavingPermissions_NeedsEditOnSettings_NotCreate()
    {
        const string path = "/api/navigation/role";
        _db.Add(new NavigationItem { Code = "SETT", Title = "Settings", Route = "/settings", IsActive = true });
        await _db.SaveChangesAsync();
        Grant("SETT", view: true, create: true);
        Assert.Equal(403, (await Send("POST", path)).Refused);
        _db.RoleNavigations.RemoveRange(_db.RoleNavigations);
        Grant("SETT", view: true, edit: true);
        Assert.Null((await Send("POST", path)).Refused);
        Assert.Equal(403, (await Send("POST", "/api/navigation")).Refused);
    }

    [Fact]
    public async Task ADeletedUsersSessionEnds()
    {
        Grant("LEAV", view: true);
        Assert.Null((await Send("GET", "/api/leave/requests")).Refused);
        _db.Remove(_user);
        await _db.SaveChangesAsync();
        Assert.Equal(401, (await Send("GET", "/api/leave/requests")).Refused);
    }

    [Fact]
    public async Task ATokenWithAnOldRoleOrOldPasswordIsRefused()
    {
        Grant("LEAV", view: true);
        Assert.Equal(401, (await Send("GET", "/api/leave/requests", role: "Company Admin")).Refused);
        Assert.Equal(401, (await Send("GET", "/api/leave/requests", password: "old")).Refused);
    }

    [Fact]
    public async Task ACustomRoleWithoutTheModule_IsLimitedToItsOwnRecords()
    {
        var own = CurrentUser.OwnRecordsOnlyKey;
        Assert.True((await Send("GET", "/api/attendance/today")).Http.Items.ContainsKey(own));
        Grant("ATTD", view: true);
        Assert.False((await Send("GET", "/api/attendance/today")).Http.Items.ContainsKey(own));
    }

    [Fact]
    public async Task B10_ACustomRolesMenu_ListsExactlyTheModulesItMayView_AndTheServerAgrees()
    {
        Grant("ATTD", view: true);
        Grant("PAYR");
        var menu = await new NavigationService(_uow).GetUserNavigationAsync(_user.Id);
        Assert.Contains(menu, i => i.Route == "/attendance");
        Assert.DoesNotContain(menu, i => i.Route is "/payroll" or "/company");
        Assert.Null((await Send("GET", "/api/attendance")).Refused);
        Assert.Equal(403, (await Send("GET", "/api/payroll/runs")).Refused);
    }

    private sealed class Caller(string role) : Hrms.Application.Abstractions.Security.ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId { get; } = Guid.NewGuid();
        public string? Email => "caller@x.test";
        public string? Role => role;
        public Guid? EmployeeId => null;
        public Guid? CompanyId => null;
        public bool IsInRole(string r) => string.Equals(role, r, StringComparison.OrdinalIgnoreCase);
    }

    private static Hrms.Application.DTOs.SaveNavigationItemRequest Save(NavigationItem n, string? title = null, string? code = null, int? order = null, bool active = true, string? route = null) =>
        new(n.Id, code ?? n.Code, title ?? n.Title, route ?? n.Route, "clock", null, order ?? n.OrderIndex, null, active);

    [Fact]
    public async Task MenuSettings_SurviveARestart()
    {
        await DatabaseBootstrap.EnsureNavigationItemsSeededAsync(_db, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, default);
        var service = new NavigationService(_uow, new Caller("Company Admin"));
        var payroll = _db.NavigationItems.Single(n => n.Code == "PAYR");
        var reports = _db.NavigationItems.Single(n => n.Code == "REPT");
        await service.UpdateNavigationItemAsync(payroll.Id, Save(payroll, title: "Salary", order: 2));
        await service.UpdateNavigationItemAsync(reports.Id, Save(reports, title: "Analytics", active: false));

        await DatabaseBootstrap.EnsureNavigationItemsSeededAsync(_db, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, default);

        var saved = _db.NavigationItems.AsNoTracking().Single(n => n.Code == "PAYR");
        Assert.Equal(("Salary", "clock", 2), (saved.Title, saved.Icon, saved.OrderIndex));
        var hidden = _db.NavigationItems.AsNoTracking().Single(n => n.Code == "REPT");
        Assert.Equal((reports.Id, "Analytics", false), (hidden.Id, hidden.Title, hidden.IsActive));
    }

    [Fact]
    public async Task ARoleWithFullSettingsAccess_CanManageTheMenu_AndViewOnlyCannot()
    {
        var settings = new NavigationItem { Code = "SETT", Title = "Settings", Route = "/settings", IsActive = true };
        _db.Add(settings);
        var right = new RoleNavigation { RoleId = _custom.Id, NavigationItemId = settings.Id, IsView = true };
        _db.Add(right);
        await _db.SaveChangesAsync();
        Assert.Equal(403, (await Send("PUT", "/api/navigation/reorder")).Refused);

        right.IsFull = true;
        await _db.SaveChangesAsync();
        foreach (var (method, path) in new[] { ("PUT", "/api/navigation/reorder"), ("PUT", "/api/navigation/" + settings.Id), ("POST", "/api/navigation"), ("GET", "/api/navigation/tree") })
            Assert.Null((await Send(method, path)).Refused);
        Assert.Contains(await new NavigationService(_uow).GetUserNavigationAsync(_user.Id), i => i.Route == "/settings");
        Assert.Equal(403, (await Send("GET", "/api/payroll/runs")).Refused);

        var service = new NavigationService(_uow, new Caller("Team Lead"));
        var leave = _db.NavigationItems.Single(n => n.Code == "LEAV");
        Assert.Equal("Time off", (await service.UpdateNavigationItemAsync(leave.Id, Save(leave, title: "Time off"))).Title);
    }

    [Theory]
    [InlineData("Team Lead")]
    [InlineData("Company Admin")]
    public async Task BuiltInPages_KeepTheirCode_AndCannotBeDeleted(string role)
    {
        var settings = new NavigationItem { Code = "SETT", Title = "Settings", Route = "/settings", IsActive = true };
        var extra = new NavigationItem { Code = "MINE", Title = "Mine", Route = "/shift", IsActive = true };
        _db.AddRange(settings, extra);
        await _db.SaveChangesAsync();
        var service = new NavigationService(_uow, new Caller(role));
        var payroll = _db.NavigationItems.Single(n => n.Code == "PAYR");
        await Assert.ThrowsAsync<ValidationException>(() => service.UpdateNavigationItemAsync(payroll.Id, Save(payroll, code: "OLD")));
        await Assert.ThrowsAsync<ValidationException>(() => service.DeleteNavigationItemAsync(payroll.Id));
        await Assert.ThrowsAsync<ValidationException>(() => service.UpdateNavigationItemAsync(settings.Id, Save(settings, active: false)));
        await Assert.ThrowsAsync<ValidationException>(() => service.UpdateNavigationItemAsync(settings.Id, Save(settings, route: "/leave")));
        Assert.Equal("Setup", (await service.UpdateNavigationItemAsync(settings.Id, Save(settings, title: "Setup"))).Title);
        await service.DeleteNavigationItemAsync(extra.Id);
        Assert.False(await _db.NavigationItems.AnyAsync(n => n.Code == "MINE"));
        if (role == "Team Lead")
            await Assert.ThrowsAsync<ForbiddenException>(() => service.CreateNavigationItemAsync(Save(new NavigationItem { Code = "REPT", Title = "R", Route = "/reports" })));
    }

    [Fact]
    public async Task B10_EveryMenuItemLeadsToAPageThatExists()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "frontend", "src", "app", "app.routes.ts"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var app = Path.Combine(dir!.FullName, "frontend", "src", "app");
        var routes = await File.ReadAllTextAsync(Path.Combine(app, "app.routes.ts"));
        // A real page has a component; an old address only has "redirectTo".
        var pages = Regex.Matches(routes, @"path: '([^']+)',(?:(?!path: ').)*?loadComponent", RegexOptions.Singleline).Select(m => "/" + m.Groups[1].Value).ToHashSet();

        var fresh = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var seeded = await new NavigationService(new UnitOfWork(fresh)).GetNavigationTreeAsync();
        var menu = await File.ReadAllTextAsync(Path.Combine(app, "core", "data", "nav-config.ts"));
        var employeeMenu = Regex.Matches(menu, @"path: '(/me/[^']+)'").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(seeded);
        Assert.NotEmpty(employeeMenu);

        // Hidden from the sidebar on purpose.
        string[] hidden = ["/documents", "/loans", "/kiosk", "/punch-in-out"];
        var broken = seeded.Select(i => i.Route.Split('#', '?')[0]).Concat(employeeMenu).Where(r => !hidden.Contains(r) && !pages.Contains(r)).ToList();
        Assert.True(broken.Count == 0, "No page for: " + string.Join(", ", broken));
    }

    [Theory]
    [InlineData("/api/leave", "DENY", "no-store")]
    [InlineData("/api/files/a.pdf", null, "no-store")]
    public async Task EveryReplyCarriesTheSecurityHeaders(string path, string? frame, string cache)
    {
        using var host = await new HostBuilder().ConfigureWebHost(w => w.UseTestServer().Configure(app =>
        {
            app.UseMiddleware<SecurityHeadersMiddleware>();
            app.Run(c => c.Response.WriteAsync("ok"));
        })).StartAsync();
        var reply = await host.GetTestClient().GetAsync(path);
        Assert.Equal("nosniff", reply.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(frame, reply.Headers.TryGetValues("X-Frame-Options", out var v) ? v.Single() : null);
        Assert.Equal(cache, reply.Headers.CacheControl?.ToString() ?? "");
    }
}
