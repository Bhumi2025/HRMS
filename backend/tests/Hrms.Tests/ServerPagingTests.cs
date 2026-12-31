using Hrms.Api.Services;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Application.Services;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hrms.Tests;

/// <summary>
/// Tables ask the server for one page at a time. Reading every page must give every row exactly once,
/// even when many rows share the same time, and the total must count all matches.
/// </summary>
public sealed class ServerPagingTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly DateTime SameMoment = new(2026, 1, 5, 9, 0, 0, DateTimeKind.Utc);

    private readonly HrmsDbContext _db = new(new DbContextOptionsBuilder<HrmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly UnitOfWork _uow;
    private readonly TestCurrentUser _hr = new() { Role = "HR Manager" };
    private readonly List<Employee> _people = [];
    private readonly LeaveType _casual = new() { Name = "Casual Leave" }, _sick = new() { Name = "Sick Leave" };

    public ServerPagingTests()
    {
        _uow = new UnitOfWork(_db);
        _db.Add(new CompanySettings { CompanyName = "Test", TimeZone = "UTC", WorkingDaysPerWeek = 7 });
        _db.AddRange(_casual, _sick);
        var depts = new[] { new Department { Name = "Sales", Code = "S" }, new Department { Name = "Finance", Code = "F" } };
        for (var i = 1; i <= 20; i++)
        {
            _people.Add(new Employee
            {
                EmployeeCode = $"EMP-{i}", FirstName = $"P{(char)('A' + 20 - i)}", LastName = "Rao", Email = $"p{i}@x.test", JobTitle = "Worker",
                Department = depts[i % 2], JoinDate = new DateOnly(2020, 1, 1).AddDays(i), Status = i > 17 ? EmploymentStatus.OnLeave : EmploymentStatus.Active,
            });
        }
        _db.AddRange(_people);
        _db.SaveChanges();
    }

    private static async Task<List<T>> EveryPage<T>(Func<int, Task<(IReadOnlyList<T> Items, int Total)>> read, int size, int expectedTotal)
    {
        var all = new List<T>();
        for (var page = 1; page <= (expectedTotal + size - 1) / size; page++)
        {
            var (items, total) = await read(page);
            Assert.Equal(expectedTotal, total);
            Assert.InRange(items.Count, 1, size);
            all.AddRange(items);
        }
        Assert.Empty((await read((expectedTotal + size - 1) / size + 1)).Items);
        return all;
    }

    [Theory]
    [InlineData("id", false, "EMP-1", "EMP-20")]
    [InlineData("id", true, "EMP-20", "EMP-1")]
    [InlineData("name", false, "EMP-20", "EMP-1")]
    [InlineData("join", true, "EMP-20", "EMP-1")]
    [InlineData("dept", false, "EMP-1", "EMP-8")]
    [InlineData("nonsense", false, "EMP-1", "EMP-9")]
    public async Task Employees_AreSortedAndPagedOnTheServer(string sort, bool descending, string first, string last)
    {
        var service = new EmployeeService(_uow, _hr, new FakePasswordHasher(), new FakeEmailSender());
        var all = await EveryPage(async page =>
        {
            var result = await service.SearchAsync(new EmployeeQuery(Page: page, PageSize: 8, Sort: sort, Descending: descending));
            return (result.Items, result.Total);
        }, 8, 20);

        Assert.Equal(20, all.Select(e => e.Id).Distinct().Count());
        Assert.Equal((first, last), (all[0].EmployeeCode, all[^1].EmployeeCode));
    }

    [Fact]
    public async Task Employees_TotalFollowsTheFilters()
    {
        var service = new EmployeeService(_uow, _hr, new FakePasswordHasher(), new FakeEmailSender());
        var onLeave = await service.SearchAsync(new EmployeeQuery(Status: EmploymentStatus.OnLeave, PageSize: 2));
        Assert.Equal((2, 3), (onLeave.Items.Count, onLeave.Total));
        var finance = (await _db.Departments.SingleAsync(d => d.Name == "Finance")).Id;
        Assert.Equal(10, (await service.SearchAsync(new EmployeeQuery(DepartmentId: finance, PageSize: 1))).Total);
    }

    [Fact]
    public async Task LeaveRequests_SentAtTheSameMoment_AreNeverRepeatedOrMissed()
    {
        AddLeaves(LeaveStatus.Approved, 9);
        AddLeaves(LeaveStatus.Pending, 4);
        var service = new LeaveService(_uow, _hr);

        var all = await EveryPage(async page =>
        {
            var result = await service.SearchAsync(null, null, page, 5);
            return (result.Items, result.Total);
        }, 5, 13);
        Assert.Equal(13, all.Select(r => r.Id).Distinct().Count());
        Assert.All(all.Take(4), r => Assert.Equal("Pending", r.Status));

        Assert.Equal(4, (await service.SearchAsync(null, null, 1, 2, leaveType: "Sick Leave")).Total);
        Assert.Equal(0, (await service.SearchAsync(null, LeaveStatus.Rejected, 1, 2)).Total);
    }

    [Fact]
    public async Task Approvals_PageAcrossLeaveOvertimeAndCorrections()
    {
        AddLeaves(LeaveStatus.Pending, 7);
        AddCorrections(6);
        for (var i = 0; i < 5; i++)
            _db.Add(new ApprovalRequest { EmployeeId = _people[i].Id, Type = ApprovalType.Overtime, Title = "OT", Details = "2h", Status = ApprovalStatus.Pending, SubmittedAtUtc = SameMoment });
        await _db.SaveChangesAsync();
        var service = new ApprovalService(_uow, _hr, new AttendanceService(_uow, _hr));

        foreach (var (type, expected) in new[] { ((ApprovalType?)null, 18), (ApprovalType.Leave, 7), (ApprovalType.Overtime, 5), (ApprovalType.Regularization, 6) })
        {
            var all = await EveryPage(async page =>
            {
                var result = await service.SearchAsync(ApprovalStatus.Pending, type, page, 4);
                return (result.Items, result.Total);
            }, 4, expected);
            Assert.Equal(expected, all.Select(a => a.Id).Distinct().Count());
        }
        Assert.Equal(18, (await service.GetSummaryAsync()).TotalPending);
        Assert.Equal(18, (await service.SearchAsync(null, null, 1, 4)).Total);
    }

    [Fact]
    public async Task Corrections_ArePaged_AndATeamManagerPagesThroughTheTeamOnly()
    {
        AddCorrections(10);
        var all = await EveryPage(async page =>
        {
            var result = await new AttendanceService(_uow, _hr).SearchRegularizationsAsync(ApprovalStatus.Pending, page, 3);
            return (result.Items, result.Total);
        }, 3, 10);
        Assert.Equal(10, all.Select(r => r.Id).Distinct().Count());

        var team = new TestCurrentUser { Role = TeamAccess.RoleName, EmployeeId = _people[19].Id, TeamEmployeeIds = [_people[0].Id, _people[1].Id] };
        var mine = await new AttendanceService(_uow, team).SearchRegularizationsAsync(null, 1, 1);
        Assert.Equal((1, 2), (mine.Items.Count, mine.Total));
    }

    [Fact]
    public async Task DailyAttendance_CountsTheWholeDay_WhateverIsSearchedOrFiltered()
    {
        foreach (var e in _people.Take(9))
            _db.Add(new AttendanceRecord { EmployeeId = e.Id, Date = Today, Status = AttendanceStatus.Present, CheckIn = new TimeOnly(9, 0) });
        await _db.SaveChangesAsync();
        var service = new AttendanceService(_uow, _hr);

        var all = await EveryPage(async page =>
        {
            var day = await service.GetDailyPageAsync(Today, null, null, page, 8);
            Assert.Equal((9, 8, 3), (day.PresentCount, day.AbsentCount, day.OnLeaveCount));
            return (day.Items, day.Total);
        }, 8, 20);
        Assert.Equal(20, all.Select(p => p.EmployeeId).Distinct().Count());

        var onLeave = await service.GetDailyPageAsync(Today, null, "On Leave", 1, 2);
        Assert.Equal((2, 3, 9), (onLeave.Items.Count, onLeave.Total, onLeave.PresentCount));
        Assert.Equal(1, (await service.GetDailyPageAsync(Today, "EMP-20", "", 1, 8)).Total);
    }

    [Theory]
    [InlineData("?page=2&pageSize=3", "4,5,6", 2)]
    [InlineData("?page=3&pageSize=3", "7", 3)]
    [InlineData("?page=9&pageSize=3", "", 9)]
    [InlineData("?page=x&pageSize=-1", "1,2,3,4,5,6,7", 1)]
    [InlineData("?page=2147483647&pageSize=500", "", int.MaxValue)]
    public void PagedLists_SendOnePageAndTheTotal(string query, string expected, int page)
    {
        var result = Assert.IsType<PagedResult<object>>(Read(query));
        Assert.Equal((expected, 7, page), (string.Join(",", result.Items), result.Total, result.Page));
    }

    [Fact]
    public void PagedLists_StayWhole_WhenNoPageIsAsked() => Assert.IsType<int[]>(Read("?search=x"));

    private static object? Read(string query)
    {
        var http = new DefaultHttpContext();
        http.Request.QueryString = new QueryString(query);
        var context = new ResultExecutingContext(
            new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new OkObjectResult(Enumerable.Range(1, 7).ToArray()), new object());
        new PagedAttribute().OnResultExecuting(context);
        return ((ObjectResult)context.Result).Value;
    }

    private void AddLeaves(LeaveStatus status, int count)
    {
        for (var i = 0; i < count; i++)
            _db.Add(new LeaveRequest
            {
                EmployeeId = _people[i].Id, LeaveType = status == LeaveStatus.Pending ? _sick : _casual, FromDate = Today.AddDays(30), ToDate = Today.AddDays(30),
                Days = 1, Reason = "Trip", Status = status, SubmittedAtUtc = SameMoment,
            });
        _db.SaveChanges();
    }

    private void AddCorrections(int count)
    {
        for (var i = 0; i < count; i++)
            _db.Add(new RegularizationRequest
            {
                EmployeeId = _people[i].Id, Date = Today.AddDays(-1), InTime = new TimeOnly(9, 0), OutTime = new TimeOnly(18, 0), Reason = "Forgot",
                Status = ApprovalStatus.Pending, SubmittedAtUtc = SameMoment,
            });
        _db.SaveChanges();
    }

    private sealed class TestCurrentUser : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId { get; } = Guid.NewGuid();
        public string? Email => "caller@x.test";
        public string? Role { get; init; }
        public Guid? EmployeeId { get; init; }
        public Guid? CompanyId { get; } = Guid.NewGuid();
        public IReadOnlyCollection<Guid> TeamEmployeeIds { get; init; } = [];
        public bool IsInRole(string role) => string.Equals(Role, role, StringComparison.OrdinalIgnoreCase);
    }
}
