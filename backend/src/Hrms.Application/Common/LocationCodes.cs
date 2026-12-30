using System.ComponentModel.DataAnnotations;

namespace Hrms.Application.Common;

/// <summary>
/// The codes saved next to a country and state name. Both come from the browser's location list; a name typed by hand has none.
/// Cities have no code: the list only has row numbers for them, and those change between versions.
/// </summary>
public static class LocationCodes
{
    /// <summary>
    /// The code to save. A code sent by the form wins and an empty one clears it. When only the name is sent, the saved code
    /// is kept for the same name and dropped for a new one, so a code never belongs to another place.
    /// </summary>
    public static string? Resolve(string? sentCode, string? name, string? savedName, string? savedCode)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (sentCode is not null)
        {
            return string.IsNullOrWhiteSpace(sentCode) ? null : sentCode.Trim().ToUpperInvariant();
        }

        return string.Equals(name.Trim(), savedName?.Trim(), StringComparison.OrdinalIgnoreCase) ? savedCode : null;
    }
}

/// <summary>Two letters, for example IN.</summary>
public sealed class CountryCodeAttribute() : RegularExpressionAttribute("^[A-Za-z]{2}$");

/// <summary>The state part only, for example GJ.</summary>
public sealed class StateCodeAttribute() : RegularExpressionAttribute("^[A-Za-z0-9-]{1,10}$");
