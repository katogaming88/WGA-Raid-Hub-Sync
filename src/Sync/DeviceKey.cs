using System.Security.Cryptography;
using System.Text;

namespace Sync;

/// <summary>
/// The device key, kept in its own file and encrypted with Windows' own per-user protection (DPAPI), so
/// settings.json never holds it and another Windows user can't read it.
/// </summary>
internal static class DeviceKey
{
    public static string DefaultPath { get; } = Path.Combine(Path.GetDirectoryName(Settings.DefaultPath)!, "device.key");

    /// <summary>Null when there's no key, or it can't be read (a different Windows user, a damaged file).</summary>
    public static string? Load(string path)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>False when the key can't be stored: the officer would have to link again next run.</summary>
    public static bool TrySave(string path, string key)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return false;
        }
    }

    public static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Nothing more to do: it's refused on its next use. */ }
    }
}
