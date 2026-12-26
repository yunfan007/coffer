using System.Security.Cryptography;
using System.Text;

namespace Coffer.Core.Crypto;

internal static class KeyMaterial
{
    public const int DefaultIterations = 300_000;
    public const int MinIterations = 50_000;
    public const int MaxIterations = 2_000_000;
    public const int MaxPasswordLength = 1024;

    private static readonly byte[] KeyCheckLabel = Encoding.ASCII.GetBytes("coffer/v1-check");

    /// <summary>PBKDF2-HMAC-SHA256 派生 64 字节：前 32 字节加密，后 32 字节做 HMAC。</summary>
    public static (byte[] EncryptionKey, byte[] MacKey) Derive(string password, byte[] salt, int iterations)
    {
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[] keys = Array.Empty<byte>();
        try
        {
            keys = Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes,
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                64);

            return (keys[..32], keys[32..]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(keys);
        }
    }

    /// <summary>用于在解密前快速判断密码是否正确，避免写入垃圾数据。</summary>
    public static byte[] ComputeKeyCheck(byte[] macKey, byte[] salt, byte[] iv)
    {
        byte[] input = new byte[KeyCheckLabel.Length + salt.Length + iv.Length];
        KeyCheckLabel.CopyTo(input, 0);
        salt.CopyTo(input, KeyCheckLabel.Length);
        iv.CopyTo(input, KeyCheckLabel.Length + salt.Length);

        using var hmac = new HMACSHA256(macKey);
        byte[] hash = hmac.ComputeHash(input);
        return hash[..16];
    }
}
