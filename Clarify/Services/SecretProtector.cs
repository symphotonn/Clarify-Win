using System.Security.Cryptography;
using System.Text;

namespace Clarify.Windows.Services;

/// <summary>Encrypts API keys for the settings file with Windows DPAPI, tied to the signed-in
/// Windows user: another account, or another PC the file is copied to, can't read them. A stored
/// value looks like <c>dpapi:BASE64</c>; anything else is a plain key from before encryption.</summary>
public static class SecretProtector
{
    public const string Prefix = "dpapi:";

    // Extra input DPAPI mixes in, so another app of the same user can't decrypt by accident.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Clarify.Windows.ApiKey.v1");

    public static bool IsProtected(string? value) =>
        value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>The value as stored: encrypted, or empty for an empty key.</summary>
    public static string Protect(string? value)
    {
        if (string.IsNullOrEmpty(value) || IsProtected(value))
            return value ?? string.Empty;
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(bytes);
    }

    /// <summary>The key from a stored value. A plain value (saved before encryption) comes back as
    /// it is; one that can't be decrypted (another user or PC, or damaged) comes back empty, so the
    /// key counts as missing and Settings asks for it again.</summary>
    public static string Unprotect(string? value, out bool readable)
    {
        readable = true;
        if (string.IsNullOrEmpty(value) || !IsProtected(value))
            return value ?? string.Empty;
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(value[Prefix.Length..]), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            readable = false;
            return string.Empty;
        }
    }
}
