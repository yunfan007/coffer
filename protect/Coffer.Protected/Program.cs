using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Coffer.Protected;

/// <summary>
/// 保护版启动器：主程序集 Coffer.dll 以 AES-256-CBC 密文内嵌在资源里，
/// 密钥由 5 段混淆存储的密钥片在运行时拼合后做 SHA-256 得到，不需要用户输入密码。
/// 运行时在内存中解密、校验 SHA-256、Assembly.Load 后调用入口点，磁盘上不落明文程序集。
/// 这不是 VMP 级别的商业壳，只用于提高静态分析与直接反编译的门槛。
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (Debugger.IsAttached)
            {
                return 3;
            }

            byte[] payload = ReadPayload();
            byte[] iv = new byte[16];
            Buffer.BlockCopy(payload, 0, iv, 0, 16);

            byte[] key = KeyShards.Combine();
            byte[] plain;
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = key;
                aes.IV = iv;
                using var input = new MemoryStream(payload, 16, payload.Length - 16, writable: false);
                using var output = new MemoryStream(payload.Length);
                using var decryptor = aes.CreateDecryptor();
                using (var crypto = new CryptoStream(input, decryptor, CryptoStreamMode.Read))
                {
                    crypto.CopyTo(output);
                }

                plain = output.ToArray();
            }

            Array.Clear(payload, 0, payload.Length);
            Array.Clear(key, 0, key.Length);

            byte[] actualHash = SHA256.HashData(plain);
            byte[] expectedHash = Convert.FromBase64String(Integrity.HashBase64);
            if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
            {
                MessageBox.Show("程序文件校验失败，可能已被修改。", "Coffer", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 4;
            }

            Assembly assembly = Assembly.Load(plain);
            Array.Clear(plain, 0, plain.Length);

            MethodInfo? entry = assembly.EntryPoint;
            if (entry is null)
            {
                return 5;
            }

            object?[]? parameters = entry.GetParameters().Length == 0 ? null : new object?[] { args };
            object? result = entry.Invoke(null, parameters);
            return result is int code ? code : 0;
        }
        catch (Exception ex)
        {
            try
            {
                MessageBox.Show("程序启动失败：" + ex.Message, "Coffer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception)
            {
            }

            return 1;
        }
    }

    private static byte[] ReadPayload()
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Coffer.Protected.payload.bin");
        if (stream is null)
        {
            throw new InvalidOperationException("缺少内嵌负载（请先用 build-protected.ps1 生成保护版）。");
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}