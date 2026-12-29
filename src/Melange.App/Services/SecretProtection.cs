using System.Security.Cryptography;
using System.Text;

namespace Melange.App.Services;

/// <summary>Encrypts what must not be readable in the settings file, for this Windows user only.</summary>
public static class SecretProtection
{
    /// <summary>The encrypted text; null where there is no safe way to keep it (not on Windows).</summary>
    public static string? Protect(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return OperatingSystem.IsWindows()
            ? Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), optionalEntropy: null, DataProtectionScope.CurrentUser))
            : null;
    }

    /// <summary>What <see cref="Protect"/> encrypted; null for nothing, or when another user or computer encrypted it.</summary>
    public static string? Unprotect(string? encrypted)
    {
        if (string.IsNullOrEmpty(encrypted) || !OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted), optionalEntropy: null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
