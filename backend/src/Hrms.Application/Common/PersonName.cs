using System.Text;
using System.Text.RegularExpressions;

namespace Hrms.Application.Common;

/// <summary>The one set of rules for people's names, in any language.</summary>
public static partial class PersonName
{
    // Letters of any script, their vowel signs (needed by Indian languages) and the invisible joiners those scripts use.
    [GeneratedRegex(@"^\p{L}[\p{L}\p{M}\u200C\u200D '\u2019.\-]*$")]
    private static partial Regex Allowed();

    public static string? Clean(string? value, string label, bool required, int minLetters = 1)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return required ? throw new ValidationException($"{label} is required.") : null;
        }

        var clean = Regex.Replace(value.Trim(), @"\s+", " ").Normalize(NormalizationForm.FormC);
        if (clean.Length > 50)
        {
            throw new ValidationException($"{label} cannot exceed 50 characters.");
        }
        if (!Allowed().IsMatch(clean))
        {
            throw new ValidationException($"{label} can only contain letters, spaces, hyphens, apostrophes, and periods (no numbers or symbols).");
        }
        if (Regex.Count(clean, @"[\p{L}\p{M}]") < minLetters)
        {
            throw new ValidationException($"{label} must contain at least {minLetters} letter(s).");
        }
        return clean;
    }

    /// <summary>Refuses one word typed into two of the three name fields.</summary>
    public static void EnsureDifferent(string first, string? middle, string last)
    {
        static bool Same(string? a, string? b) =>
            !string.IsNullOrWhiteSpace(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        if (Same(first, last) || Same(first, middle) || Same(middle, last))
        {
            throw new ValidationException("First, middle and last name cannot be the same word.");
        }
    }
}
