using Hrms.Application.Common;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Persistence.Master;
using Hrms.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hrms.Tests;

/// <summary>Searching happens on the server, so every search box must find what the page shows.</summary>
public sealed class ServerSearchTests
{
    private static readonly IReadOnlyList<(string Name, string? Dept)> People =
        [("Asha Rao", "Finance"), ("Vikram Singh", "Sales"), ("Riya Rao", null)];

    [Theory]
    [InlineData(null, 3)]
    [InlineData("   ", 3)]
    [InlineData("rao", 2)]
    [InlineData("RAO finance", 1)]
    [InlineData("finance asha", 1)]
    [InlineData("rao sales", 0)]
    public void Matching_NeedsEveryWord_InAnyField(string? search, int expected) =>
        Assert.Equal(expected, People.Matching(search, p => p.Name, p => p.Dept).Count);

    [Fact]
    public async Task EmployeeSearch_FindsByNameIdAndEmail_NotByDepartmentTitleStatusOrRole()
    {
        await using var db = new HrmsDbContext(new DbContextOptionsBuilder<HrmsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var finance = new Department { Name = "Finance", Code = "FIN" };
        var sales = new Department { Name = "Sales", Code = "SAL" };
        var asha = Person("E-1", "Asha", "Rao", finance, "Accountant", EmploymentStatus.Active);
        var vikram = Person("E-2", "Vikram", "Rao", sales, "Team 100% Lead", EmploymentStatus.OnLeave);
        db.AddRange(finance, sales, asha, vikram);
        var role = new Role { Name = "HR Manager", Code = "HrManager" };
        db.Add(role);
        db.Add(new User { Email = asha.Email, NormalizedEmail = asha.Email.ToUpperInvariant(), FullName = "Asha Rao", EmployeeId = asha.Id, Role = role, RoleId = role.Id });
        await db.SaveChangesAsync();
        var repo = new EmployeeRepository(db);

        async Task<string> Find(string search) =>
            string.Join(",", (await repo.SearchAsync(search, null, null, 1, 50)).Items.Select(e => e.EmployeeCode));

        Assert.Equal("E-1,E-2", await Find("rao"));
        Assert.Equal("E-1", await Find("asha rao"));
        Assert.Equal("E-2", await Find("e-2"));
        Assert.Equal("E-1", await Find(asha.Email));
        // Department and status have their own filters, so the search box does not repeat them.
        foreach (var other in new[] { "finance", "accountant", "hr manager", "on leave", "100%" }) Assert.Equal("", await Find(other));
        Assert.Equal("", await Find("nobody"));
    }

    [Fact]
    public async Task CompanySearch_FindsByAdministratorAndDatabase()
    {
        await using var db = new HrmsMasterDbContext(new DbContextOptionsBuilder<HrmsMasterDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.AddRange(
            new Company { Name = "Alpha", Code = "ALPHA", AdminFullName = "Asha Rao", AdminEmail = "a@alpha.test", DatabaseName = "HRMSAlpha" },
            new Company { Name = "Beta", Code = "BETA", AdminFullName = "Vikram Singh", AdminEmail = "v@beta.test", DatabaseName = "HRMSBeta" });
        await db.SaveChangesAsync();
        var repo = new CompanyRepository(db);

        Assert.Equal("Alpha", Assert.Single(await repo.ListAsync("asha")).Name);
        Assert.Equal("Beta", Assert.Single(await repo.ListAsync("hrmsbeta")).Name);
        Assert.Equal(2, (await repo.ListAsync(null)).Count);
        Assert.Empty(await repo.ListAsync("%"));
    }

    [Fact]
    public void Paging_AllowsTheFiveHundredRowsThePagesAskFor() =>
        Assert.Equal((1, 500), Paging.Normalise(1, 500));

    private static Employee Person(string code, string first, string last, Department dept, string title, EmploymentStatus status) => new()
    {
        EmployeeCode = code, FirstName = first, LastName = last, Email = $"{first}@x.test".ToLowerInvariant(),
        Department = dept, DepartmentId = dept.Id, JobTitle = title, Status = status,
    };
}
