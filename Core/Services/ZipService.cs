using System.Buffers;
using System.IO.Compression;
using Coffer.Core.Abstractions;
using Coffer.Core.Format;
using Coffer.Core.IO;
using Coffer.Core.Results;

namespace Coffer.Core.Services;

public sealed record CompressRequest(
    string SourceDirectory,
    string OutputDirectory,
    CollisionPolicy Collision = CollisionPolicy.Rename);

public sealed record DecompressRequest(
    string ArchivePath,
    string OutputDirectory,
    CollisionPolicy Collision = CollisionPolicy.Rename);

/// <summary>
/// 打包/解包。解压先落到同盘暂存目录并逐条校验条目路径，防 Zip Slip；
/// 合并阶段再按冲突策略落位，任何失败都不会在目标目录留下半截文件。
/// </summary>
public sealed class ZipService
{
    private readonly ILog _log;

    public ZipService(ILog? log = null) => _log = log ?? NullLog.Instance;

    public OperationResult Compress(
        CompressRequest request,
        IProgress<ProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return CompressCore(request, progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _log.Info("压缩已取消");
            return OperationResult.Fail(CofferError.Cancelled, "操作已取消，未生成压缩包。");
        }
        catch (CofferException ex)
        {
            _log.Warn($"压缩失败：{ex.Message}");
            return OperationResult.Fail(ex.Error, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.Error("压缩失败：没有访问权限", ex);
            return OperationResult.Fail(CofferError.OutputNotWritable, "没有权限读取源文件夹或写入输出目录。");
        }
        catch (IOException ex)
        {
            _log.Error("压缩失败：读写异常", ex);
            return OperationResult.Fail(CofferError.ArchiveFailure, "压缩失败，文件可能被占用或磁盘异常。");
        }
        catch (Exception ex)
        {
            _log.Error("压缩失败：未预期异常", ex);
            return OperationResult.Fail(CofferError.InternalFailure, "发生未预期的错误：" + ex.Message);
        }
    }

    public OperationResult Decompress(
        DecompressRequest request,
        IProgress<ProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return DecompressCore(request, progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _log.Info("解压已取消");
            return OperationResult.Fail(CofferError.Cancelled, "操作已取消，未写入任何文件。");
        }
        catch (CofferException ex)
        {
            _log.Warn($"解压失败：{ex.Message}");
            return OperationResult.Fail(ex.Error, ex.Message);
        }
        catch (InvalidDataException ex)
        {
            _log.Error("解压失败：压缩包损坏", ex);
            return OperationResult.Fail(CofferError.ArchiveFailure, "压缩包已损坏或不是受支持的 ZIP 格式。");
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.Error("解压失败：没有访问权限", ex);
            return OperationResult.Fail(CofferError.OutputNotWritable, "没有权限写入输出目录。");
        }
        catch (IOException ex)
        {
            _log.Error("解压失败：读写异常", ex);
            return OperationResult.Fail(CofferError.ArchiveFailure, "解压失败，文件可能被占用或磁盘异常。");
        }
        catch (Exception ex)
        {
            _log.Error("解压失败：未预期异常", ex);
            return OperationResult.Fail(CofferError.InternalFailure, "发生未预期的错误：" + ex.Message);
        }
    }

    private OperationResult CompressCore(
        CompressRequest request,
        IProgress<ProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.SourceDirectory) || !Directory.Exists(request.SourceDirectory))
        {
            throw new CofferException(CofferError.InputNotFound, "要压缩的文件夹不存在。");
        }

        string sourceRoot = Path.GetFullPath(request.SourceDirectory);
        OperationResult directoryCheck = PathGuard.EnsureWritableDirectory(request.OutputDirectory);
        if (!directoryCheck.Succeeded)
        {
            return directoryCheck;
        }

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories).ToList();
        }
        catch (UnauthorizedAccessException)
        {
            throw new CofferException(CofferError.OutputNotWritable, "部分子文件夹无权访问，压缩已中止。");
        }

        if (files.Count == 0)
        {
            throw new CofferException(CofferError.InvalidArgument, "该文件夹是空的，没有可压缩的内容。");
        }

        long totalBytes = 0;
        foreach (string file in files)
        {
            totalBytes += new FileInfo(file).Length;
        }

        string archiveName = $"Coffer_{DateTime.Now:yyyy.MM.dd_HHmm}_Compress.zip";
        string? finalPath = PathGuard.ResolveOutputPath(request.OutputDirectory, archiveName, request.Collision, out string? conflict);
        if (finalPath is null)
        {
            throw new CofferException(CofferError.Conflict, conflict ?? "输出目录中已存在同名压缩包。");
        }

        OperationResult spaceCheck = DiskSpace.EnsureFreeSpace(request.OutputDirectory, totalBytes);
        if (!spaceCheck.Succeeded)
        {
            return spaceCheck;
        }

        using var writer = new AtomicFileWriter(finalPath);

        var reporter = new ProgressReporter(progress);
        reporter.Report(ProgressPhase.Processing, 0, totalBytes, force: true);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(FormatLimits.BufferSize);
        try
        {
            long done = 0;
            using (var archive = new ZipArchive(writer.Stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (string file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string relative = Path.GetRelativePath(sourceRoot, file).Replace('\\', '/');
                    ZipArchiveEntry entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
                    entry.LastWriteTime = File.GetLastWriteTime(file);

                    using Stream entryStream = entry.Open();
                    using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        entryStream.Write(buffer, 0, read);
                        done += read;
                        reporter.Report(ProgressPhase.Processing, done, totalBytes);
                    }
                }

                // 保留空目录结构
                foreach (string directory in Directory.EnumerateDirectories(sourceRoot, "*", SearchOption.AllDirectories))
                {
                    if (!Directory.EnumerateFileSystemEntries(directory).Any())
                    {
                        string relative = Path.GetRelativePath(sourceRoot, directory).Replace('\\', '/');
                        archive.CreateEntry(relative + "/");
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        reporter.Report(ProgressPhase.Finalizing, totalBytes, totalBytes, force: true);
        writer.Commit();

        _log.Info($"压缩完成：{sourceRoot} → {Path.GetFileName(finalPath)}（{files.Count} 个文件，{DiskSpace.FormatSize(totalBytes)}）");
        return OperationResult.Ok(
            $"已压缩 {files.Count} 个文件（{DiskSpace.FormatSize(totalBytes)}）",
            finalPath,
            totalBytes);
    }

    private OperationResult DecompressCore(
        DecompressRequest request,
        IProgress<ProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ArchivePath) || !File.Exists(request.ArchivePath))
        {
            throw new CofferException(CofferError.InputNotFound, "找不到要解压的压缩包。");
        }

        OperationResult directoryCheck = PathGuard.EnsureWritableDirectory(request.OutputDirectory);
        if (!directoryCheck.Succeeded)
        {
            return directoryCheck;
        }

        using ZipArchive archive = ZipFile.OpenRead(request.ArchivePath);
        if (archive.Entries.Count == 0)
        {
            throw new CofferException(CofferError.InvalidArgument, "压缩包是空的，没有可解压的内容。");
        }

        long totalBytes = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (!PathGuard.IsSafeArchiveEntry(entry.FullName))
            {
                throw new CofferException(CofferError.Corrupted, $"压缩包包含不安全的路径：{entry.FullName}");
            }

            totalBytes = checked(totalBytes + entry.Length);
        }

        OperationResult spaceCheck = DiskSpace.EnsureFreeSpace(request.OutputDirectory, totalBytes);
        if (!spaceCheck.Succeeded)
        {
            return spaceCheck;
        }

        string outputRoot = Path.GetFullPath(request.OutputDirectory);
        string stagingRoot = Path.Combine(outputRoot, ".Coffer-extract-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(stagingRoot);

        var reporter = new ProgressReporter(progress);
        reporter.Report(ProgressPhase.Processing, 0, totalBytes, force: true);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(FormatLimits.BufferSize);
        try
        {
            long done = 0;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string relative = entry.FullName.Replace('\\', '/');
                string destination = Path.Combine(stagingRoot, relative.Replace('/', Path.DirectorySeparatorChar));

                if (!PathGuard.IsWithin(stagingRoot, destination))
                {
                    throw new CofferException(CofferError.Corrupted, $"压缩包包含越界路径：{entry.FullName}");
                }

                if (relative.EndsWith('/'))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                using Stream entryStream = entry.Open();
                using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.SequentialScan);
                int read;
                while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    target.Write(buffer, 0, read);
                    done += read;
                    reporter.Report(ProgressPhase.Processing, done, totalBytes);
                }

                target.Flush(flushToDisk: true);
            }

            reporter.Report(ProgressPhase.Finalizing, totalBytes, totalBytes, force: true);

            int moved = MergeStaging(stagingRoot, outputRoot, request.Collision, cancellationToken);
            reporter.Report(ProgressPhase.Finalizing, totalBytes, totalBytes, force: true);

            _log.Info($"解压完成：{Path.GetFileName(request.ArchivePath)} → {outputRoot}（{moved} 个文件）");
            return OperationResult.Ok($"已解压 {moved} 个文件到 {outputRoot}", outputRoot, totalBytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            TryDeleteDirectory(stagingRoot);
        }
    }

    private static int MergeStaging(string stagingRoot, string outputRoot, CollisionPolicy policy, CancellationToken cancellationToken)
    {
        int moved = 0;

        foreach (string directory in Directory.EnumerateDirectories(stagingRoot, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(stagingRoot, directory);
            Directory.CreateDirectory(Path.Combine(outputRoot, relative));
        }

        foreach (string file in Directory.EnumerateFiles(stagingRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string relative = Path.GetRelativePath(stagingRoot, file);
            string destination = Path.Combine(outputRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

            string? resolved = PathGuard.ResolveOutputPath(
                Path.GetDirectoryName(destination)!,
                Path.GetFileName(destination),
                policy,
                out string? error);

            if (resolved is null)
            {
                throw new CofferException(CofferError.Conflict, error ?? "目标目录中存在同名文件。");
            }

            File.Move(file, resolved, overwrite: policy == CollisionPolicy.Overwrite);
            moved++;
        }

        return moved;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // 暂存目录清理失败不影响结果
        }
    }
}
