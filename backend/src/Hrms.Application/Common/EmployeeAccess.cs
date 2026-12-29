using Hrms.Application.Abstractions.Persistence;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;

namespace Hrms.Application.Common;

/// <summary>
/// The one rule for who may still use the system while leaving: people serving notice keep access until the
/// end of their final working day (company time), unless HR marks their access as revoked earlier.
/// </summary>
public static class EmployeeAccess
{
    public static bool IsServingNotice(EmploymentStatus status, IEnumerable<OffboardingRecord> records, DateOnly today) =>
        status == EmploymentStatus.Offboarding && records.Any(o =>
            o.Status is OffboardingStatus.Pending or OffboardingStatus.InProgress && !o.AccessRevoked && o.FinalWorkingDate >= today);

    public static bool IsBlocked(EmploymentStatus status, IReadOnlyCollection<OffboardingRecord> records, DateOnly today) =>
        status is EmploymentStatus.Terminated or EmploymentStatus.Resigned ||
        records.Any(o => o.Status == OffboardingStatus.Completed || (o.AccessRevoked && o.Status != OffboardingStatus.Cancelled)) ||
        (status == EmploymentStatus.Offboarding && !IsServingNotice(status, records, today));

    /// <summary>Whether the person's login should be switched on: working, on leave, or serving notice.</summary>
    public static bool MaySignIn(EmploymentStatus status, IReadOnlyCollection<OffboardingRecord> records, DateOnly today) =>
        status is EmploymentStatus.Active or EmploymentStatus.OnLeave || IsServingNotice(status, records, today);

    public static async Task<bool> IsBlockedAsync(IUnitOfWork uow, Employee? employee, CancellationToken ct = default)
    {
        if (employee is null) return false;
        if (employee.Status is EmploymentStatus.Terminated or EmploymentStatus.Resigned) return true;

        var records = await uow.OffboardingRecords.ToListAsync(
            uow.OffboardingRecords.Query().Where(o => o.EmployeeId == employee.Id), ct);
        var today = employee.Status == EmploymentStatus.Offboarding ? await CompanyTodayAsync(uow, ct) : default;
        return IsBlocked(employee.Status, records, today);
    }

    /// <summary>Employees serving notice who are still expected at work on the given date.</summary>
    public static async Task<HashSet<Guid>> ServingNoticeIdsAsync(IUnitOfWork uow, DateOnly date, CancellationToken ct = default) =>
        (await uow.OffboardingRecords.ToListAsync(
            uow.OffboardingRecords.Query().Where(o =>
                (o.Status == OffboardingStatus.Pending || o.Status == OffboardingStatus.InProgress) &&
                !o.AccessRevoked && o.FinalWorkingDate >= date), ct))
        .Select(o => o.EmployeeId)
        .ToHashSet();

    public static async Task<DateOnly> CompanyTodayAsync(IUnitOfWork uow, CancellationToken ct = default)
    {
        var settings = await uow.CompanySettings.FirstOrDefaultAsync(
            uow.CompanySettings.Query().OrderBy(c => c.CreatedAtUtc), ct);
        return Today(settings?.TimeZone);
    }

    public static DateOnly Today(string? timeZone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Formatting.ResolveTimeZone(timeZone)));
}
