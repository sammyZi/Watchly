using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Watchly.Core;

/// <summary>
/// windows/Watchly/Core/Secrets.cs for Linux: the same files, sealed with AES-GCM under a key of this
/// account's own (~/.config/Watchly/secrets.key, readable by this user alone) instead of DPAPI.
/// ponytail: the key sits beside what it locks, guarded by file permissions as DPAPI is by the login;
/// move it into the Secret Service (libsecret) if a desktop keyring is ever required.
/// </summary>
public static class Secrets
{
    static readonly string File = Path.Combine(Store.Root, "secrets.bin");
    static readonly string KeyFile = Path.Combine(Store.Root, "secrets.key");
    static string? subdl;
    static byte[]? key;

    public static event Action? Changed;

    public static string Subdl => subdl ??= Read();

    static string Slot(string name) => Path.Combine(Store.Root, $"secret-{name}.bin");

    public static string? Get(string name)
    {
        try { return Encoding.UTF8.GetString(Unprotect(System.IO.File.ReadAllBytes(Slot(name)))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException) { return null; }
    }

    public static void Put(string name, string? value)
    {
        try
        {
            if (value is null) System.IO.File.Delete(Slot(name));
            else Write(Slot(name), Protect(Encoding.UTF8.GetBytes(value)));
        }
        catch (Exception e)
        {
            Log.Warn("secrets", $"Could not store {name}: {e.Message}");
        }
    }

    public static void SetSubdl(string value)
    {
        var k = value.Trim();
        try
        {
            if (k.Length == 0) System.IO.File.Delete(File);
            else Write(File, Protect(Encoding.UTF8.GetBytes(k)));
        }
        catch (Exception e)
        {
            Log.Warn("secrets", $"Could not store the SubDL key: {e.Message}");
        }
        subdl = k;
        Changed?.Invoke();
    }

    static string Read()
    {
        try { return System.IO.File.Exists(File) ? Encoding.UTF8.GetString(Unprotect(System.IO.File.ReadAllBytes(File))) : ""; }
        catch { return ""; }
    }

    /// <summary>Owner read/write only: everything here may hold a sign-in.</summary>
    static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Store.Root);
        System.IO.File.WriteAllBytes(path, bytes);
        System.IO.File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    static byte[] Key()
    {
        if (key is not null) return key;
        lock (KeyFile)
        {
            if (System.IO.File.Exists(KeyFile) && System.IO.File.ReadAllBytes(KeyFile) is { Length: 32 } kept) return key = kept;
            var fresh = RandomNumberGenerator.GetBytes(32);
            Write(KeyFile, fresh);
            return key = fresh;
        }
    }

    // nonce(12) | tag(16) | cipher
    internal static byte[] Protect(byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using (var aes = new AesGcm(Key(), 16)) aes.Encrypt(nonce, plain, cipher, tag);
        return nonce.Concat(tag).Concat(cipher).ToArray();
    }

    internal static byte[] Unprotect(byte[] sealedBytes)
    {
        if (sealedBytes.Length < 28) throw new CryptographicException("too short");
        var plain = new byte[sealedBytes.Length - 28];
        using (var aes = new AesGcm(Key(), 16)) aes.Decrypt(sealedBytes.AsSpan(0, 12), sealedBytes.AsSpan(28), sealedBytes.AsSpan(12, 16), plain);
        return plain;
    }
}
