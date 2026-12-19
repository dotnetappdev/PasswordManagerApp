using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using VaultGuard.Services.Security;

namespace VaultGuard.WPF.Services;

/// <summary>
/// Keeps "authenticator code accepted at" times in a volatile registry key (HKCU\Software\VaultGuard\TwoFactorTrust),
/// which Windows deletes when you sign out or restart, so "once per Windows sign-in" means exactly that. Each value
/// is DPAPI-protected and bound to its user id, so it can't be read on another account or copied between profiles.
/// </summary>
internal sealed class WpfTwoFactorTrustStore : ITwoFactorTrustStore
{
    private const string KeyPath = @"Software\VaultGuard\TwoFactorTrust";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("VaultGuard.TwoFactorTrust.v1");

    private static string ValueName(string userId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId)))[..32];

    public string? Get(string userId)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        if (key?.GetValue(ValueName(userId)) is not byte[] blob) return null;
        try
        {
            var text = Encoding.UTF8.GetString(ProtectedData.Unprotect(blob, Entropy, DataProtectionScope.CurrentUser));
            var sep = text.LastIndexOf('|');
            return sep > 0 && text[..sep] == userId ? text[(sep + 1)..] : null;
        }
        catch (CryptographicException) { return null; }
    }

    public void Set(string userId, string? value)
    {
        // Volatile: kept in memory by Windows only, never written to disk, removed at sign-out.
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true, RegistryOptions.Volatile);
        if (value == null) { key.DeleteValue(ValueName(userId), throwOnMissingValue: false); return; }
        var blob = ProtectedData.Protect(Encoding.UTF8.GetBytes($"{userId}|{value}"), Entropy, DataProtectionScope.CurrentUser);
        key.SetValue(ValueName(userId), blob, RegistryValueKind.Binary);
    }
}
