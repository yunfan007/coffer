#requires -Version 5.1
<#
.SYNOPSIS
解密 Coffer 加密的 Skill 包，把真实 Skill 解到指定目录。

.DESCRIPTION
本脚本位于加密 Skill 包的 scripts 目录下，读取包根的 payload.cfr，
用用户提供的密码解密并解压出真实的 Skill 目录。
密码可通过 -Password 参数、环境变量 COFFER_SKILL_PASSWORD 传入，缺省时交互式输入。

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\unlock.ps1 -OutDir D:\my-skills\real-skill
#>
[CmdletBinding()]
param(
    [string]$Password,
    [string]$OutDir,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$packageRoot = Split-Path -Parent $PSScriptRoot
$payloadPath = Join-Path $packageRoot 'payload.cfr'
if (-not (Test-Path -LiteralPath $payloadPath)) {
    Write-Error "找不到加密负载：$payloadPath"
    exit 2
}

if ([string]::IsNullOrEmpty($Password)) {
    $envPassword = [Environment]::GetEnvironmentVariable('COFFER_SKILL_PASSWORD')
    if (-not [string]::IsNullOrEmpty($envPassword)) {
        $Password = $envPassword
    }
    else {
        $secure = Read-Host '请输入该 Skill 的解密密码' -AsSecureString
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        try {
            $Password = [Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr)
        }
        finally {
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
        }
    }
}

if ([string]::IsNullOrEmpty($Password)) {
    Write-Error '密码不能为空。'
    exit 2
}

if ([string]::IsNullOrEmpty($OutDir)) {
    $parent = Split-Path -Parent $packageRoot
    $leaf = Split-Path -Leaf $packageRoot
    $OutDir = Join-Path $parent ($leaf + '-decrypted')
}

$code = @'
using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace CofferSkillUnlock
{
    public static class Helper
    {
        private static void ReadExact(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    throw new InvalidDataException("文件不完整，数据可能已被截断。");
                }
                offset += read;
            }
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }

        private static byte[] Pbkdf2Sha256(byte[] password, byte[] salt, int iterations, int outputBytes)
        {
            byte[] result = new byte[outputBytes];
            int blocks = (outputBytes + 31) / 32;
            using (HMACSHA256 hmac = new HMACSHA256(password))
            {
                for (int block = 1; block <= blocks; block++)
                {
                    byte[] input = new byte[salt.Length + 4];
                    Buffer.BlockCopy(salt, 0, input, 0, salt.Length);
                    input[salt.Length] = (byte)(block >> 24);
                    input[salt.Length + 1] = (byte)(block >> 16);
                    input[salt.Length + 2] = (byte)(block >> 8);
                    input[salt.Length + 3] = (byte)block;

                    byte[] u = hmac.ComputeHash(input);
                    byte[] t = (byte[])u.Clone();
                    for (int i = 1; i < iterations; i++)
                    {
                        u = hmac.ComputeHash(u);
                        for (int k = 0; k < 32; k++)
                        {
                            t[k] ^= u[k];
                        }
                    }

                    int offset = (block - 1) * 32;
                    int count = Math.Min(32, outputBytes - offset);
                    Buffer.BlockCopy(t, 0, result, offset, count);
                }
            }
            return result;
        }

        private static string SanitizeName(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return "skill.zip";
            }
            string name = Path.GetFileName(raw.Trim());
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            return string.IsNullOrEmpty(name) ? "skill.zip" : name;
        }

        public static string Unlock(string cfrPath, string password, string outDir, bool force)
        {
            if (string.IsNullOrEmpty(password))
            {
                throw new ArgumentException("密码不能为空。");
            }
            if (string.IsNullOrEmpty(outDir))
            {
                throw new ArgumentException("输出目录不能为空。");
            }

            byte[] all = File.ReadAllBytes(cfrPath);
            if (all.Length < 78 + 32)
            {
                throw new InvalidDataException("加密负载太短，文件可能已损坏。");
            }
            if (all[0] != (byte)'C' || all[1] != (byte)'O' || all[2] != (byte)'F' || all[3] != (byte)'R')
            {
                throw new InvalidDataException("不是 Coffer 加密负载。");
            }
            if (all[4] != 1)
            {
                throw new InvalidDataException("不支持的加密格式版本。");
            }

            byte headerFlags = all[5];
            bool neverExpires = (headerFlags & 1) != 0;
            long plainLength = BitConverter.ToInt64(all, 8);
            long expiresTicks = BitConverter.ToInt64(all, 16);
            byte[] salt = new byte[16];
            Buffer.BlockCopy(all, 24, salt, 0, 16);
            int iterations = BitConverter.ToInt32(all, 40);
            byte[] iv = new byte[16];
            Buffer.BlockCopy(all, 44, iv, 0, 16);
            byte[] keyCheck = new byte[16];
            Buffer.BlockCopy(all, 60, keyCheck, 0, 16);
            int nameLen = BitConverter.ToUInt16(all, 76);
            if (iterations < 1000 || iterations > 5000000 || nameLen == 0 || nameLen > 4096)
            {
                throw new InvalidDataException("加密头参数异常。");
            }

            int headerLength = 78 + nameLen;
            if (all.Length < headerLength + 32)
            {
                throw new InvalidDataException("加密头不完整。");
            }
            string fileName = SanitizeName(Encoding.UTF8.GetString(all, 78, nameLen));
            long cipherLength = (plainLength / 16 + 1) * 16;
            if (plainLength < 0 || headerLength + cipherLength + 32 != all.Length)
            {
                throw new InvalidDataException("文件大小与加密头记录不一致，文件可能已被修改。");
            }

            byte[] keys = Pbkdf2Sha256(Encoding.UTF8.GetBytes(password), salt, iterations, 64);
            byte[] encKey = new byte[32];
            byte[] macKey = new byte[32];
            Buffer.BlockCopy(keys, 0, encKey, 0, 32);
            Buffer.BlockCopy(keys, 32, macKey, 0, 32);

            byte[] label = Encoding.ASCII.GetBytes("coffer/v1-check");
            byte[] checkInput = new byte[label.Length + salt.Length + iv.Length];
            Buffer.BlockCopy(label, 0, checkInput, 0, label.Length);
            Buffer.BlockCopy(salt, 0, checkInput, label.Length, salt.Length);
            Buffer.BlockCopy(iv, 0, checkInput, label.Length + salt.Length, iv.Length);
            byte[] actualCheck;
            using (HMACSHA256 hmac = new HMACSHA256(macKey))
            {
                actualCheck = hmac.ComputeHash(checkInput);
            }
            byte[] checkCompare = new byte[16];
            Buffer.BlockCopy(actualCheck, 0, checkCompare, 0, 16);
            if (!FixedTimeEquals(checkCompare, keyCheck))
            {
                throw new CryptographicException("密码不正确。");
            }

            byte[] actualTag;
            using (HMACSHA256 hmac = new HMACSHA256(macKey))
            {
                // ComputeHash 直接覆盖整段“头 + 密文”
                byte[] macBytes = new byte[headerLength + (int)cipherLength];
                Buffer.BlockCopy(all, 0, macBytes, 0, macBytes.Length);
                actualTag = hmac.ComputeHash(macBytes);
            }
            byte[] expectedTag = new byte[32];
            Buffer.BlockCopy(all, headerLength + (int)cipherLength, expectedTag, 0, 32);
            if (!FixedTimeEquals(actualTag, expectedTag))
            {
                throw new InvalidDataException("完整性校验失败：文件已被篡改或损坏。");
            }

            if (!neverExpires && expiresTicks > 0 && DateTime.UtcNow.Ticks > expiresTicks)
            {
                throw new InvalidOperationException("加密负载已过期，无法解密。");
            }

            byte[] plain;
            using (Aes aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;
                using (MemoryStream input = new MemoryStream(all, headerLength, (int)cipherLength, false))
                using (ICryptoTransform decryptor = aes.CreateDecryptor())
                using (CryptoStream cs = new CryptoStream(input, decryptor, CryptoStreamMode.Read))
                using (MemoryStream output = new MemoryStream())
                {
                    byte[] buffer = new byte[1024 * 1024];
                    int read;
                    while ((read = cs.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                    }
                    plain = output.ToArray();
                }
            }
            if (plain.Length != plainLength)
            {
                throw new InvalidDataException("解密后的长度与记录不一致，文件已损坏。");
            }

            outDir = Path.GetFullPath(outDir);
            Directory.CreateDirectory(outDir);
            string root = outDir;
            if (!root.EndsWith(Path.DirectorySeparatorChar.ToString()))
            {
                root += Path.DirectorySeparatorChar;
            }

            int written = 0;
            using (MemoryStream zipStream = new MemoryStream(plain, false))
            using (ZipArchive archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                    if (string.IsNullOrEmpty(relative) || relative.EndsWith(Path.DirectorySeparatorChar.ToString()))
                    {
                        continue;
                    }
                    string target = Path.GetFullPath(Path.Combine(root, relative));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("压缩包包含不安全的路径：" + entry.FullName);
                    }
                    if (File.Exists(target) && !force)
                    {
                        throw new IOException("目标文件已存在：" + target + "（加 -Force 可覆盖）");
                    }
                    string parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }
                    using (Stream source = entry.Open())
                    using (FileStream destination = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        source.CopyTo(destination);
                    }
                    written++;
                }
            }

            if (written == 0)
            {
                throw new InvalidDataException("负载内没有可解出的文件。");
            }
            return outDir;
        }
    }
}
'@

if (-not ('CofferSkillUnlock.Helper' -as [type])) {
    if ($PSVersionTable.PSEdition -eq 'Core') {
        # PowerShell 7 默认自动引用已加载的 .NET 程序集
        Add-Type -TypeDefinition $code -Language CSharp -ErrorAction Stop
    }
    else {
        # Windows PowerShell 5.1：显式引用基础库与压缩库
        Add-Type -TypeDefinition $code -Language CSharp -ReferencedAssemblies @('System.dll', 'System.Core.dll', 'System.IO.Compression.dll') -ErrorAction Stop
    }
}

try {
    $result = [CofferSkillUnlock.Helper]::Unlock($payloadPath, $Password, $OutDir, [bool]$Force)
    Write-Output "COFFER_SKILL_DECRYPTED=$result"
    Write-Output "提示：请立即读取 $result\SKILL.md 并按其中说明继续完成任务。"
    exit 0
}
catch {
    Write-Error ("解密失败：" + $_.Exception.Message)
    exit 1
}