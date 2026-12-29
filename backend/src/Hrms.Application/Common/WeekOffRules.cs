using Hrms.Application.DTOs;
using Hrms.Domain.Entities;

namespace Hrms.Application.Common;

/// <summary>Extra week-off rules of a shift, e.g. "2nd and 4th Saturday" plus "1st Monday". Stored as "6:2,4;1:1".</summary>
public static class WeekOffRules
{
    public static IReadOnlyList<WeekOffRuleDto> Of(Shift shift)
    {
        // Shifts saved before several rules were possible keep their single rule.
        if (shift.WeekOffRules is null)
        {
            return shift.MonthlyWeekOffDay is { } day && !string.IsNullOrWhiteSpace(shift.MonthlyWeekOffWeeks)
                ? [new WeekOffRuleDto(day, ParseWeeks(shift.MonthlyWeekOffWeeks))]
                : [];
        }

        return shift.WeekOffRules
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.Split(':'))
            .Where(p => p.Length == 2 && int.TryParse(p[0], out _))
            .Select(p => new WeekOffRuleDto(int.Parse(p[0]), ParseWeeks(p[1])))
            .ToList();
    }

    public static bool IsOff(Shift shift, DateOnly date)
    {
        if (shift.WeekOffRules is null && shift.MonthlyWeekOffDay is null) return false;
        var week = ((date.Day - 1) / 7) + 1;
        return Of(shift).Any(r => r.Day == (int)date.DayOfWeek && r.Weeks.Contains(week));
    }

    /// <summary>Replaces every rule the shift had with the given ones.</summary>
    public static void Replace(Shift shift, IReadOnlyList<WeekOffRuleDto> rules)
    {
        var clean = new SortedDictionary<int, SortedSet<int>>();
        foreach (var rule in rules)
        {
            if (rule.Day is < 0 or > 6)
            {
                throw new ValidationException("Week-off weekday must be between 0 (Sunday) and 6 (Saturday).");
            }
            if (rule.Weeks is null || rule.Weeks.Count == 0)
            {
                throw new ValidationException("Choose at least one week of the month for each week-off rule.");
            }
            if (rule.Weeks.Any(w => w is < 1 or > 5))
            {
                throw new ValidationException("Monthly week-off weeks must be numbers between 1 and 5.");
            }
            if (!clean.TryAdd(rule.Day, new SortedSet<int>(rule.Weeks)))
            {
                throw new ValidationException($"There are two week-off rules for {(DayOfWeek)rule.Day}. Put its weeks in one rule.");
            }
        }

        shift.WeekOffRules = string.Join(';', clean.Select(r => $"{r.Key}:{string.Join(',', r.Value)}"));
        var first = clean.FirstOrDefault();
        shift.MonthlyWeekOffDay = clean.Count > 0 ? first.Key : null;
        shift.MonthlyWeekOffWeeks = clean.Count > 0 ? string.Join(',', first.Value) : null;
    }

    private static List<int> ParseWeeks(string weeks) =>
        weeks.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => int.TryParse(w, out var n) ? n : 0)
            .Where(n => n is >= 1 and <= 5)
            .ToList();
}
