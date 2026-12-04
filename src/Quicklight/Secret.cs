using System.Security.Cryptography;
using System.Text;
using Quicklight.Core;

namespace Quicklight;

/// <summary>A secret in settings.json, encrypted with DPAPI so only this Windows user can read it back.</summary>
static class Secret
{
    public static string Protect(string plain) => plain.Length == 0 ? ""
        : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));

    /// <summary>"" when there is none, or it cannot be read (settings copied from another PC or user, or edited by hand).</summary>
    public static string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            Log.Error("secret unreadable", ex);
            return "";
        }
    }
}
