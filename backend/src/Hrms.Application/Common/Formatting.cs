using System.Globalization;

namespace Hrms.Application.Common;

/// <summary>Small presentation helpers shared by the mapping code.</summary>
public static class Formatting
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static string Initials(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "—";
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(parts.Take(2).Select(p => char.ToUpperInvariant(p[0])));
    }

    public static string ShortDate(DateOnly date) => date.ToString("MMM d", Culture);

    public static string ShortDate(DateTime date) => date.ToString("MMM d", Culture);

    public static string FullDate(DateOnly date) => date.ToString("MMM d, yyyy", Culture);

    public static string MonthName(int month) => Culture.DateTimeFormat.GetAbbreviatedMonthName(month);

    public static string MonthYear(int month, int year) => $"{Culture.DateTimeFormat.GetMonthName(month)} {year}";

    public static string DayName(DateOnly date) => date.DayOfWeek.ToString();

    /// <summary>Compact relative label such as "2h ago" / "3d ago".</summary>
    public static string Relative(DateTime utc)
    {
        var delta = DateTime.UtcNow - utc;
        if (delta.TotalMinutes < 1) return "just now";
        if (delta.TotalMinutes < 60) return $"{(int)delta.TotalMinutes}m ago";
        if (delta.TotalHours < 24) return $"{(int)delta.TotalHours}h ago";
        if (delta.TotalDays < 7) return $"{(int)delta.TotalDays}d ago";
        if (delta.TotalDays < 30) return $"{(int)(delta.TotalDays / 7)}w ago";
        return $"{(int)(delta.TotalDays / 30)}mo ago";
    }

    public static string Money(decimal value, string currency = "$") =>
        $"{currency}{value.ToString("N0", Culture)}";

    public static string CurrencySymbol(string? currencyCode) => (currencyCode ?? "INR").Trim().ToUpperInvariant() switch
    {
        "USD" => "$",
        "EUR" => "€",
        "GBP" => "£",
        "AED" => "AED ",
        _ => "₹",
    };

    public static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            return TimeZoneInfo.FindSystemTimeZoneById("India Standard Time");
        }

        var trimmed = timeZoneId.Trim();
        if (TimeZoneInfo.TryFindSystemTimeZoneById(trimmed, out var tz)) return tz;
        if (trimmed.StartsWith("UTC", StringComparison.OrdinalIgnoreCase)) return TimeZoneInfo.Utc;

        var cleanId = trimmed;
        var parenIdx = cleanId.IndexOf('(');
        if (parenIdx > 0)
        {
            cleanId = cleanId[..parenIdx].Trim();
            if (TimeZoneInfo.TryFindSystemTimeZoneById(cleanId, out var tzParen)) return tzParen;
        }

        var lower = cleanId.ToLowerInvariant();
        if (lower.Contains("kolkata") || lower.Contains("calcutta") || lower.Contains("india") || lower.Contains("ist"))
        {
            return TimeZoneInfo.FindSystemTimeZoneById("India Standard Time");
        }
        if (lower.Contains("dubai") || lower.Contains("gst"))
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Arabian Standard Time");
        }

        return TimeZoneInfo.Utc;
    }

    public static string HolidayDayLabel(DateOnly start, DateOnly? end)
    {
        if (end is { } e && e > start)
        {
            var days = e.DayNumber - start.DayNumber + 1;
            return $"{start.ToString("ddd", Culture)} - {e.ToString("ddd", Culture)} ({days} days)";
        }

        return start.DayOfWeek.ToString();
    }

    public static string Time(TimeOnly? time) => time?.ToString("HH:mm", Culture) ?? "—";
}
