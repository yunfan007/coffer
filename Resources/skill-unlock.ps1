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

# 输出被重定向（例如 AI 助手捕获 stdout/stderr）时统一使用 UTF-8，
# 避免 Windows PowerShell 5.1 按系统 ANSI 代码页写中文提示导致调用方看到乱码。
try {
    [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
}
catch {
}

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

if ($Password.Length -gt 1024) {
    Write-Error '密码过长（最多 1024 个字符）。'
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

        private static bool IsSafeArchiveEntry(string entryName)
        {
            if (string.IsNullOrEmpty(entryName))
            {
                return false;
            }
            string normalized = entryName.Replace('\\', '/');
            if (normalized.StartsWith("/", StringComparison.Ordinal))
            {
                return false;
            }
            if (normalized.Length > 1 && normalized[1] == ':')
            {
                return false;
            }
            string[] segments = normalized.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i] == ".." || segments[i].IndexOf(':') >= 0)
                {
                    return false;
                }
            }
            return !Path.IsPathRooted(entryName);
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
            if (password.Length > 1024)
            {
                throw new ArgumentException("密码过长（最多 1024 个字符）。");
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
            if ((headerFlags & 0xFE) != 0)
            {
                throw new InvalidDataException("加密头参数异常。");
            }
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
            if (iterations < 50000 || iterations > 2000000 || nameLen == 0 || nameLen > 4096)
            {
                throw new InvalidDataException("加密头参数异常。");
            }
            if (!neverExpires && (expiresTicks <= 0 || expiresTicks > DateTime.MaxValue.Ticks))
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

            if (!neverExpires && DateTime.UtcNow.Ticks > expiresTicks)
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
            if (File.Exists(outDir))
            {
                throw new IOException("输出路径是一个已存在的文件，请选择文件夹。");
            }
            string root = outDir;
            if (!root.EndsWith(Path.DirectorySeparatorChar.ToString()))
            {
                root += Path.DirectorySeparatorChar;
            }

            int written = 0;
            bool completed = false;
            System.Collections.Generic.List<string> touchedFiles = new System.Collections.Generic.List<string>();
            System.Collections.Generic.List<string> createdDirs = new System.Collections.Generic.List<string>();
            System.Collections.Generic.List<BackupItem> backups = new System.Collections.Generic.List<BackupItem>();
            string backupDir = null;
            try
            {
                using (MemoryStream zipStream = new MemoryStream(plain, false))
                using (ZipArchive archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
                {
                    // 第一遍完整校验所有条目、归档内部文件/目录冲突与目标冲突，再开始写文件。
                    System.Collections.Generic.HashSet<string> seenFiles = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    System.Collections.Generic.HashSet<string> plannedDirs = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    string sep = Path.DirectorySeparatorChar.ToString();
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (!IsSafeArchiveEntry(entry.FullName))
                        {
                            throw new InvalidDataException("压缩包包含不安全的路径：" + entry.FullName);
                        }
                        string checkRelative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        if (string.IsNullOrEmpty(checkRelative))
                        {
                            continue;
                        }
                        string checkTarget = Path.GetFullPath(Path.Combine(root, checkRelative));
                        if (!checkTarget.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException("压缩包包含不安全的路径：" + entry.FullName);
                        }
                        bool isDir = checkRelative.EndsWith(sep);
                        string trimmed = isDir ? checkTarget.TrimEnd(Path.DirectorySeparatorChar) : checkTarget;
                        if (isDir)
                        {
                            plannedDirs.Add(trimmed);
                        }
                        else
                        {
                            if (!seenFiles.Add(trimmed))
                            {
                                throw new InvalidDataException("压缩包包含重复的条目路径：" + entry.FullName);
                            }
                            if (!force && File.Exists(trimmed))
                            {
                                throw new IOException("目标文件已存在：" + trimmed + "（加 -Force 可覆盖）");
                            }
                        }

                        string parent = Path.GetDirectoryName(trimmed);
                        while (!string.IsNullOrEmpty(parent) && parent.Length > root.Length && parent.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        {
                            plannedDirs.Add(parent);
                            parent = Path.GetDirectoryName(parent);
                        }
                    }
                    if (seenFiles.Count == 0)
                    {
                        throw new InvalidDataException("负载内没有可解出的文件。");
                    }
                    foreach (string file in seenFiles)
                    {
                        if (plannedDirs.Contains(file))
                        {
                            throw new InvalidDataException("压缩包内文件与文件夹路径冲突：" + file);
                        }
                        if (Directory.Exists(file))
                        {
                            throw new IOException("目标路径已被同名文件夹占用：" + file);
                        }
                    }
                    foreach (string dir in plannedDirs)
                    {
                        if (File.Exists(dir))
                        {
                            throw new IOException("目标路径已被同名文件占用：" + dir);
                        }
                    }

                    // 预检全部通过后再创建输出目录；覆盖模式先把旧文件复制到临时备份目录，失败时用于恢复。
                    EnsureTrackedDirectory(outDir, createdDirs);
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        if (string.IsNullOrEmpty(relative))
                        {
                            continue;
                        }
                        string target = Path.GetFullPath(Path.Combine(root, relative));
                        if (relative.EndsWith(sep))
                        {
                            EnsureTrackedDirectory(target.TrimEnd(Path.DirectorySeparatorChar), createdDirs);
                            continue;
                        }
                        string parent = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(parent))
                        {
                            EnsureTrackedDirectory(parent, createdDirs);
                        }
                        if (File.Exists(target))
                        {
                            if (!force)
                            {
                                throw new IOException("目标文件已存在：" + target + "（加 -Force 可覆盖）");
                            }
                            if (backupDir == null)
                            {
                                backupDir = Path.Combine(Path.GetTempPath(), "coffer-skill-backup-" + Guid.NewGuid().ToString("N"));
                                Directory.CreateDirectory(backupDir);
                            }
                            string backupPath = Path.Combine(backupDir, backups.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            File.Copy(target, backupPath, true);
                            backups.Add(new BackupItem(target, backupPath));
                        }
                        using (Stream source = entry.Open())
                        using (FileStream destination = new FileStream(target, force ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            touchedFiles.Add(target);
                            source.CopyTo(destination);
                        }
                        written++;
                    }
                }

                if (written == 0)
                {
                    throw new InvalidDataException("负载内没有可解出的文件。");
                }
                completed = true;
                return outDir;
            }
            finally
            {
                if (!completed)
                {
                    RollbackUnlock(touchedFiles, backups, createdDirs);
                }
                TryDeleteDirectory(backupDir);
            }
        }

        private sealed class BackupItem
        {
            public BackupItem(string target, string backupPath)
            {
                Target = target;
                BackupPath = backupPath;
            }

            public string Target { get; private set; }
            public string BackupPath { get; private set; }
        }

        private static void EnsureTrackedDirectory(string dir, System.Collections.Generic.List<string> createdDirs)
        {
            if (Directory.Exists(dir))
            {
                return;
            }
            System.Collections.Generic.List<string> missing = new System.Collections.Generic.List<string>();
            string current = dir;
            while (!string.IsNullOrEmpty(current) && !Directory.Exists(current))
            {
                if (File.Exists(current))
                {
                    break;
                }
                missing.Add(current);
                string parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || parent == current)
                {
                    break;
                }
                current = parent;
            }
            for (int i = missing.Count - 1; i >= 0; i--)
            {
                Directory.CreateDirectory(missing[i]);
                createdDirs.Add(missing[i]);
            }
        }

        private static void RollbackUnlock(
            System.Collections.Generic.List<string> touchedFiles,
            System.Collections.Generic.List<BackupItem> backups,
            System.Collections.Generic.List<string> createdDirs)
        {
            for (int i = touchedFiles.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (File.Exists(touchedFiles[i]))
                    {
                        File.Delete(touchedFiles[i]);
                    }
                }
                catch (Exception)
                {
                }
            }
            for (int i = backups.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (File.Exists(backups[i].BackupPath))
                    {
                        File.Copy(backups[i].BackupPath, backups[i].Target, true);
                    }
                }
                catch (Exception)
                {
                }
            }
            createdDirs.Sort(delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
            foreach (string dir in createdDirs)
            {
                try
                {
                    if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0)
                    {
                        Directory.Delete(dir, false);
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        private static void TryDeleteDirectory(string dir)
        {
            if (string.IsNullOrEmpty(dir))
            {
                return;
            }
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
            catch (Exception)
            {
            }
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