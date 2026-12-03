using System.Security.Cryptography;
using PadNook.Core;

namespace PadNook.Platform;

/// <summary>
/// Encryption of the saved credentials on macOS (the role DPAPI has on Windows): AES-256-GCM with a random
/// key kept in the login Keychain (service "PadNook"). The key is read through /usr/bin/security, so app
/// updates (which change the ad-hoc signature) don't make the Keychain ask again. If the Keychain is not
/// available the key falls back to a file readable only by this user.
/// </summary>
internal static class MacSecretKey
{
    private const string Service = "PadNook";
    private const string Account = "secrets-key";
    private static readonly Lazy<byte[]> Key = new(LoadKey);

    public static byte[] Protect(byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(Key.Value, 16)) aes.Encrypt(nonce, plain, cipher, tag);
        return [.. nonce, .. tag, .. cipher];
    }

    public static byte[] Unprotect(byte[] data)
    {
        if (data.Length < 28) throw new CryptographicException("short");
        var plain = new byte[data.Length - 28];
        using var aes = new AesGcm(Key.Value, 16);
        aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain);
        return plain;
    }

    private static string KeyFile => Path.Combine(AppPaths.DefaultRoot, ".secrets-key");

    private static byte[] LoadKey()
    {
        // A dev instance with its own data folder must not touch the real Keychain entry.
        var isolated = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PADNOOK_DATA"));
        if (!isolated && FromKeychain() is { } k) return k;
        if (FromFile(isolated) is { } f) return f;

        var key = RandomNumberGenerator.GetBytes(32);
        var b64 = Convert.ToBase64String(key);
        if (!isolated && Mac.Run("/usr/bin/security", "add-generic-password", "-U", "-s", Service, "-a", Account,
                "-l", "PadNook", "-w", b64) is not null && FromKeychain() is { } saved)
            return saved;
        Log.Info("Keychain not available: credentials key saved to a private file");
        var path = isolated ? Path.Combine(Environment.GetEnvironmentVariable("PADNOOK_DATA")!, ".secrets-key") : KeyFile;
        File.WriteAllText(path, b64);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return key;
    }

    private static byte[]? FromKeychain()
    {
        var b64 = Mac.Run("/usr/bin/security", "find-generic-password", "-s", Service, "-a", Account, "-w")?.Trim();
        return Decode(b64);
    }

    private static byte[]? FromFile(bool isolated)
    {
        var path = isolated ? Path.Combine(Environment.GetEnvironmentVariable("PADNOOK_DATA")!, ".secrets-key") : KeyFile;
        try { return File.Exists(path) ? Decode(File.ReadAllText(path).Trim()) : null; }
        catch { return null; }
    }

    private static byte[]? Decode(string? b64)
    {
        if (string.IsNullOrEmpty(b64)) return null;
        try { return Convert.FromBase64String(b64) is { Length: 32 } k ? k : null; }
        catch (FormatException) { return null; }
    }
}
