using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Hrms.Application.Abstractions.Notifications;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Common;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Persistence.Master;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hrms.Tests;

/// <summary>Attacks from the security review, run through the real HTTP pipeline.</summary>
public sealed class SecurityHardeningTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Pdf = "0123456789abcdef0123456789abcdef.pdf";
    private readonly WebApplicationFactory<Program> _factory;
    private readonly CapturingEmailSender _mail = new();

    private sealed class CapturingEmailSender : IEmailSender
    {
        public System.Collections.Concurrent.ConcurrentQueue<EmailMessage> Sent { get; } = new();

        public Task<EmailResult> SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            Sent.Enqueue(message);
            return Task.FromResult(EmailResult.Success());
        }
    }

    public SecurityHardeningTests(WebApplicationFactory<Program> factory)
    {
        const string server = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=True;TrustServerCertificate=True;";
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:MasterConnection", server + "Database=Hrms_SecurityTest_Master;");
            builder.UseSetting("ConnectionStrings:DefaultConnection", server + "Database=Hrms_SecurityTest_Default;");
            builder.UseSetting("Tenancy:TenantConnectionBase", server);
            builder.UseSetting("Tenancy:ProvisioningConnectionBase", server);
            builder.UseSetting("Jwt:Key", "unit-test-only-signing-key-0123456789-abcdefghijklmnop");
            builder.UseSetting("Email:Enabled", "false");
            builder.UseSetting("SmtpSettings:SimulationMode", "true");
            builder.UseSetting("Cloudinary:ApiSecret", "");
            builder.ConfigureServices(services => services.AddSingleton<IEmailSender>(_mail));
        });
    }

    private sealed record Person(Guid UserId, Guid? EmployeeId, HttpClient Client);

    private async Task<Person> SignInAsAsync(string role, bool linkEmployee, string? stamp = null, bool active = true)
    {
        using var scope = _factory.Services.CreateScope();
        var company = await scope.ServiceProvider.GetRequiredService<HrmsMasterDbContext>().Companies.FirstAsync(c => c.IsDefault);
        await using var db = OpenTenant(scope);
        var roleRow = await db.Roles.FirstAsync(r => r.Code == role);
        var id = Guid.NewGuid();
        Hrms.Domain.Entities.Employee? employee = null;
        if (linkEmployee)
        {
            employee = new Hrms.Domain.Entities.Employee
            {
                EmployeeCode = $"T-{id:N}"[..14],
                FirstName = "Test",
                LastName = "Person",
                Email = $"{id:N}@sec.test",
                JobTitle = "Tester",
                DepartmentId = (await db.Departments.FirstAsync()).Id,
                JoinDate = new DateOnly(2024, 1, 1),
                BasicSalary = 1000,
            };
            db.Employees.Add(employee);
        }

        var user = new Hrms.Domain.Entities.User
        {
            Id = id,
            Email = $"{id:N}@sec.test",
            NormalizedEmail = $"{id:N}@SEC.TEST",
            FullName = "Test Person",
            Initials = "TP",
            PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash($"Pw-{id}"),
            RoleId = roleRow.Id,
            EmployeeId = employee?.Id,
            IsActive = active,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var token = scope.ServiceProvider.GetRequiredService<IJwtTokenService>().CreateToken(new TokenSubject(
            user.Id, user.FullName, "TP", user.Email, roleRow.Name, employee?.Id, company.Id, company.Code,
            stamp ?? CredentialStamp.Compute(user.PasswordHash)));
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return new Person(user.Id, employee?.Id, client);
    }

    private static HrmsDbContext OpenTenant(IServiceScope scope)
    {
        var options = new DbContextOptionsBuilder<HrmsDbContext>()
            .UseSqlServer(@"Server=(localdb)\MSSQLLocalDB;Database=Hrms_SecurityTest_Default;Integrated Security=True;TrustServerCertificate=True;")
            .Options;
        return ActivatorUtilities.CreateInstance<HrmsDbContext>(scope.ServiceProvider, options);
    }

    [Fact]
    public async Task ForgotPassword_EmailsALinkThatWorksOnce_AndNeverRevealsAccounts()
    {
        var hr = await SignInAsAsync("HrManager", linkEmployee: false);
        var email = $"{hr.UserId:N}@sec.test";
        var client = _factory.CreateClient();

        var known = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email });
        var unknown = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "nobody@sec.test" });
        Assert.Equal(HttpStatusCode.Accepted, known.StatusCode);
        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal(await known.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());

        for (var i = 0; i < 100 && _mail.Sent.IsEmpty; i++) await Task.Delay(50);
        var mail = Assert.Single(_mail.Sent);
        Assert.Equal(email, mail.To);
        var token = Uri.UnescapeDataString(mail.TextBody!.Split("token=")[1].Split('\n')[0].Trim());

        var first = await client.PostAsJsonAsync("/api/auth/set-password", new { token, newPassword = "Fresh@Pass77", confirmPassword = "Fresh@Pass77" });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var again = await client.PostAsJsonAsync("/api/auth/set-password", new { token, newPassword = "Other@Pass77", confirmPassword = "Other@Pass77" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Fresh@Pass77" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Employee_CanReadHolidays_ButNotChangeThem()
    {
        var employee = await SignInAsAsync("Employee", linkEmployee: true);
        Assert.Equal(HttpStatusCode.OK, (await employee.Client.GetAsync("/api/organization/holidays")).StatusCode);
        var create = await employee.Client.PostAsJsonAsync("/api/organization/holidays", new { name = "Mine", date = "2030-01-01" });
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
    }

    [Fact]
    public async Task Startup_LeavesNoPlainTextPasswords()
    {
        using var scope = _factory.Services.CreateScope();
        await using var db = OpenTenant(scope);
        Assert.Equal(0, await db.Employees.CountAsync(e => e.Password != null));
    }

    [Fact]
    public async Task Login_RejectsFormerBackdoorPassword_AndThrottlesGuessing()
    {
        var hr = await SignInAsAsync("HrManager", linkEmployee: false);
        var email = $"{hr.UserId:N}@sec.test";
        var client = _factory.CreateClient();
        foreach (var guess in new[] { "Hr@12345", "Admin@123", "Hr@123", "Employee@123", "Wrong@Guess1" })
        {
            var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password = guess });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var blocked = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Wrong@Guess1" });
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/attendance/enrolled-faces")]
    [InlineData("POST", "/api/attendance/face-punch")]
    [InlineData("POST", "/api/attendance/employees/11111111-1111-1111-1111-111111111111/enroll-face")]
    [InlineData("DELETE", "/api/attendance/employees/11111111-1111-1111-1111-111111111111/enroll-face")]
    [InlineData("GET", "/api/files/download/" + Pdf)]
    public async Task Anonymous_IsRejected(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST") request.Content = JsonContent.Create(new { });
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("*.pdf")]
    [InlineData("*")]
    [InlineData("????.png")]
    public async Task Download_RejectsWildcards(string name) =>
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _factory.CreateClient().GetAsync("/api/files/download/" + Uri.EscapeDataString(name))).StatusCode);

    [Fact]
    public async Task Employee_CannotReadOrChangeAnotherEmployee()
    {
        var me = await SignInAsAsync("Employee", linkEmployee: true);
        var other = (await SignInAsAsync("Employee", linkEmployee: true)).EmployeeId;

        foreach (var url in new[]
                 {
                     $"/api/employees/me?employeeId={other}",
                     $"/api/attendance/employee/{other}",
                     $"/api/attendance/muster/{other}",
                     $"/api/leave/requests/employee/{other}",
                     $"/api/leave/balances/{other}",
                     $"/api/documents?employeeId={other}",
                     "/api/dashboard/stats",
                 })
        {
            Assert.True(HttpStatusCode.Forbidden == (await me.Client.GetAsync(url)).StatusCode, url);
        }

        var enroll = await me.Client.DeleteAsync($"/api/attendance/employees/{other}/enroll-face");
        Assert.Equal(HttpStatusCode.Forbidden, enroll.StatusCode);

        foreach (var url in new[] { $"/api/attendance/muster/{me.EmployeeId}", $"/api/leave/balances/{me.EmployeeId}", "/api/documents", "/api/employees/me" })
        {
            Assert.True(HttpStatusCode.OK == (await me.Client.GetAsync(url)).StatusCode, url);
        }
    }

    [Fact]
    public async Task Employee_CannotRaiseOwnSalaryOrJob()
    {
        var me = await SignInAsAsync("Employee", linkEmployee: true);
        var profile = await me.Client.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/employees/me");
        Assert.False(profile!.TryGetValue("password", out var leaked) && leaked.ValueKind != JsonValueKind.Null);
        var update = profile!.ToDictionary(p => p.Key, p => (object?)p.Value);
        update["basicSalary"] = 999999;
        update["jobTitle"] = "HR Director";
        update["city"] = "Surat";

        var response = await me.Client.PutAsJsonAsync("/api/employees/me", update);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

        using var scope = _factory.Services.CreateScope();
        await using var db = OpenTenant(scope);
        var saved = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == me.EmployeeId);
        Assert.Equal(1000, saved.BasicSalary);
        Assert.Equal("Tester", saved.JobTitle);
        Assert.Equal("Surat", saved.City);
        Assert.Equal("Employee", (await db.Users.Include(u => u.Role).FirstAsync(u => u.Id == me.UserId)).Role!.Code);
    }

    [Fact]
    public async Task Employee_CannotClearSharedNotifications_OrFileTicketsForOthers()
    {
        var me = await SignInAsAsync("Employee", linkEmployee: true);
        var other = (await SignInAsAsync("Employee", linkEmployee: true)).EmployeeId;
        using var scope = _factory.Services.CreateScope();
        await using var db = OpenTenant(scope);
        var shared = new Hrms.Domain.Entities.Notification { Title = "HR only", Message = "m", IconKey = "bell", TimeLabel = "now" };
        db.Notifications.Add(shared);
        await db.SaveChangesAsync();

        await me.Client.PostAsync("/api/notifications/clear-all", null);
        await me.Client.PostAsync("/api/notifications/mark-all-read", null);
        await me.Client.DeleteAsync($"/api/notifications/{shared.Id}");

        var saved = await db.Notifications.AsNoTracking().FirstOrDefaultAsync(n => n.Id == shared.Id);
        Assert.NotNull(saved);
        Assert.False(saved.IsRead);
        Assert.DoesNotContain("HR only", await me.Client.GetStringAsync("/api/notifications"));

        Assert.Equal(HttpStatusCode.Forbidden, (await me.Client.GetAsync($"/api/support?employeeId={other}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await me.Client.GetAsync("/api/assets")).StatusCode);
    }

    [Fact]
    public async Task DeactivatedHrManager_IsBlockedImmediately()
    {
        var hr = await SignInAsAsync("HrManager", linkEmployee: false, active: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await hr.Client.GetAsync("/api/employees")).StatusCode);
    }

    [Fact]
    public async Task TokenIssuedBeforePasswordChange_IsRejected()
    {
        var stale = await SignInAsAsync("HrManager", linkEmployee: false, stamp: CredentialStamp.Compute("older-hash"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await stale.Client.GetAsync("/api/employees")).StatusCode);
    }

    [Fact]
    public async Task ActiveHrManager_StillHasAccess()
    {
        var hr = await SignInAsAsync("HrManager", linkEmployee: false);
        foreach (var url in new[] { "/api/employees", "/api/documents", "/api/attendance/enrolled-faces", "/api/dashboard/stats", "/api/leave/requests" })
        {
            Assert.True(HttpStatusCode.OK == (await hr.Client.GetAsync(url)).StatusCode, url);
        }
    }

    [Theory]
    [InlineData("https://evilaviquon.com", false)]
    [InlineData("https://app.aviquon.com", true)]
    public async Task Cors_OnlyTrustsOwnDomain(string origin, bool allowed)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("Origin", origin);
        var response = await _factory.CreateClient().SendAsync(request);
        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
    }
}
