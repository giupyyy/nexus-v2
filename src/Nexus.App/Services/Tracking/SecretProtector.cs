using System.Security.Cryptography;
using System.Text;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// Protects API keys with Windows DPAPI (current user). Secrets are stored encrypted and never logged.
/// </summary>
public static class SecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NEXUS.Tracking.v1");

    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return string.Empty;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(plain);
            var protectedBytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(protectedBytes);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string Unprotect(string protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64)) return string.Empty;
        try
        {
            var protectedBytes = Convert.FromBase64String(protectedBase64);
            var bytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static bool CanUnprotect(string protectedBase64) =>
        !string.IsNullOrWhiteSpace(protectedBase64) && Unprotect(protectedBase64).Length > 0;

    /// <summary>Returns a masked hint that never reveals any character of the key.</summary>
    public static string Mask(string secret) =>
        string.IsNullOrEmpty(secret) ? string.Empty : new string('•', 8);
}
