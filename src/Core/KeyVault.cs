using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VideoTranslator.Core;

public sealed record CloudKey(string AccountId, string Token);

/// <summary>
/// Encrypts the account id and token with the user's password (PBKDF2 + AES-GCM), so the
/// file can travel on a USB drive. The password itself is never stored.
/// </summary>
public static class KeyVault
{
    private const int Iterations = 600_000;
    private const int SaltSize = 16, NonceSize = 12, TagSize = 16;
    public const int MinPasswordLength = 8;

    public static byte[] Seal(CloudKey key, string password)
    {
        if (password.Length < MinPasswordLength)
            throw new ArgumentException($"密碼至少要 {MinPasswordLength} 個字元");
        var plain = JsonSerializer.SerializeToUtf8Bytes(key);
        var data = new byte[SaltSize + NonceSize + TagSize + plain.Length];
        var salt = data.AsSpan(0, SaltSize);
        var nonce = data.AsSpan(SaltSize, NonceSize);
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Derive(password, salt), TagSize);
        aes.Encrypt(nonce, plain, data.AsSpan(SaltSize + NonceSize + TagSize),
            data.AsSpan(SaltSize + NonceSize, TagSize));
        return data;
    }

    /// <summary>Returns null for a wrong password or a damaged file.</summary>
    public static CloudKey? Open(byte[] data, string password)
    {
        if (data.Length <= SaltSize + NonceSize + TagSize) return null;
        var plain = new byte[data.Length - SaltSize - NonceSize - TagSize];
        try
        {
            using var aes = new AesGcm(Derive(password, data.AsSpan(0, SaltSize)), TagSize);
            aes.Decrypt(data.AsSpan(SaltSize, NonceSize), data.AsSpan(SaltSize + NonceSize + TagSize),
                data.AsSpan(SaltSize + NonceSize, TagSize), plain);
            return JsonSerializer.Deserialize<CloudKey>(plain);
        }
        catch (Exception e) when (e is CryptographicException or JsonException) { return null; }
    }

    private static byte[] Derive(string password, ReadOnlySpan<byte> salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);
}
