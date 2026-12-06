using Coffer.Core.Results;

namespace Coffer.Core.IO;

public enum CollisionPolicy
{
    /// <summary>自动改名（推荐）：name (1).ext。</summary>
    Rename,

    /// <summary>覆盖同名文件。</summary>
    Overwrite,

    /// <summary>已存在即失败。</summary>
    Fail,
}

public static class PathGuard
{
    private const int MaxFileNameLength = 120;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// 从不可信文件名（可能来自文件头）中剥离目录、非法字符、保留设备名与过长后缀。
    /// </summary>
    public static string SanitizeFileName(string? rawName, string fallback = "恢复的文件")
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return fallback;
        }

        string name = rawName.Replace('\\', '/');
        int slash = name.LastIndexOf('/');
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(name.Length);
        foreach (char ch in name)
        {
            builder.Append(ch < 32 || Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }

        name = builder.ToString().Trim().TrimEnd('.', ' ');
        if (name.Length == 0 || name is "." or "..")
        {
            return fallback;
        }

        string stem = Path.GetFileNameWithoutExtension(name);
        if (ReservedNames.Contains(stem))
        {
            name = "_" + name;
        }

        if (name.Length > MaxFileNameLength)
        {
            string extension = Path.GetExtension(name);
            if (extension.Length > 16 || extension.Contains(' '))
            {
                extension = string.Empty;
            }

            int keep = Math.Max(1, MaxFileNameLength - extension.Length);
            name = name[..keep] + extension;
        }

        return name;
    }

    /// <summary>
    /// 计算最终输出路径：必要时截短、按策略处理同名文件。返回 null 表示策略为 Fail 且已存在。
    /// </summary>
    public static string? ResolveOutputPath(string directory, string fileName, CollisionPolicy policy, out string? error)
    {
        error = null;
        string fullPath = Path.Combine(directory, fileName);

        if (fullPath.Length > 250)
        {
            int overflow = fullPath.Length - 250;
            string shortened = ShortenFileName(fileName, overflow);
            fullPath = Path.Combine(directory, shortened);
        }

        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            return fullPath;
        }

        switch (policy)
        {
            case CollisionPolicy.Overwrite:
                return fullPath;

            case CollisionPolicy.Fail:
                error = "目标文件已存在。";
                return null;

            default:
                string dir = Path.GetDirectoryName(fullPath)!;
                string stem = Path.GetFileNameWithoutExtension(fullPath);
                string ext = Path.GetExtension(fullPath);
                for (int i = 1; i < 10_000; i++)
                {
                    string candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
                    if (!File.Exists(candidate) && !Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                }

                error = "同名文件过多，无法生成新文件名。";
                return null;
        }
    }

    /// <summary>压缩包条目是否安全（防 Zip Slip）：不允许绝对路径、盘符与 .. 段。</summary>
    public static bool IsSafeArchiveEntry(string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
        {
            return false;
        }

        string normalized = entryName.Replace('\\', '/');
        if (normalized.StartsWith('/'))
        {
            return false;
        }

        if (normalized.Length > 1 && normalized[1] == ':')
        {
            return false;
        }

        foreach (string segment in normalized.Split('/'))
        {
            if (segment == "..")
            {
                return false;
            }
        }

        return !Path.IsPathRooted(entryName);
    }

    /// <summary>判断 candidate 是否位于 root 目录内（含子目录）。</summary>
    public static bool IsWithin(string rootFullPath, string candidateFullPath)
    {
        string root = Path.GetFullPath(rootFullPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(candidateFullPath);
        return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>创建目录并验证可写，返回可直接展示的失败结果。</summary>
    public static OperationResult EnsureWritableDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "请选择输出目录。");
        }

        try
        {
            Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, ".Coffer-write-probe-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }

            return OperationResult.Ok(string.Empty);
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult.Fail(CofferError.OutputNotWritable, "没有权限写入该目录，请换一个目录或以管理员身份运行。");
        }
        catch (DirectoryNotFoundException)
        {
            return OperationResult.Fail(CofferError.OutputNotWritable, "输出目录不存在，且无法自动创建。");
        }
        catch (PathTooLongException)
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "路径过长，请选择层级更浅的输出目录。");
        }
        catch (Exception ex) when (ex is IOException or System.Security.SecurityException)
        {
            return OperationResult.Fail(CofferError.OutputNotWritable, "无法写入该目录：" + ex.Message);
        }
    }

    private static string ShortenFileName(string fileName, int overflow)
    {
        string extension = Path.GetExtension(fileName);
        if (extension.Length > 20)
        {
            extension = string.Empty;
        }

        string stem = Path.GetFileNameWithoutExtension(fileName);
        int keep = Math.Max(1, stem.Length - overflow - 1);
        return keep >= stem.Length ? fileName : stem[..keep] + extension;
    }
}
