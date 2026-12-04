namespace Hrms.Application.Common;

/// <summary>
/// Central password policy validator enforced across activation, onboarding password setup, and password changes.
/// </summary>
public static class PasswordValidator
{
    public const int MinimumLength = 8;

    public static void ValidateOrThrow(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinimumLength)
        {
            throw new ValidationException($"Password must be at least {MinimumLength} characters long.");
        }

        if (!password.Any(char.IsUpper))
        {
            throw new ValidationException("Password must contain at least one uppercase letter (A-Z).");
        }

        if (!password.Any(char.IsLower))
        {
            throw new ValidationException("Password must contain at least one lowercase letter (a-z).");
        }

        if (!password.Any(char.IsDigit))
        {
            throw new ValidationException("Password must contain at least one number (0-9).");
        }

        if (!password.Any(ch => !char.IsLetterOrDigit(ch)))
        {
            throw new ValidationException("Password must contain at least one special character (e.g. @, #, $, !, %)." );
        }
    }
}
