using System;
using System.Security.Cryptography;
using System.Text;

namespace CohConverter.App.Services;

/// <summary>
/// Keeps the user's Vault API token encrypted at rest. On Windows it uses DPAPI for the current user, so the
/// saved value only decrypts for this Windows account on this PC. Other platforms use session memory.
/// </summary>
public static class TokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CohConverterCalc.VaultToken.v1");
    private static string? _session;
    public static void Clear() => _session = null;

    public static string Protect(string token)
    {
        var bytes = Encoding.UTF8.GetBytes(token.Trim());
        if (OperatingSystem.IsWindows())
            return "dpapi:" + Convert.ToBase64String(ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser));
        _session = token.Trim();
        return "session:";
    }

    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        try
        {
            if (stored.StartsWith("dpapi:", StringComparison.Ordinal) && OperatingSystem.IsWindows())
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored[6..]), Entropy, DataProtectionScope.CurrentUser));
            if (stored == "session:") return _session;
        }
        catch (Exception)
        {
            // Saved under another Windows account or corrupted: treat as no token.
        }
        return null;
    }

    public static bool IsEncrypted => OperatingSystem.IsWindows();
}
