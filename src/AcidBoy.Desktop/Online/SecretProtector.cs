using System.Security.Cryptography;
using System.Text;

namespace AcidBoy.Desktop.Online;

/// <summary>
/// Keeps the online refresh token out of plain sight in settings.json: encrypted with DPAPI for the
/// current Windows user, and on other systems stored as-is in a settings file only the user can read
/// (see <see cref="Settings.Save"/>).
/// </summary>
internal static class SecretProtector
{
    private const string DpapiPrefix = "dpapi:";
    private const string PlainPrefix = "plain:";
    private static readonly byte[] Entropy = "AcidBoy online sign-in"u8.ToArray();

    public static string Protect(string secret)
    {
        if (OperatingSystem.IsWindows())
        {
            byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser);
            return DpapiPrefix + Convert.ToBase64String(data);
        }
        return PlainPrefix + secret;
    }

    /// <summary>Returns the secret, or null if it cannot be read (another user, another machine, or garbage).</summary>
    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        if (stored.StartsWith(PlainPrefix, StringComparison.Ordinal)) return stored[PlainPrefix.Length..];
        if (!stored.StartsWith(DpapiPrefix, StringComparison.Ordinal) || !OperatingSystem.IsWindows()) return null;
        try
        {
            byte[] data = ProtectedData.Unprotect(Convert.FromBase64String(stored[DpapiPrefix.Length..]), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
