using System.Security.Cryptography;
using System.Text;

namespace Kumoa.Core.Configuration;

/// <summary>
/// Lightweight at-rest encryption for locally stored secrets (API keys, GitHub tokens, proxy
/// credentials). Uses AES-256-GCM with a random per-installation key stored in <c>secret.key</c>
/// next to the configuration files (user-only permissions on Unix). Values are prefixed with
/// <c>enc:v1:</c>; plaintext legacy values are accepted and re-encrypted on the next save.
/// </summary>
public sealed class SecretProtector
{
    public const string Prefix = "enc:v1:";
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly string _keyFilePath;
    private readonly object _gate = new();
    private byte[]? _key;

    public SecretProtector(string keyFilePath)
    {
        _keyFilePath = keyFilePath;
    }

    public bool IsProtected(string? value)
        => value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    public string Protect(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            return string.Empty;
        if (IsProtected(plaintext))
            return plaintext;

        var key = GetOrCreateKey();
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var cipher = new byte[plainBytes.Length];
        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag);
        }

        var payload = new byte[NonceSize + TagSize + cipher.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, NonceSize);
        Buffer.BlockCopy(tag, 0, payload, NonceSize, TagSize);
        Buffer.BlockCopy(cipher, 0, payload, NonceSize + TagSize, cipher.Length);
        return Prefix + Convert.ToBase64String(payload);
    }

    public string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        if (!IsProtected(value))
            return value;

        try
        {
            var payload = Convert.FromBase64String(value[Prefix.Length..]);
            if (payload.Length < NonceSize + TagSize)
                return string.Empty;
            var key = TryReadKey();
            if (key is null)
                return string.Empty;

            var nonce = payload.AsSpan(0, NonceSize);
            var tag = payload.AsSpan(NonceSize, TagSize);
            var cipher = payload.AsSpan(NonceSize + TagSize);
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return string.Empty;
        }
    }

    private byte[] GetOrCreateKey()
    {
        lock (_gate)
        {
            if (_key is not null)
                return _key;
            var existing = TryReadKey();
            if (existing is not null)
            {
                _key = existing;
                return _key;
            }

            var key = RandomNumberGenerator.GetBytes(KeySize);
            var directory = Path.GetDirectoryName(_keyFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            var temporary = _keyFilePath + ".tmp";
            File.WriteAllText(temporary, Convert.ToBase64String(key), new UTF8Encoding(false));
            RestrictPermissions(temporary);
            File.Move(temporary, _keyFilePath, overwrite: true);
            RestrictPermissions(_keyFilePath);
            _key = key;
            return _key;
        }
    }

    private byte[]? TryReadKey()
    {
        lock (_gate)
        {
            if (_key is not null)
                return _key;
            try
            {
                if (!File.Exists(_keyFilePath))
                    return null;
                var key = Convert.FromBase64String(File.ReadAllText(_keyFilePath).Trim());
                if (key.Length != KeySize)
                    return null;
                _key = key;
                return _key;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                return null;
            }
        }
    }

    private static void RestrictPermissions(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Best effort only.
        }
    }
}
