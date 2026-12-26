using System.Security.Cryptography;
using System.Text;

namespace Hrms.Application.Common;

/// <summary>
/// Fingerprint of a user's stored password hash. It is embedded in access tokens so that
/// changing the password invalidates every token issued before the change.
/// </summary>
public static class CredentialStamp
{
    public const string ClaimType = "cstamp";

    public static string? Compute(string? passwordHash) =>
        string.IsNullOrEmpty(passwordHash)
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash)))[..24];
}
