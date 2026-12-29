using System.Security.Cryptography;
using System.Text;

namespace ECommerce.Services;

/// <summary>AES-GCM protector for platform_settings secret values. Prefix enc:v1:</summary>
public interface IPlatformSecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string stored);
    bool IsProtected(string? stored);
}

public class PlatformSecretProtector : IPlatformSecretProtector
{
    public const string Prefix = "enc:v1:";
    private readonly byte[] _key;

    public PlatformSecretProtector(IConfiguration configuration)
    {
        var material = configuration["Platform:SettingsEncryptionKey"];
        if (string.IsNullOrWhiteSpace(material))
        {
            material = configuration["Jwt:Key"];
        }

        if (string.IsNullOrWhiteSpace(material))
        {
            material = "storepilot-dev-settings-key";
        }

        _key = SHA256.HashData(Encoding.UTF8.GetBytes(material));
    }

    public bool IsProtected(string? stored) =>
        !string.IsNullOrEmpty(stored) && stored.StartsWith(Prefix, StringComparison.Ordinal);

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext) || IsProtected(plaintext))
        {
            return plaintext ?? "";
        }

        var nonce = new byte[12];
        RandomNumberGenerator.Fill(nonce);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plainBytes, cipher, tag);
        var payload = new byte[nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, payload, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, payload, nonce.Length + tag.Length, cipher.Length);
        return Prefix + Convert.ToBase64String(payload);
    }

    public string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored) || !IsProtected(stored))
        {
            return stored ?? "";
        }

        try
        {
            var payload = Convert.FromBase64String(stored[Prefix.Length..]);
            if (payload.Length < 12 + 16)
            {
                return stored;
            }

            var nonce = payload.AsSpan(0, 12);
            var tag = payload.AsSpan(12, 16);
            var cipher = payload.AsSpan(28);
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(_key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return stored;
        }
    }
}
