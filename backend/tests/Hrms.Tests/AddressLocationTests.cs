using System.ComponentModel.DataAnnotations;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Persistence.Master;
using Hrms.Infrastructure.Persistence.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hrms.Tests;

/// <summary>
/// Employee, company and branch addresses keep the country and state codes next to the names.
/// Addresses saved before the codes existed must stay as they are.
/// </summary>
public sealed class AddressLocationTests
{
    private readonly HrmsDbContext _db = new(new DbContextOptionsBuilder<HrmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly UnitOfWork _uow;
    private readonly Department _dept = new() { Name = "Sales", Code = "S" };

    public AddressLocationTests()
    {
        _uow = new UnitOfWork(_db);
        _db.AddRange(_dept, new Role { Name = "Employee", Code = "Employee", IsSystem = true });
        _db.SaveChanges();
    }

    [Theory]
    [InlineData("gj", "Gujarat", null, null, "GJ")]          // picked from the list
    [InlineData("", "Gujarat", "Gujarat", "GJ", null)]       // typed by hand: the form clears the code
    [InlineData("GJ", "", "Gujarat", "GJ", null)]            // no name, no code
    [InlineData(null, "gujarat ", "Gujarat", "GJ", "GJ")]    // older caller, same name
    [InlineData(null, "Kerala", "Gujarat", "GJ", null)]      // older caller, new name: the old code would be wrong
    public void Code_AlwaysBelongsToTheSavedName(string? sent, string? name, string? savedName, string? savedCode, string? expected) =>
        Assert.Equal(expected, LocationCodes.Resolve(sent, name, savedName, savedCode));

    [Fact]
    public async Task Employee_SavesAndReturnsCodes()
    {
        var service = Employees();
        var created = await service.CreateAsync(NewEmployee() with { City = "Surat", State = "Gujarat", StateCode = "GJ", Country = "India", CountryCode = "IN" });
        Assert.Equal(("Surat", "Gujarat", "GJ", "India", "IN"), Place(await service.GetAsync(created.Id)));

        await service.UpdateAsync(created.Id, Update() with { City = "My Village", State = "Kerala", StateCode = "KL", Country = "India", CountryCode = "IN" });
        Assert.Equal(("My Village", "Kerala", "KL", "India", "IN"), Place(await service.GetAsync(created.Id)));
    }

    [Fact]
    public async Task Employee_OldAddressStaysWhenTheFormDoesNotSendIt()
    {
        var old = new Employee
        {
            EmployeeCode = "EMP-1", FirstName = "Asha", LastName = "Rao", Email = "asha@x.test", JobTitle = "Worker", Department = _dept,
            JoinDate = new DateOnly(2024, 1, 1), Address = "12 Ring Road", City = "Bombay", State = "MH", Country = "Bharat",
        };
        _db.Add(old);
        await _db.SaveChangesAsync();

        await Employees().UpdateAsync(old.Id, Update());

        var saved = await _db.Employees.AsNoTracking().SingleAsync(e => e.Id == old.Id);
        Assert.Equal(("12 Ring Road", "Bombay", "MH", "Bharat"), (saved.Address, saved.City, saved.State, saved.Country));
        Assert.Null(saved.StateCode);
        Assert.Null(saved.CountryCode);
    }

    [Fact]
    public async Task Company_SavesCodes_AndAnOlderCallerDoesNotWipeTheState()
    {
        var service = Company();
        var request = new SaveCompanySettingsRequest("Acme", "hr@acme.test", "Asia/Kolkata", City: "Surat", Country: "India");
        var saved = await service.UpdateAsync(request with { State = "Gujarat", StateCode = "GJ", CountryCode = "IN" });
        Assert.Equal(("Surat", "Gujarat", "GJ", "India", "IN"), (saved.City, saved.State, saved.StateCode, saved.Country, saved.CountryCode));

        saved = await service.UpdateAsync(request);
        Assert.Equal(("Gujarat", "GJ", "IN"), (saved.State, saved.StateCode, saved.CountryCode));

        saved = await service.UpdateAsync(request with { Country = "Nepal", State = "", StateCode = "", CountryCode = "NP" });
        Assert.Equal((null, null, "NP"), (saved.State, saved.StateCode, saved.CountryCode));
    }

    [Fact]
    public async Task Branch_SavesCodes_AndKeepsAddressThatWasNotSent()
    {
        var service = new OrganizationService(_uow);
        var request = new SaveBranchRequest("Surat HQ", "Ring Road", "Asha Rao", 5);
        var branch = await service.CreateBranchAsync(request with { City = "Surat", State = "Gujarat", StateCode = "GJ", Country = "India", CountryCode = "IN" });

        await service.UpdateBranchAsync(branch.Id, request with { Location = "New Road" });
        var saved = Assert.Single(await service.GetBranchesAsync());
        Assert.Equal(("New Road", "Surat", "Gujarat", "GJ", "India", "IN"), (saved.Location, saved.City, saved.State, saved.StateCode, saved.Country, saved.CountryCode));

        saved = await service.UpdateBranchAsync(branch.Id, request with { City = "" });
        Assert.Null(saved.City);
        Assert.Equal("Gujarat", saved.State);
    }

    [Fact]
    public void WrongCodesAndLongNamesAreRefused()
    {
        // The API checks these attributes on the request before any service runs.
        foreach (var type in new[] { typeof(CreateEmployeeRequest), typeof(UpdateEmployeeRequest), typeof(SaveCompanySettingsRequest), typeof(SaveBranchRequest) })
        {
            bool Ok(string field, string? value) => type.GetConstructors().Single(c => c.GetParameters().Length > 1).GetParameters().Single(p => p.Name == field)
                .GetCustomAttributes(typeof(ValidationAttribute), true).Cast<ValidationAttribute>().All(a => a.IsValid(value));

            Assert.True(Ok("CountryCode", "IN") && Ok("CountryCode", null) && Ok("CountryCode", ""), type.Name);
            Assert.False(Ok("CountryCode", "IND") || Ok("CountryCode", "1N"), type.Name);
            Assert.True(Ok("StateCode", "GJ") && Ok("StateCode", "19999") && Ok("StateCode", ""), type.Name);
            Assert.False(Ok("StateCode", "<b>") || Ok("StateCode", "ABCDEFGHIJK"), type.Name);
            foreach (var name in new[] { "City", "State", "Country" })
            {
                Assert.True(Ok(name, new string('x', 60)), type.Name);
                Assert.False(Ok(name, new string('x', 81)), type.Name);
            }
        }
    }

    private static (string?, string?, string?, string?, string?) Place(EmployeeDetailDto e) => (e.City, e.State, e.StateCode, e.Country, e.CountryCode);

    private EmployeeService Employees() => new(_uow, new TestCurrentUser(), new FakePasswordHasher(), new FakeEmailSender());

    private CompanyService Company()
    {
        var master = new MasterUnitOfWork(new HrmsMasterDbContext(new DbContextOptionsBuilder<HrmsMasterDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options));
        return new CompanyService(_uow, master, new StubTenantContext(), new TenantResolutionService(master, new FakeTenantDatabaseService()), new ConfigurationBuilder().Build());
    }

    private CreateEmployeeRequest NewEmployee() => new(
        Salutation: null, FirstName: "Asha", MiddleName: null, LastName: "Rao", Email: "asha@x.test", Phone: null, DepartmentId: _dept.Id,
        DesignationId: null, BranchId: null, ShiftId: null, ReportingManagerId: null, JobTitle: "Worker", Grade: null, EmploymentType: EmploymentType.FullTime,
        JoinDate: new DateOnly(2024, 1, 1), BasicSalary: 1000, HousingAllowance: 0, TransportAllowance: 0, MobileAllowance: 0, OtherAllowances: 0, Currency: "INR");

    private UpdateEmployeeRequest Update() => new(
        Salutation: null, FirstName: "Asha", MiddleName: null, LastName: "Rao", Email: "asha@x.test", Phone: null, DepartmentId: _dept.Id,
        DesignationId: null, BranchId: null, ReportingManagerId: null, JobTitle: "Worker", Grade: null, EmploymentType: EmploymentType.FullTime,
        Status: EmploymentStatus.Active, JoinDate: new DateOnly(2024, 1, 1), NoticePeriodDays: 30, BasicSalary: 1000, HousingAllowance: 0, TransportAllowance: 0,
        MobileAllowance: 0, OtherAllowances: 0, Currency: "INR", BankName: null, AccountName: null, AccountNumber: null, IfscCode: null, PaymentMode: PaymentMode.BankTransfer,
        PassportNumber: null, PassportExpiry: null, VisaNumber: null, VisaExpiry: null, EmiratesId: null);

    private sealed class TestCurrentUser : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId { get; } = Guid.NewGuid();
        public string? Email => "caller@x.test";
        public string? Role => "HR Manager";
        public Guid? EmployeeId => null;
        public Guid? CompanyId { get; } = Guid.NewGuid();
        public IReadOnlyCollection<Guid> TeamEmployeeIds => [];
        public bool IsInRole(string role) => string.Equals(Role, role, StringComparison.OrdinalIgnoreCase);
    }
}
