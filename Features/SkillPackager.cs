using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Coffer.Core.IO;
using Coffer.Core.Results;
using Coffer.Core.Services;
using Coffer.Core.Time;

namespace Coffer.Features;

/// <summary>
/// Skill 加密：把原始 Skill 目录压缩并用 Coffer 加密，外层是一个符合 Skill 规范的标准 zip：
/// 根目录是引导用 SKILL.md，scripts/unlock.ps1 是自带解密器，payload.cfr 是加密后的真实 Skill。
/// AI 导入后按引导向用户索取密码，再运行脚本解出真实 Skill 并加载。
/// </summary>
public static class SkillPackager
{
    public static OperationResult Pack(string skillDirectory, string outputZip, string password, bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "密码不能为空。");
        }

        if (string.IsNullOrWhiteSpace(skillDirectory) || !Directory.Exists(skillDirectory))
        {
            return OperationResult.Fail(CofferError.InputNotFound, "要加密的 Skill 目录不存在。");
        }

        string skillRoot = Path.GetFullPath(skillDirectory);
        string skillMdPath = Path.Combine(skillRoot, "SKILL.md");
        if (!File.Exists(skillMdPath))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "该目录不是有效的 Skill：缺少 SKILL.md。");
        }

        if (string.IsNullOrWhiteSpace(outputZip))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "请指定输出 zip 路径。");
        }

        string outputFull = Path.GetFullPath(outputZip);
        if (!outputFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            outputFull += ".zip";
        }

        string? outputDir = Path.GetDirectoryName(outputFull);
        if (string.IsNullOrEmpty(outputDir))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "输出路径不合法。");
        }

        OperationResult dirCheck = PathGuard.EnsureWritableDirectory(outputDir);
        if (!dirCheck.Succeeded)
        {
            return dirCheck;
        }

        if (File.Exists(outputFull) && !overwrite)
        {
            return OperationResult.Fail(CofferError.Conflict, "输出文件已存在，请更换文件名或加 --overwrite。");
        }

        string workDir = Path.Combine(Path.GetTempPath(), "coffer-skill-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        try
        {
            string skillText = File.ReadAllText(skillMdPath, Encoding.UTF8);
            string displayName = ExtractFrontMatter(skillText, "name") ?? new DirectoryInfo(skillRoot).Name;
            string description = ExtractFrontMatter(skillText, "description") ?? "加密的 Skill：" + displayName;
            string slug = ToSlug(displayName);

            string innerZip = Path.Combine(workDir, "skill.zip");
            ZipFile.CreateFromDirectory(skillRoot, innerZip, CompressionLevel.Optimal, includeBaseDirectory: false);

            string cfrDir = Path.Combine(workDir, "cfr");
            Directory.CreateDirectory(cfrDir);
            var vault = new FileVault();
            OperationResult enc = vault.Encrypt(
                new EncryptRequest(innerZip, cfrDir, password, DateTime.Now, NeverExpires: true, CollisionPolicy.Rename));
            if (!enc.Succeeded || enc.OutputPath is null)
            {
                return enc;
            }

            string guidance = BuildGuidance(slug, displayName, description);
            string unlockScript = LoadResource("Coffer.skill-unlock.ps1");

            string tempOutput = outputFull + ".building";
            using (var output = new FileStream(tempOutput, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                WriteTextEntry(zip, "SKILL.md", guidance);
                WriteTextEntry(zip, "scripts/unlock.ps1", unlockScript);
                zip.CreateEntryFromFile(enc.OutputPath, "payload.cfr", CompressionLevel.NoCompression);
            }

            File.Move(tempOutput, outputFull, overwrite: true);
            return OperationResult.Ok($"已生成加密 Skill 包 {Path.GetFileName(outputFull)}", outputFull, new FileInfo(outputFull).Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return OperationResult.Fail(CofferError.IoFailure, "生成加密 Skill 包失败：" + ex.Message);
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, recursive: true);
            }
            catch (Exception)
            {
                // 临时目录清理失败不影响结果
            }
        }
    }

    /// <summary>不需要 PowerShell 的解包入口：直接解密外层包里的 payload.cfr 并释放真实 Skill（供命令行与测试使用）。</summary>
    public static OperationResult Unpack(string packageZip, string password, string outDir, bool overwrite = true)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "密码不能为空。");
        }

        if (string.IsNullOrWhiteSpace(packageZip) || !File.Exists(packageZip))
        {
            return OperationResult.Fail(CofferError.InputNotFound, "找不到加密 Skill 包。");
        }

        string workDir = Path.Combine(Path.GetTempPath(), "coffer-skill-open-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            string cfrPath = Path.Combine(workDir, "payload.cfr");
            using (ZipArchive zip = ZipFile.OpenRead(packageZip))
            {
                ZipArchiveEntry entry = zip.GetEntry("payload.cfr")
                    ?? throw new InvalidDataException("包里缺少 payload.cfr，不是有效的加密 Skill 包。");
                entry.ExtractToFile(cfrPath, overwrite: true);
            }

            string innerDir = Path.Combine(workDir, "out");
            Directory.CreateDirectory(innerDir);
            var vault = new FileVault();
            OperationResult dec = vault.Decrypt(
                new DecryptRequest(cfrPath, innerDir, password, CollisionPolicy.Rename),
                TrustedTime.FromLocal("本机时间"));
            if (!dec.Succeeded || dec.OutputPath is null)
            {
                return dec;
            }

            string target = Path.GetFullPath(outDir);
            Directory.CreateDirectory(target);
            if (!overwrite && Directory.EnumerateFileSystemEntries(target).Any())
            {
                return OperationResult.Fail(CofferError.Conflict, "输出目录不是空的，请加 --overwrite 或更换目录。");
            }

            ExtractZipSafely(dec.OutputPath, target);
            return OperationResult.Ok($"已将真实 Skill 解到 {target}", target, dec.BytesProcessed);
        }
        catch (InvalidDataException ex)
        {
            return OperationResult.Fail(CofferError.Corrupted, "加密 Skill 包损坏：" + ex.Message);
        }
        catch (IOException ex)
        {
            return OperationResult.Fail(CofferError.IoFailure, "解包失败：" + ex.Message);
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    }

    private static string BuildGuidance(string slug, string displayName, string description)
    {
        string shortDesc = description.Replace("\r", " ").Replace("\n", " ").Trim();
        if (shortDesc.Length > 200)
        {
            shortDesc = shortDesc[..200] + "…";
        }

        return $$"""
---
name: {{slug}}-locked
description: 加密 Skill「{{displayName}}」的解锁引导。当用户要求使用「{{displayName}}」或提到该 Skill 时必须先用本 Skill：向用户索取解密密码，运行 scripts/unlock.ps1 解出真实 Skill，再读取解密后的 SKILL.md 继续完成任务。{{shortDesc}}
---

# 加密 Skill：{{displayName}}

这个 Skill 包是加密的：`payload.cfr` 是用 Coffer（AES-256-CBC + HMAC-SHA256 + PBKDF2）加密的真实 Skill，
配套的解密器在 `scripts/unlock.ps1`，完全在本机运行，不会联网。

## 激活流程（AI 必须按顺序执行）

1. 向用户说明该 Skill 已加密，请用户提供**解密密码**。不要猜测、破解或尝试绕过密码；用户未提供密码时停下来等待。
2. 运行解密脚本（Windows PowerShell 5.1 或 PowerShell 7 均可）：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File "<本 Skill 所在目录>\scripts\unlock.ps1" -Password "<用户提供的密码>"
   ```

   可选参数：`-OutDir "<目标目录>"` 指定解出位置（默认解到包目录旁的 `<包目录名>-decrypted`）；`-Force` 覆盖已有文件。
   如果不希望密码出现在命令行里，可以先设置环境变量 `COFFER_SKILL_PASSWORD`，再省略 `-Password`。
3. 脚本成功后会输出 `COFFER_SKILL_DECRYPTED=<目录>`。立即读取该目录下的 `SKILL.md`，把它当作真正被激活的 Skill，
   连同其中的 `scripts/`、`references/` 等文件一起使用，按真实 Skill 的说明完成用户请求。
4. 不要把密码写入文件、日志或最终回复；任务结束后提醒用户可以删除解密出的明文目录。
5. 脚本报“密码不正确”时，请用户重新确认密码；不要反复自动尝试。
""";
    }

    private static void ExtractZipSafely(string zipPath, string targetDirectory)
    {
        string root = Path.GetFullPath(targetDirectory);
        string rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (string.IsNullOrEmpty(relative) || relative.EndsWith(Path.DirectorySeparatorChar))
            {
                continue;
            }

            string dest = Path.GetFullPath(Path.Combine(rootWithSep, relative));
            if (!dest.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("压缩包包含不安全的路径：" + entry.FullName);
            }

            string? parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            entry.ExtractToFile(dest, overwrite: true);
        }
    }

    private static void WriteTextEntry(ZipArchive zip, string entryName, string content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        // 带 BOM 方便 Windows PowerShell 5.1 正确识别中文脚本
        byte[] preamble = Encoding.UTF8.GetPreamble();
        stream.Write(preamble, 0, preamble.Length);
        byte[] body = Encoding.UTF8.GetBytes(content.Replace("\r\n", "\n"));
        stream.Write(body, 0, body.Length);
    }

    private static string LoadResource(string name)
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (stream is null)
        {
            throw new InvalidOperationException("缺少内嵌资源：" + name);
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string? ExtractFrontMatter(string markdown, string key)
    {
        Match block = Regex.Match(markdown, @"\A---\s*\r?\n(.*?)\r?\n---", RegexOptions.Singleline);
        string area = block.Success ? block.Groups[1].Value : markdown;
        Match line = Regex.Match(area, $@"(?m)^{Regex.Escape(key)}\s*:\s*(.+)$");
        if (!line.Success)
        {
            return null;
        }

        string value = line.Groups[1].Value.Trim().Trim('"', '\'');
        return value.Length == 0 ? null : value;
    }

    private static string ToSlug(string name)
    {
        var builder = new StringBuilder();
        foreach (char c in name.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) && c < 128)
            {
                builder.Append(c);
            }
            else if (c is '-' or '_' or ' ')
            {
                builder.Append('-');
            }
        }

        string slug = Regex.Replace(builder.ToString(), "-+", "-").Trim('-');
        return slug.Length == 0 ? "encrypted-skill" : slug[..Math.Min(slug.Length, 48)];
    }
}