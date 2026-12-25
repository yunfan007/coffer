using System.IO.Compression;
using System.Reflection;
using System.Text;
using Coffer.Core.Results;
using Coffer.Core.Services;

namespace Coffer.Features;

/// <summary>
/// 自包含加密包（SFX）：把一个小型 .NET Framework 解密启动器、一个 .cfr 密文和 48 字节尾部清单
/// 拼成一个可直接双击的 exe。启动器体积只有几十 KB，无需 .NET 8 运行时，
/// 在 Windows 10/11 自带的 .NET Framework 4.8 上即可运行。
/// </summary>
public static class SfxBuilder
{
    public const string TrailerMagicText = "COFFER-SFX-V1";

    public const int TrailerSize = 48;

    public const int FlagArchive = 1;

    public static readonly byte[] TrailerMagic = BuildMagic();

    /// <summary>把文件、文件夹或一组路径做成自解压加密包。</summary>
    public static OperationResult Create(
        IReadOnlyList<string> inputs,
        string outputExe,
        string password,
        DateTime expiresAt,
        bool neverExpires,
        bool overwrite = false,
        string? iconPath = null,
        IProgress<ProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "密码不能为空。");
        }

        if (inputs.Count == 0)
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "至少需要一个要打包的文件或文件夹。");
        }

        if (string.IsNullOrWhiteSpace(outputExe))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "请指定输出 exe 路径。");
        }

        string outputFull = Path.GetFullPath(outputExe);
        if (!outputFull.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            outputFull += ".exe";
        }

        string? outputDir = Path.GetDirectoryName(outputFull);
        if (string.IsNullOrEmpty(outputDir))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "输出路径不合法。");
        }

        OperationResult dirCheck = Core.IO.PathGuard.EnsureWritableDirectory(outputDir);
        if (!dirCheck.Succeeded)
        {
            return dirCheck;
        }

        if (File.Exists(outputFull) && !overwrite)
        {
            return OperationResult.Fail(CofferError.Conflict, "输出文件已存在，请更换文件名或加 --overwrite。");
        }

        if (!IconPatcher.TryLoad(iconPath, out IconFile? icon, out string? iconError))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, iconError ?? "图标文件无效。");
        }

        byte[] stub = LoadStub();
        if (icon is not null)
        {
            try
            {
                stub = IconPatcher.Apply(stub, icon);
            }
            catch (Exception ex)
            {
                return OperationResult.Fail(CofferError.IoFailure, "无法写入自定义图标：" + ex.Message);
            }
        }
        string workDir = Path.Combine(Path.GetTempPath(), "coffer-sfx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        try
        {
            string sourcePath;
            int flags = 0;

            if (inputs.Count == 1 && File.Exists(inputs[0]))
            {
                sourcePath = Path.GetFullPath(inputs[0]);
            }
            else
            {
                // 文件夹或多选：先打成一个 zip，再由自解压启动器解出来
                string zipName = inputs.Count == 1 && Directory.Exists(inputs[0])
                    ? new DirectoryInfo(Path.GetFullPath(inputs[0])).Name + ".zip"
                    : "Coffer打包.zip";
                sourcePath = Path.Combine(workDir, zipName);
                OperationResult zipResult = ZipInputs(inputs, sourcePath);
                if (!zipResult.Succeeded)
                {
                    return zipResult;
                }

                flags = FlagArchive;
            }

            string cfrDir = Path.Combine(workDir, "cfr");
            Directory.CreateDirectory(cfrDir);
            var vault = new FileVault();
            OperationResult enc = vault.Encrypt(
                new EncryptRequest(sourcePath, cfrDir, password, expiresAt, neverExpires, Core.IO.CollisionPolicy.Rename),
                progress,
                cancellationToken);
            if (!enc.Succeeded || enc.OutputPath is null)
            {
                return enc;
            }

            cancellationToken.ThrowIfCancellationRequested();

            string tempOutput = outputFull + ".building";
            using (var output = new FileStream(tempOutput, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.SequentialScan))
            {
                output.Write(stub, 0, stub.Length);

                long payloadOffset = stub.Length;
                using (var payload = new FileStream(enc.OutputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                {
                    payload.CopyTo(output, 1 << 16);
                }

                long payloadLength = output.Length - payloadOffset;
                byte[] trailer = new byte[TrailerSize];
                TrailerMagic.CopyTo(trailer, 0);
                BitConverter.TryWriteBytes(trailer.AsSpan(16), payloadOffset);
                BitConverter.TryWriteBytes(trailer.AsSpan(24), payloadLength);
                BitConverter.TryWriteBytes(trailer.AsSpan(32), (long)flags);
                output.Write(trailer, 0, trailer.Length);
            }

            File.Move(tempOutput, outputFull, overwrite: true);
            long size = new FileInfo(outputFull).Length;
            return OperationResult.Ok($"已生成自包含加密包 {Path.GetFileName(outputFull)}（{Theme.FormatSize(size)}）", outputFull, size);
        }
        catch (OperationCanceledException)
        {
            return OperationResult.Fail(CofferError.Cancelled, "操作已取消，未生成任何文件。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail(CofferError.IoFailure, "生成自包含加密包失败：" + ex.Message);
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

    /// <summary>读取 exe 尾部的自解压清单（供测试与说明工具使用）。</summary>
    public static bool TryReadTrailer(Stream stream, out long payloadOffset, out long payloadLength, out int flags)
    {
        payloadOffset = 0;
        payloadLength = 0;
        flags = 0;
        if (stream.Length < TrailerSize)
        {
            return false;
        }

        stream.Position = stream.Length - TrailerSize;
        byte[] trailer = new byte[TrailerSize];
        if (stream.Read(trailer, 0, TrailerSize) != TrailerSize)
        {
            return false;
        }

        if (!trailer.AsSpan(0, 16).SequenceEqual(TrailerMagic))
        {
            return false;
        }

        payloadOffset = BitConverter.ToInt64(trailer, 16);
        payloadLength = BitConverter.ToInt64(trailer, 24);
        flags = (int)BitConverter.ToInt64(trailer, 32);
        return payloadOffset >= 0 && payloadLength > 0 && payloadOffset + payloadLength + TrailerSize == stream.Length;
    }

    private static byte[] LoadStub()
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Coffer.sfx-stub.exe");
        if (stream is null)
        {
            throw new InvalidOperationException("缺少自解压启动器资源（Coffer.sfx-stub.exe）。");
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static OperationResult ZipInputs(IReadOnlyList<string> inputs, string zipPath)
    {
        var existing = new List<string>();
        foreach (string raw in inputs)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string full = Path.GetFullPath(raw);
            if (File.Exists(full) || Directory.Exists(full))
            {
                existing.Add(full);
            }
            else
            {
                return OperationResult.Fail(CofferError.InputNotFound, $"找不到输入路径：{raw}");
            }
        }

        if (existing.Count == 0)
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "没有可打包的内容。");
        }

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        foreach (string path in existing)
        {
            if (File.Exists(path))
            {
                string entryName = UniqueName(usedNames, Path.GetFileName(path));
                zip.CreateEntryFromFile(path, entryName, CompressionLevel.Optimal);
                continue;
            }

            string rootName = new DirectoryInfo(path).Name;
            string prefix = UniqueName(usedNames, rootName);
            bool any = false;
            foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(path, file).Replace('\\', '/');
                string entryName = prefix + "/" + relative;
                zip.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
                any = true;
            }

            if (!any)
            {
                // 空文件夹也保留一个目录条目
                zip.CreateEntry(prefix + "/");
            }
        }

        return OperationResult.Ok("已压缩待打包内容。");
    }

    private static string UniqueName(HashSet<string> used, string name)
    {
        string candidate = string.IsNullOrWhiteSpace(name) ? "未命名" : name;
        string stem = candidate;
        string ext = string.Empty;
        int dot = candidate.LastIndexOf('.');
        if (dot > 0)
        {
            stem = candidate[..dot];
            ext = candidate[dot..];
        }

        int counter = 2;
        while (!used.Add(candidate))
        {
            candidate = $"{stem} ({counter++}){ext}";
        }

        return candidate;
    }

    private static byte[] BuildMagic()
    {
        byte[] magic = new byte[16];
        Encoding.ASCII.GetBytes(TrailerMagicText).CopyTo(magic, 0);
        return magic;
    }
}