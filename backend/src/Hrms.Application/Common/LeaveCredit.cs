using Hrms.Domain.Entities;
using Hrms.Domain.Enums;

namespace Hrms.Application.Common;

/// <summary>
/// Works out leave credit from the leave type's rule each time it is needed, so there is no nightly job to
/// miss and changing or deleting a leave always corrects the balance.
/// </summary>
public static class LeaveCredit
{
    public const string Yearly = "Yearly";
    public const string Monthly = "Monthly";

    public sealed record Position(decimal CarriedForward, decimal Credited, decimal Adjusted, decimal Used)
    {
        public decimal Total => Math.Max(0, CarriedForward + Credited + Adjusted);
        public decimal Balance => Math.Max(0, Total - Used);
    }

    /// <param name="asOf">Monthly credit is counted up to and including this date's month.</param>
    /// <param name="requests">This employee's leave that uses up balance.</param>
    /// <param name="adjustments">This employee's HR adjustments for every year.</param>
    public static Position For(
        LeaveType type,
        DateOnly? joinDate,
        int year,
        DateOnly asOf,
        IEnumerable<LeaveRequest> requests,
        IEnumerable<LeaveBalanceAdjustment> adjustments)
    {
        var leaves = requests.Where(r => r.LeaveTypeId == type.Id).ToList();
        var changes = adjustments.Where(a => a.LeaveTypeId == type.Id).ToList();

        var carried = 0m;
        if (type.CarryForwardMaxDays > 0 && type.CarryForwardFromYear is { } since)
        {
            for (var y = Math.Max(since, joinDate?.Year ?? since); y < year; y++)
            {
                carried = Math.Min(type.CarryForwardMaxDays, InYear(type, joinDate, y, new DateOnly(y, 12, 31), carried, leaves, changes).Balance);
            }
        }

        return InYear(type, joinDate, year, asOf, carried, leaves, changes);
    }

    private static Position InYear(
        LeaveType type, DateOnly? joinDate, int year, DateOnly asOf, decimal carried,
        List<LeaveRequest> leaves, List<LeaveBalanceAdjustment> changes)
    {
        var adjusted = (decimal)changes.Where(a => a.Year == year).Sum(a => a.Days);
        var used = leaves.Sum(r => DaysBetween(r, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31)));
        var limit = type.MaxBalance ?? decimal.MaxValue;
        var credited = 0m;

        if (type.CreditFrequency != Monthly)
        {
            credited = Math.Min(type.MaxDaysPerYear, Math.Max(0, limit - carried));
        }
        else if (joinDate is null || joinDate.Value.Year <= year)
        {
            var firstMonth = joinDate?.Year == year ? joinDate.Value.Month : 1;
            var lastMonth = asOf.Year > year ? 12 : asOf.Year == year ? asOf.Month : 1;
            var running = carried + adjusted;
            for (var month = firstMonth; month <= lastMonth; month++)
            {
                var credit = Math.Min(type.MaxDaysPerYear / 12m, Math.Max(0, limit - running));
                credited += credit;
                var start = new DateOnly(year, month, 1);
                running += credit - leaves.Sum(r => DaysBetween(r, start, start.AddMonths(1).AddDays(-1)));
            }
            credited = Math.Round(credited, 2);
        }

        return new Position(carried, credited, adjusted, used);
    }

    /// <summary>The leave's days that fall in the period. Days are used up from the start of the leave.</summary>
    private static decimal DaysBetween(LeaveRequest leave, DateOnly from, DateOnly to)
    {
        if (leave.FromDate > to || leave.ToDate < from) return 0;
        if (leave.FromDate >= from && leave.ToDate <= to) return leave.Days;
        var first = leave.FromDate > from ? leave.FromDate : from;
        var last = leave.ToDate < to ? leave.ToDate : to;
        return Math.Min(leave.Days, last.DayNumber - first.DayNumber + 1);
    }

    /// <summary>A leave over New Year uses days of both years. This is what one of them loses.</summary>
    public static decimal UsedIn(int year, LeaveType type, IEnumerable<LeaveRequest> leaves) =>
        leaves.Where(r => r.LeaveTypeId == type.Id).Sum(r => DaysBetween(r, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31)));

    public static IEnumerable<LeaveRequest> Approved(IEnumerable<LeaveRequest> requests) =>
        requests.Where(r => r.Status == LeaveStatus.Approved);
}
